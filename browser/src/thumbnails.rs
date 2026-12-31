use crate::platform;
use eframe::egui::{ColorImage, Context, TextureHandle, TextureOptions};
use quickmpv_browser::{thumbnail, Media};
use sha2::{Digest, Sha256};
use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{channel, Receiver, Sender};
use std::time::{Duration, SystemTime};

pub const POSTER: u8 = 2;
pub const FRAME_COUNT: u8 = 15;
const CAPACITY: usize = 256;

#[derive(Clone, Hash, Eq, PartialEq)]
pub struct Frame {
    path: PathBuf,
    size: u64,
    modified: u64,
    pub bucket: u8,
    sharp: bool,
    keyframe: bool,
}

impl Frame {
    pub fn new(media: &Media, bucket: u8, sharp: bool) -> Self {
        Self {
            path: media.path(),
            size: media.size,
            modified: media.modified,
            bucket,
            sharp,
            keyframe: false,
        }
    }

    pub fn keyframe(&self) -> Self {
        Self {
            keyframe: self.bucket != POSTER,
            ..self.clone()
        }
    }

    pub fn inspector(&self) -> Self {
        Self {
            sharp: true,
            ..self.clone()
        }
    }

    fn cache_path(&self, directory: &Path) -> PathBuf {
        let identity = format!(
            "{}|{}|{}|{}{}{}",
            self.path.display(),
            self.size,
            self.modified + 504_911_232_000_000_000,
            self.bucket,
            if self.sharp { "|preview-768-v1" } else { "" },
            if self.keyframe { "|keyframe-v1" } else { "" }
        );
        let hash = Sha256::digest(identity);
        directory.join(format!("{hash:X}.jpg"))
    }
}

pub fn percent(bucket: u8) -> f64 {
    3.0 + f64::from(bucket) * 94.0 / f64::from(FRAME_COUNT - 1)
}

type Decoded = (Frame, Option<ColorImage>);

#[derive(Clone, Copy, Eq, Ord, PartialEq, PartialOrd)]
pub enum Priority {
    Hover,
    Preview,
    Gallery,
}

pub struct Thumbnails {
    ready: HashMap<Frame, (TextureHandle, u64)>,
    busy: HashSet<Frame>,
    failed: HashSet<Frame>,
    sender: Sender<Decoded>,
    receiver: Receiver<Decoded>,
    engine: PathBuf,
    counter: u64,
    requests: u64,
    wanted: Vec<(Priority, Frame)>,
}

impl Thumbnails {
    pub fn new(engine: PathBuf) -> Self {
        let (sender, receiver) = channel();
        Self {
            ready: HashMap::new(),
            busy: HashSet::new(),
            failed: HashSet::new(),
            sender,
            receiver,
            engine,
            counter: 0,
            requests: 0,
            wanted: Vec::new(),
        }
    }

    pub fn poll(&mut self, ctx: &Context) {
        for (frame, image) in self.receiver.try_iter() {
            self.busy.remove(&frame);
            if let Some(image) = image {
                if self.ready.len() >= CAPACITY {
                    if let Some(old) = self
                        .ready
                        .iter()
                        .min_by_key(|(_, entry)| entry.1)
                        .map(|(key, _)| key.clone())
                    {
                        self.ready.remove(&old);
                    }
                }
                self.ready.insert(
                    frame,
                    (
                        ctx.load_texture("media thumbnail", image, TextureOptions::LINEAR),
                        self.counter,
                    ),
                );
            } else {
                if self.failed.len() >= CAPACITY {
                    self.failed.clear();
                }
                self.failed.insert(frame);
            }
        }
    }

    pub fn get(&mut self, frame: &Frame) -> Option<TextureHandle> {
        self.counter += 1;
        self.ready.get_mut(frame).map(|entry| {
            entry.1 = self.counter;
            entry.0.clone()
        })
    }

    pub fn failed(&self, frame: &Frame) -> bool {
        self.failed.contains(frame)
    }

    pub fn request(&mut self, frame: Frame, priority: Priority) {
        if !self.ready.contains_key(&frame)
            && !self.busy.contains(&frame)
            && !self.failed.contains(&frame)
        {
            self.wanted.push((priority, frame));
        }
    }

