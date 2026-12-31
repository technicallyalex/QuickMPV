use std::cmp::Ordering;
use std::ffi::OsString;
use std::fs;
use std::io::{self, Read, Seek, SeekFrom};
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::os::windows::fs::MetadataExt;
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::ptr::{null, null_mut};
use std::slice;
use std::thread;
use std::time::{Duration, Instant};

const VIDEOS: &[&str] = &[
    "avi", "m2ts", "m4v", "mkv", "mov", "mp4", "mpeg", "mpg", "mts", "ogv", "webm", "wmv",
];
const AUDIO: &[&str] = &[
    "aac", "aiff", "alac", "flac", "m4a", "mka", "mp3", "ogg", "opus", "wav", "wma",
];
const HIDDEN: u32 = 0x2;
const DIRECTORY: u32 = 0x10;
const REPARSE_POINT: u32 = 0x400;
const NO_WINDOW: u32 = 0x0800_0000;
const IGNORE_CASE: u32 = 1;

#[link(name = "kernel32")]
extern "system" {
    fn CompareStringEx(
        locale: *const u16,
        flags: u32,
        left: *const u16,
        left_len: i32,
        right: *const u16,
        right_len: i32,
        version: *const (),
        reserved: *const (),
        sort: isize,
    ) -> i32;
    fn FindNLSStringEx(
        locale: *const u16,
        flags: u32,
        source: *const u16,
        source_len: i32,
        value: *const u16,
        value_len: i32,
        found_len: *mut i32,
        version: *const (),
        reserved: *const (),
        sort: isize,
    ) -> i32;
}

pub struct Media {
    path: Vec<u16>,
    relative: Vec<u16>,
    name: Vec<u16>,
    extension: String,
    pub size: u64,
    pub modified: u64,
    pub video: bool,
}

impl Media {
    pub fn path(&self) -> PathBuf {
        PathBuf::from(OsString::from_wide(&self.path))
    }
    pub fn name(&self) -> String {
        String::from_utf16_lossy(&self.name)
    }
    pub fn relative(&self) -> String {
        String::from_utf16_lossy(&self.relative)
    }
    pub fn kind(&self) -> String {
        self.extension.to_ascii_uppercase()
    }
}

pub struct Index {
    media: Vec<Media>,
    order: Vec<i32>,
    sort: Option<i32>,
}

pub fn scan(root: &Path, recursive: bool, cancelled: impl Fn() -> bool) -> io::Result<Index> {
    let mut media = Vec::new();
    let mut pending = vec![root.to_path_buf()];
    while let Some(directory) = pending.pop() {
        if cancelled() {
            return Err(io::ErrorKind::Interrupted.into());
        }
        let mut scan_directory = || -> io::Result<Vec<Media>> {
            let mut files = Vec::new();
            for entry in fs::read_dir(&directory)? {
                if cancelled() {
                    return Err(io::ErrorKind::Interrupted.into());
                }
                let entry = entry?;
                let path = entry.path();
                let metadata = entry.metadata()?;
                let attrs = metadata.file_attributes();
                if attrs & HIDDEN != 0 {
                    continue;
                }
                if attrs & DIRECTORY != 0 {
                    if recursive && attrs & REPARSE_POINT == 0 {
                        pending.push(path);
                    }
                    continue;
                }
                let Some(extension) = path.extension().and_then(|ext| ext.to_str()) else {
                    continue;
                };
                let extension = extension.to_ascii_lowercase();
                let video = VIDEOS.contains(&extension.as_str());
                if !video && !AUDIO.contains(&extension.as_str()) {
                    continue;
                }
                files.push(Media {
                    name: entry.file_name().encode_wide().collect(),
                    path: path.as_os_str().encode_wide().collect(),
                    relative: path
                        .strip_prefix(root)
                        .unwrap_or(&path)
                        .as_os_str()
                        .encode_wide()
                        .collect(),
                    extension,
                    size: metadata.file_size(),
                    modified: metadata.last_write_time(),
                    video,
                });
            }
            Ok(files)
        };
        match scan_directory() {
            Ok(files) => media.extend(files),
            Err(error) if directory == root || error.kind() == io::ErrorKind::Interrupted => {
                return Err(error)
            }
            Err(_) => {}
        }
    }
    Ok(Index {
        media,
        order: Vec::new(),
        sort: None,
    })
}

fn compare(left: &[u16], right: &[u16]) -> Ordering {
    // Use Windows' user locale for matching the browser's existing filename ordering.
    let result = unsafe {
        CompareStringEx(
            null(),
            IGNORE_CASE,
            left.as_ptr(),
            left.len() as i32,
            right.as_ptr(),
            right.len() as i32,
            null(),
            null(),
            0,
        )
    };
    match result {
        1 => Ordering::Less,
        2 => Ordering::Equal,
        3 => Ordering::Greater,
        _ => left.cmp(right),
    }
}

fn matches(path: &[u16], filter: &[u16]) -> bool {
    filter.is_empty()
        || unsafe {
            FindNLSStringEx(
                null(),
                IGNORE_CASE,
                path.as_ptr(),
                path.len() as i32,
                filter.as_ptr(),
                filter.len() as i32,
                null_mut(),
                null(),
                null(),
                0,
            ) >= 0
        }
}

type Cancelled = extern "C" fn() -> i32;
type Visit = extern "C" fn(*const u16, i32, *const u16, i32, u64, u64, i32);

unsafe fn read_path(path: *const u16, len: i32) -> PathBuf {
    PathBuf::from(OsString::from_wide(slice::from_raw_parts(
        path,
        len as usize,
    )))
}

