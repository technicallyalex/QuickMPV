use std::ffi::{OsStr, OsString};
use std::fs;
use std::io;
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

use eframe::egui::{self, Rect};
use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use windows_sys::Win32::Foundation::{CloseHandle, FILETIME, HANDLE, HWND, SYSTEMTIME};
use windows_sys::Win32::Foundation::{POINT, RECT};
use windows_sys::Win32::Graphics::Gdi::{
    CombineRgn, CreateRectRgn, CreateRoundRectRgn, DeleteObject, GetMonitorInfoW,
    MonitorFromWindow, SetWindowRgn, MONITORINFO, MONITOR_DEFAULTTONEAREST, RGN_DIFF,
};
use windows_sys::Win32::Storage::FileSystem::{MoveFileExW, MOVEFILE_REPLACE_EXISTING};
use windows_sys::Win32::System::Threading::{CreateMutexW, ReleaseMutex, WaitForSingleObject};
use windows_sys::Win32::System::Time::{FileTimeToSystemTime, SystemTimeToTzSpecificLocalTime};
use windows_sys::Win32::UI::Accessibility::{HCF_HIGHCONTRASTON, HIGHCONTRASTW};
use windows_sys::Win32::UI::WindowsAndMessaging::*;

pub const SESSION: &str = "QUICKMPV_BROWSER_SESSION";
const CREATE_NO_WINDOW: u32 = 0x0800_0000;
static SERIAL: AtomicU64 = AtomicU64::new(0);

fn wide(value: impl AsRef<OsStr>) -> Vec<u16> {
    value.as_ref().encode_wide().chain([0]).collect()
}

pub fn command(path: &Path) -> Command {
    let mut command = Command::new(path);
    command
        .creation_flags(CREATE_NO_WINDOW)
        .stdin(Stdio::null());
    if let Some(parent) = path.parent() {
        command.current_dir(parent);
    }
    command
}

pub fn scratch() -> io::Result<PathBuf> {
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    let id = SERIAL.fetch_add(1, Ordering::Relaxed);
    let path = std::env::temp_dir().join(format!("QuickMPV-{}-{now}-{id}", std::process::id()));
    fs::create_dir(&path)?;
    Ok(path)
}

pub fn write_atomic(path: &Path, bytes: &[u8]) -> io::Result<()> {
    let mut temp = path.as_os_str().to_os_string();
    temp.push(format!(
        ".{}-{}.tmp",
        std::process::id(),
        SERIAL.fetch_add(1, Ordering::Relaxed)
    ));
    fs::write(&temp, bytes)?;
    let okay = unsafe {
        MoveFileExW(
            wide(&temp).as_ptr(),
            wide(path).as_ptr(),
            MOVEFILE_REPLACE_EXISTING,
        )
    };
    if okay != 0 {
        return Ok(());
    }
    let error = io::Error::last_os_error();
    let _ = fs::remove_file(temp);
    Err(error)
}

#[derive(Clone)]
pub struct Settings {
    pub folder: PathBuf,
    pub separate: bool,
    pub sort: i32,
    pub view: usize,
    pub thumbnail: usize,
    pub remember: bool,
    pub recursive: bool,
}

impl Settings {
    pub fn load(path: &Path) -> Self {
        let contents = fs::read_to_string(path).unwrap_or_default();
        let mut lines = contents.trim_start_matches('\u{feff}').lines();
        let folder = lines.next().unwrap_or_default().into();
        let separate = lines.next() == Some("multi");
        let sort = lines
            .next()
            .and_then(|line| line.parse::<i32>().ok())
            .unwrap_or(0)
            .clamp(0, 3);
        let view = lines
            .next()
            .and_then(|line| line.parse::<usize>().ok())
            .unwrap_or(0)
            .min(2);
        let thumbnail = lines
            .next()
            .and_then(|line| line.parse::<usize>().ok())
            .unwrap_or(1)
            .min(3);
        let remember = lines.next() != Some("forget-folder");
        let recursive = lines.next() == Some("include-subfolders");
        Self {
            folder,
            separate,
            sort,
            view,
            thumbnail,
            remember,
            recursive,
        }
    }