    pub fn dispatch(&mut self, ctx: &Context) {
        if self.busy.len() >= 2 || self.wanted.is_empty() || !self.engine.is_file() {
            self.wanted.clear();
            return;
        }
        let mut wanted = std::mem::take(&mut self.wanted);
        wanted.sort_by_key(|(priority, _)| *priority);
        for (_, frame) in wanted.drain(..) {
            if self.busy.insert(frame.clone()) {
                self.start(frame, ctx);
                if self.busy.len() == 2 {
                    break;
                }
            }
        }
        self.wanted = wanted;
    }

    fn start(&mut self, frame: Frame, ctx: &Context) {
        let send = self.sender.clone();
        let egui = ctx.clone();
        let engine = self.engine.clone();
        let trim = self.requests % 128 == 0;
        self.requests += 1;
        std::thread::spawn(move || {
            let dir = platform::cache_root().join("browser-thumbnails-v1");
            let image = decode(&frame, &engine, &dir);
            let _ = send.send((frame, image));
            egui.request_repaint();
            if trim {
                trim_cache(&dir);
            }
        });
    }
}

fn read(path: &Path, sharp: bool) -> Option<ColorImage> {
    let image = image::ImageReader::open(path)
        .ok()?
        .with_guessed_format()
        .ok()?;
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(768);
    limits.max_image_height = Some(768);
    let mut image = image;
    image.limits(limits);
    let pixels = image.decode().ok()?.to_rgba8();
    let (w, h) = pixels.dimensions();
    if (sharp && w.min(h) <= 432) || (!sharp && w == 160 && h == 90) {
        return Some(ColorImage::from_rgba_unmultiplied(
            [w as usize, h as usize],
            pixels.as_raw(),
        ));
    }
    None
}

fn decode(frame: &Frame, engine: &Path, dir: &Path) -> Option<ColorImage> {
    let cached = frame.cache_path(dir);
    if frame.keyframe {
        let exact = Frame {
            keyframe: false,
            ..frame.clone()
        };
        if let Some(image) = read(&exact.cache_path(dir), frame.sharp) {
            return Some(image);
        }
    }
    if let Some(image) = read(&cached, frame.sharp) {
        if let Ok(file) = fs::File::options().write(true).open(&cached) {
            if file.metadata().ok()?.modified().ok()?.elapsed().ok()? > Duration::from_secs(86400) {
                let _ = file.set_modified(SystemTime::now());
            }
        }
        return Some(image);
    }
    let slot = platform::scratch().ok()?;
    let generated = slot.join("00000001.jpg");
    let result = if thumbnail(
        engine,
        &frame.path,
        &slot,
        percent(frame.bucket),
        frame.bucket == POSTER || frame.keyframe,
        frame.sharp,
    ) {
        read(&generated, frame.sharp).inspect(|_| {
            if let Ok(bytes) = fs::read(&generated) {
                let _ =
                    fs::create_dir_all(dir).and_then(|_| platform::write_atomic(&cached, &bytes));
            }
        })
    } else {
        None
    };
    let _ = fs::remove_file(generated);
    let _ = fs::remove_dir(slot);
    result
}

fn trim_cache(directory: &Path) {
    let Ok(entries) = fs::read_dir(directory) else {
        return;
    };
    let mut files: Vec<_> = entries
        .flatten()
        .filter_map(|entry| {
            let name = entry.file_name();
            let name = name.to_str()?.strip_suffix(".jpg")?;
            if name.len() != 64 || !name.bytes().all(|ch| ch.is_ascii_hexdigit()) {
                return None;
            }
            let metadata = entry.metadata().ok()?;
            if !metadata.is_file() || entry.file_type().ok()?.is_symlink() {
                return None;
            }
            Some((metadata.modified().ok()?, metadata.len(), entry.path()))
        })
        .collect();
    files.sort_by_key(|file| std::cmp::Reverse(file.0));
    let mut bytes = 0;
    for (index, (_, size, path)) in files.into_iter().enumerate() {
        bytes += size;
        if index >= 12_000 || bytes > 128 * 1024 * 1024 {
            let _ = fs::remove_file(path);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn quick_frames_do_not_replace_exact_or_detailed_cache_entries() {
        let mut frame = Frame {
            path: PathBuf::from("capture.mp4"),
            size: 1024,
            modified: 0,
            bucket: 8,
            sharp: false,
            keyframe: false,
        };
        let cache = Path::new("cache");
        assert_ne!(frame.keyframe().cache_path(cache), frame.cache_path(cache));
        assert_ne!(
            frame.keyframe().cache_path(cache),
            frame.inspector().cache_path(cache)
        );
        frame.bucket = POSTER;
        assert_eq!(frame.keyframe().cache_path(cache), frame.cache_path(cache));
    }
}