// The launcher passes UTF-16 buffers for the duration of each call. Returned indices and
// pointers are owned by this DLL, and the launcher releases each index through qmpv_free.
#[no_mangle]
pub unsafe extern "C" fn qmpv_scan(
    path: *const u16,
    len: i32,
    recursive: i32,
    cancelled: Cancelled,
    out: *mut *mut Index,
) -> i32 {
    *out = null_mut();
    match scan(&read_path(path, len), recursive != 0, || cancelled() != 0) {
        Ok(index) => {
            *out = Box::into_raw(Box::new(index));
            0
        }
        Err(error) if error.kind() == io::ErrorKind::Interrupted => 1223,
        Err(error) => error.raw_os_error().unwrap_or(31),
    }
}

#[no_mangle]
pub unsafe extern "C" fn qmpv_visit(index: &Index, visit: Visit) {
    for file in &index.media {
        visit(
            file.path.as_ptr(),
            file.path.len() as i32,
            file.relative.as_ptr(),
            file.relative.len() as i32,
            file.size,
            file.modified,
            i32::from(file.video),
        );
    }
}

#[no_mangle]
pub unsafe extern "C" fn qmpv_query(
    index: &mut Index,
    sort: i32,
    filter: *const u16,
    filter_len: i32,
    output: *mut i32,
) -> i32 {
    let filter = if filter_len == 0 {
        &[]
    } else {
        slice::from_raw_parts(filter, filter_len as usize)
    };
    let results = index.query(sort, filter);
    if !results.is_empty() {
        std::ptr::copy_nonoverlapping(results.as_ptr(), output, results.len());
    }
    results.len() as i32
}

impl Index {
    pub fn media(&self) -> &[Media] {
        &self.media
    }

    pub fn query(&mut self, sort: i32, filter: &[u16]) -> Vec<i32> {
        if self.sort != Some(sort) {
            let media = &self.media;
            self.order = (0..media.len() as i32).collect();
            self.order.sort_by(|a, b| {
                let left = &media[*a as usize];
                let right = &media[*b as usize];
                let primary = match sort {
                    1 => right.modified.cmp(&left.modified),
                    2 => right.size.cmp(&left.size),
                    3 => left.extension.cmp(&right.extension),
                    _ => Ordering::Equal,
                };
                primary
                    .then_with(|| compare(&left.name, &right.name))
                    .then_with(|| compare(&left.relative, &right.relative))
            });
            self.sort = Some(sort);
        }
        self.order
            .iter()
            .copied()
            .filter(|&entry| matches(&self.media[entry as usize].relative, filter))
            .collect()
    }
}

#[no_mangle]
pub unsafe extern "C" fn qmpv_free(index: *mut Index) {
    drop(Box::from_raw(index));
}

#[no_mangle]
pub unsafe extern "C" fn qmpv_thumbnail(
    engine: *const u16,
    engine_len: i32,
    input: *const u16,
    input_len: i32,
    output: *const u16,
    output_len: i32,
    position: f64,
    poster: i32,
    inspector: i32,
) -> i32 {
    i32::from(thumbnail(
        &read_path(engine, engine_len),
        &read_path(input, input_len),
        &read_path(output, output_len),
        position,
        poster != 0,
        inspector != 0,
    ))
}

pub fn thumbnail(
    engine: &Path,
    input: &Path,
    output: &Path,
    position: f64,
    poster: bool,
    inspector: bool,
) -> bool {
    let jpeg = output.join("00000001.jpg");
    let watch_frame = !jpeg.exists();
    let mut outdir = OsString::from("--vo-image-outdir=");
    outdir.push(output);
    let filter = if inspector {
        "scale=768:432:flags=lanczos:force_original_aspect_ratio=decrease:force_divisible_by=2:reset_sar=1"
    } else {
        "scale=160:90:force_original_aspect_ratio=decrease,pad=160:90:(ow-iw)/2:(oh-ih)/2"
    };
    let mut command = Command::new(engine);
    if let Some(parent) = engine.parent() {
        command.current_dir(parent);
    }
    let Ok(mut process) = command
        .creation_flags(NO_WINDOW)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .args([
            "--no-config",
            "--no-terminal",
            "--idle=no",
            "--force-window=no",
            "--load-scripts=no",
            "--no-ytdl",
            "--no-osc",
            "--no-audio",
            "--no-sub",
            "--no-media-controls",
            "--vd-lavc-threads=2",
            "--frames=1",
            "--vo=image",
            "--vo-image-format=jpg",
        ])
        .arg(if poster {
            "--hr-seek=no"
        } else {
            "--hr-seek=yes"
        })
        .arg(outdir)
        .arg(format!("--start={position:.2}%"))
        .arg(format!("--vf={filter}"))
        .arg("--")
        .arg(input)
        .spawn()
    else {
        return false;
    };
    let deadline = Instant::now() + Duration::from_millis(3500);
    loop {
        match process.try_wait() {
            Ok(Some(status)) => return status.success(),
            Ok(None) if Instant::now() < deadline => {
                // The image VO can finish writing before mpv finishes shutting down.
                if watch_frame && complete_jpeg(&jpeg).unwrap_or(false) && process.kill().is_ok() {
                    let _ = process.wait();
                    return true;
                }
                thread::sleep(Duration::from_millis(8));
            }
            _ => {
                if process.kill().is_ok() {
                    let _ = process.wait();
                }
                return false;
            }
        }
    }
}

fn complete_jpeg(path: &Path) -> io::Result<bool> {
    let mut file = fs::File::open(path)?;
    let mut marker = [0; 2];
    file.read_exact(&mut marker)?;
    if marker != [0xff, 0xd8] || file.metadata()?.len() < 4 {
        return Ok(false);
    }
    file.seek(SeekFrom::End(-2))?;
    file.read_exact(&mut marker)?;
    Ok(marker == [0xff, 0xd9])
}