    pub fn save(&mut self, path: &Path, changed_remember: bool) -> io::Result<()> {
        struct Lock(HANDLE);
        impl Drop for Lock {
            fn drop(&mut self) {
                unsafe {
                    ReleaseMutex(self.0);
                    CloseHandle(self.0);
                }
            }
        }
        let handle =
            unsafe { CreateMutexW(null(), 0, wide("Local\\QuickMPV-BrowserSettings").as_ptr()) };
        if handle.is_null() {
            return Err(io::Error::last_os_error());
        }
        if !matches!(unsafe { WaitForSingleObject(handle, 300) }, 0 | 0x80) {
            unsafe {
                CloseHandle(handle);
            }
            return Err(io::Error::new(
                io::ErrorKind::WouldBlock,
                "Another browser is saving settings",
            ));
        }
        let _lock = Lock(handle);
        if !changed_remember && path.is_file() {
            self.remember = Self::load(path).remember;
        }
        let text = format!(
            "{}\r\n{}\r\n{}\r\n{}\r\n{}\r\n{}\r\n{}\r\n",
            if self.remember {
                self.folder.to_string_lossy()
            } else {
                "".into()
            },
            if self.separate { "multi" } else { "single" },
            self.sort,
            self.view,
            self.thumbnail,
            if self.remember {
                "remember-folder"
            } else {
                "forget-folder"
            },
            if self.recursive {
                "include-subfolders"
            } else {
                "current-folder"
            }
        );
        write_atomic(path, text.as_bytes())
    }
}

pub fn hwnd(frame: &eframe::Frame) -> HWND {
    match frame.window_handle().ok().map(|handle| handle.as_raw()) {
        Some(RawWindowHandle::Win32(handle)) => handle.hwnd.get() as HWND,
        _ => null_mut(),
    }
}

pub fn own_window(window: HWND, owner: usize) {
    if owner != 0 {
        unsafe {
            SetWindowLongPtrW(window, GWLP_HWNDPARENT, owner as isize);
        }
    }
}

pub fn place_window(window: HWND, anchor: usize, aspect: Option<f64>, center_on_owner: bool) {
    unsafe {
        let anchor = if anchor == 0 { window } else { anchor as HWND };
        let monitor = MonitorFromWindow(anchor, MONITOR_DEFAULTTONEAREST);
        let mut info = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        if GetMonitorInfoW(monitor, &mut info) == 0 {
            return;
        }
        let work = info.rcWork;
        let mut bounds = RECT::default();
        if GetWindowRect(if center_on_owner { anchor } else { window }, &mut bounds) == 0 {
            bounds = work;
        }
        let mut outer = RECT::default();
        if GetWindowRect(window, &mut outer) == 0 {
            return;
        }
        let mut width = outer.right - outer.left;
        let mut height = outer.bottom - outer.top;
        let available_width = work.right - work.left;
        let available_height = work.bottom - work.top;
        if let Some(ratio) = aspect.filter(|value| value.is_finite() && *value > 0.0) {
            let mut client = RECT::default();
            GetClientRect(window, &mut client);
            let frame_width = width - client.right;
            let frame_height = height - client.bottom;
            let max_width = (available_width as f64 * 0.49)
                .max(860.0)
                .min(available_width as f64)
                - f64::from(frame_width);
            let max_height = (available_height as f64 * if ratio < 1.0 { 0.68 } else { 0.50 })
                .max(540.0)
                .min(available_height as f64)
                - f64::from(frame_height);
            let client_width = max_width.min(max_height * ratio).max(1.0);
            width = client_width.round() as i32 + frame_width;
            height = (client_width / ratio).round() as i32 + frame_height;
        }
        width = width.min(available_width);
        height = height.min(available_height);
        let x = ((bounds.left + bounds.right - width) / 2).clamp(work.left, work.right - width);
        let y = ((bounds.top + bounds.bottom - height) / 2).clamp(work.top, work.bottom - height);
        SetWindowPos(
            window,
            null_mut(),
            x,
            y,
            width,
            height,
            SWP_NOZORDER | SWP_NOACTIVATE,
        );
    }
}

pub fn cursor_over(window: HWND) -> Option<(i32, i32)> {
    let mut position = POINT::default();
    unsafe {
        if GetCursorPos(&mut position) == 0 {
            return None;
        }
        let under = WindowFromPoint(position);
        (under == window || IsChild(window, under) != 0).then_some((position.x, position.y))
    }
}

pub fn clip_video(window: HWND, bounds: Rect, scale: f32, border: f32, overlays: &[Rect]) -> bool {
    let px = |value: f32| (value * scale).round() as i32;
    let [left, top, right, bottom] = pixel_edges(bounds, scale);
    let inset = px(border);
    unsafe {
        let region = CreateRectRgn(inset, inset, right - left - inset, bottom - top - inset);
        if region.is_null() {
            return false;
        }
        for rect in overlays {
            let radius = px(16.0);
            let [cut_left, cut_top, cut_right, cut_bottom] = pixel_edges(*rect, scale);
            let cutout = CreateRoundRectRgn(
                cut_left - left,
                cut_top - top,
                cut_right - left + 1,
                cut_bottom - top + 1,
                radius,
                radius,
            );
            if cutout.is_null() {
                DeleteObject(region);
                return false;
            }
            let result = CombineRgn(region, region, cutout, RGN_DIFF);
            DeleteObject(cutout);
            if result == 0 {
                DeleteObject(region);
                return false;
            }
        }
        if SetWindowRgn(window, region, 1) != 0 {
            return true;
        }
        DeleteObject(region);
        false
    }
}

pub fn confirm_clear(owner: usize, folder: &Path) -> bool {
    let text = format!(
        "Remove generated thumbnails and renderer cache files from this folder?\n\n{}",
        folder.display()
    );
    unsafe {
        MessageBoxW(
            owner as HWND,
            wide(text).as_ptr(),
            wide("QuickMPV Cache").as_ptr(),
            MB_OKCANCEL | MB_ICONQUESTION | MB_DEFBUTTON2,
        ) == IDOK
    }
}

pub fn preview_surface(parent: HWND) -> HWND {
    if parent.is_null() {
        return null_mut();
    }
    const BLACK_RECTANGLE: u32 = 4; // SS_BLACKRECT
    unsafe {
        CreateWindowExW(
            0,
            wide("STATIC").as_ptr(),
            null(),
            WS_CHILD | WS_CLIPCHILDREN | BLACK_RECTANGLE,
            0,
            0,
            1,
            1,
            parent,
            null_mut(),
            null_mut(),
            null(),
        )
    }
}

#[link(name = "dwmapi")]
extern "system" {
    fn DwmSetWindowAttribute(window: HWND, attribute: u32, value: *const u32, size: u32) -> i32;
}

pub fn cloak(window: HWND, hidden: bool) -> bool {
    const DWMWA_CLOAK: u32 = 13;
    unsafe { DwmSetWindowAttribute(window, DWMWA_CLOAK, &u32::from(hidden), 4) == 0 }
}

pub fn caption(window: HWND, background: egui::Color32, text: egui::Color32) {
    if high_contrast() {
        return;
    }
    let color =
        |c: egui::Color32| u32::from(c.r()) | (u32::from(c.g()) << 8) | (u32::from(c.b()) << 16);
    let dark = u32::from(crate::theme_picker::luminance(background) < 0.18);
    unsafe {
        DwmSetWindowAttribute(window, 20, &dark, 4);
        DwmSetWindowAttribute(window, 35, &color(background), 4);
        DwmSetWindowAttribute(window, 36, &color(text), 4);
    }
}

pub fn high_contrast() -> bool {
    let mut settings = HIGHCONTRASTW {
        cbSize: std::mem::size_of::<HIGHCONTRASTW>() as u32,
        dwFlags: 0,
        lpszDefaultScheme: null_mut(),
    };
    let okay = unsafe {
        SystemParametersInfoW(
            SPI_GETHIGHCONTRAST,
            settings.cbSize,
            (&mut settings as *mut HIGHCONTRASTW).cast(),
            0,
        )
    };
    okay != 0 && settings.dwFlags & HCF_HIGHCONTRASTON != 0
}

pub fn system_color(index: i32) -> egui::Color32 {
    let color = unsafe { windows_sys::Win32::Graphics::Gdi::GetSysColor(index) };
    egui::Color32::from_rgb(color as u8, (color >> 8) as u8, (color >> 16) as u8)
}

#[link(name = "shell32")]
extern "system" {
    fn SetCurrentProcessExplicitAppUserModelID(id: *const u16) -> i32;
}

pub fn apply_identity() {
    unsafe {
        SetCurrentProcessExplicitAppUserModelID(wide("QuickMPV.Player").as_ptr());
    }
}

pub fn move_surface(window: HWND, rect: Rect, scale: f32, show: bool) {
    if window.is_null() {
        return;
    }
    let [left, top, right, bottom] = pixel_edges(rect, scale);
    unsafe {
        SetWindowPos(
            window,
            HWND_TOP,
            left,
            top,
            (right - left).max(1),
            (bottom - top).max(1),
            SWP_NOACTIVATE | if show { SWP_SHOWWINDOW } else { SWP_HIDEWINDOW },
        );
    }
}

fn pixel_edges(rect: Rect, scale: f32) -> [i32; 4] {
    [rect.left(), rect.top(), rect.right(), rect.bottom()].map(|edge| (edge * scale).round() as i32)
}

#[cfg(test)]
#[test]
fn adjacent_video_regions_share_pixel_edges_at_fractional_scales() {
    let left = Rect::from_min_max(egui::pos2(0.4, 0.6), egui::pos2(93.8, 70.3));
    let right = Rect::from_min_max(egui::pos2(93.8, 0.6), egui::pos2(151.2, 70.3));
    for scale in [1.0, 1.25, 1.5, 1.75, 2.0] {
        let [_, top, seam, bottom] = pixel_edges(left, scale);
        let [start, right_top, _, right_bottom] = pixel_edges(right, scale);
        assert_eq!((seam, top, bottom), (start, right_top, right_bottom));
    }
}

pub fn stop_preview(child: &mut Option<Child>) {
    if let Some(mut process) = child.take() {
        let _ = process.kill();
        std::thread::spawn(move || {
            let _ = process.wait();
        });
    }
}

pub fn modified(time: u64) -> String {
    let file_time = FILETIME {
        dwLowDateTime: time as u32,
        dwHighDateTime: (time >> 32) as u32,
    };
    let mut utc = SYSTEMTIME::default();
    let mut local = SYSTEMTIME::default();
    unsafe {
        if FileTimeToSystemTime(&file_time, &mut utc) == 0
            || SystemTimeToTzSpecificLocalTime(null(), &utc, &mut local) == 0
        {
            return String::new();
        }
    }
    format!(
        "{}/{}/{} {:02}:{:02}",
        local.wMonth, local.wDay, local.wYear, local.wHour, local.wMinute
    )
}

pub fn cache_root() -> PathBuf {
    let base = default_cache_root();
    fs::read_to_string(base.join("cache-directory.txt"))
        .ok()
        .map(|text| PathBuf::from(text.trim_end_matches(['\r', '\n'])))
        .filter(|path| path.is_absolute())
        .unwrap_or(base)
}

pub fn default_cache_root() -> PathBuf {
    std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(std::env::temp_dir)
        .join("QuickMPV")
}

pub fn preview_caches() -> Vec<OsString> {
    use std::os::windows::fs::MetadataExt;
    let mut args = Vec::new();
    let root = cache_root();
    for (name, opt) in [
        ("mpv-shaders-v1", "--gpu-shader-cache-dir="),
        ("mpv-icc-v1", "--icc-cache-dir="),
    ] {
        let folder = root.join(name);
        if fs::create_dir_all(&folder).is_err() {
            continue;
        }
        let Ok(meta) = fs::symlink_metadata(&folder) else {
            continue;
        };
        if !meta.is_dir() || meta.file_attributes() & 0x400 != 0 {
            continue;
        }
        let marker = folder.join(".quickmpv-generated-cache");
        if !marker.is_file()
            && (!fs::read_dir(&folder).is_ok_and(|mut entries| entries.next().is_none())
                || fs::OpenOptions::new()
                    .write(true)
                    .create_new(true)
                    .open(&marker)
                    .is_err())
        {
            continue;
        }
        let mut arg = OsString::from(opt);
        arg.push(folder);
        args.push(arg);
    }
    args
}

pub fn open_folder(
    owner: usize,
    current: PathBuf,
    remember: bool,
    title: &str,
) -> windows::core::Result<Option<PathBuf>> {
    use windows::core::{w, PCWSTR};
    use windows::Win32::System::Com::*;
    use windows::Win32::UI::Shell::*;
    struct Apartment;
    impl Drop for Apartment {
        fn drop(&mut self) {
            unsafe {
                CoUninitialize();
            }
        }
    }
    unsafe {
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
        let _apartment = Apartment;
        let dialog: IFileOpenDialog =
            CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER)?;
        let mut options =
            dialog.GetOptions()? | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST;
        let mut initial = current;
        if !remember {
            options |= FOS_DONTADDTORECENT;
            if !initial.is_dir() {
                initial = std::env::var_os("USERPROFILE")
                    .map(PathBuf::from)
                    .unwrap_or_default();
            }
        }
        dialog.SetOptions(options)?;
        let title = wide(title);
        dialog.SetTitle(PCWSTR(title.as_ptr()))?;
        dialog.SetOkButtonLabel(w!("Select Folder"))?;
        if initial.is_dir() {
            let text = wide(&initial);
            if let Ok(item) =
                SHCreateItemFromParsingName::<_, _, IShellItem>(PCWSTR(text.as_ptr()), None)
            {
                dialog.SetFolder(&item)?;
            }
        }
        if let Err(error) = dialog.Show(Some(windows::Win32::Foundation::HWND(owner as *mut _))) {
            if error.code().0 as u32 == 0x800704c7 {
                return Ok(None);
            }
            return Err(error);
        }
        let name = dialog.GetResult()?.GetDisplayName(SIGDN_FILESYSPATH)?;
        let folder = PathBuf::from(OsString::from_wide(name.as_wide()));
        CoTaskMemFree(Some(name.0.cast()));
        Ok(Some(folder))
    }
}

pub fn player_request(session: &Path, sequence: u64, paths: &[PathBuf]) -> io::Result<()> {
    let payload = serde_json::to_vec(&serde_json::json!({ "replace": true, "paths": paths }))?;
    if payload.len() > 1_048_576 {
        return Err(io::Error::other("Select fewer files at a time."));
    }
    write_atomic(&session.join(format!("{sequence:010}.json")), &payload)
}
