use crate::{icon, platform, Palette};
use eframe::egui::{self, Context, Key};
use std::fs;
use std::io;
use std::os::windows::fs::MetadataExt;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{channel, Receiver};

const GENERATED: &str = ".quickmpv-generated-cache";
const BROWSER: &str = "browser-thumbnails-v1";
const SEEK: &str = "seek-previews-v1";
const SHADERS: &str = "mpv-shaders-v1";
const ICC: &str = "mpv-icc-v1";
const SAVE_STATUS: &str = "Cache folder saved. Renderer caches switch on the next player launch.";

enum Complete {
    Saved,
    Cleared(usize),
}

struct Cache {
    palette: Palette,
    theme_watch: crate::theme_picker::ThemeWatch,
    owner: usize,
    positioned: bool,
    location: PathBuf,
    status: String,
    pending: Option<Receiver<io::Result<Option<Complete>>>>,
}

impl Cache {
    fn work(
        &mut self,
        ctx: &Context,
        task: impl FnOnce() -> io::Result<Option<Complete>> + Send + 'static,
    ) {
        let (send, receive) = channel();
        self.pending = Some(receive);
        let ctx = ctx.clone();
        std::thread::spawn(move || {
            let _ = send.send(task());
            ctx.request_repaint();
        });
    }
}

impl eframe::App for Cache {
    fn update(&mut self, ctx: &Context, frame: &mut eframe::Frame) {
        let window = platform::hwnd(frame);
        self.theme_watch.refresh(ctx, window, &mut self.palette);
        if !self.positioned && !window.is_null() {
            self.positioned = true;
            platform::own_window(window, self.owner);
            platform::caption(window, self.palette.background, self.palette.text);
            platform::place_window(window, self.owner, None, true);
        }
        if ctx.input(|input| input.key_pressed(Key::Escape)) {
            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
        }
        if let Some(result) = self.pending.as_ref().and_then(|work| work.try_recv().ok()) {
            self.pending = None;
            self.status = match result {
                Ok(Some(Complete::Saved)) => {
                    self.location = platform::cache_root();
                    SAVE_STATUS.into()
                }
                Ok(Some(Complete::Cleared(0))) => "Cache cleared.".into(),
                Ok(Some(Complete::Cleared(skipped))) => {
                    format!("Cache cleared. {skipped} in-use files could not be removed.")
                }
                Ok(None) => String::new(),
                Err(error) => error.to_string(),
            };
        }
        let enabled = self.pending.is_none();
        let panel = egui::Frame::new()
            .fill(self.palette.background)
            .inner_margin(16);
        egui::TopBottomPanel::bottom("cache actions")
            .frame(panel)
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    if self.palette.button(ui, "Clear cache…", enabled, false) {
                        let target = self.location.clone();
                        let owner = window as usize;
                        self.work(ctx, move || {
                            if !platform::confirm_clear(owner, &target) {
                                return Ok(None);
                            }
                            clear(&target).map(|count| Some(Complete::Cleared(count)))
                        });
                    }
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if self.palette.button(ui, "Close", true, false) {
                            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                        }
                    });
                });
            });
        egui::CentralPanel::default().frame(panel).show(ctx, |ui| {
            let label = ui.label("Cache folder");
            let location_text = self.location.to_string_lossy();
            let mut location = location_text.as_ref();
            ui.add_sized(
                [ui.available_width(), 32.0],
                egui::TextEdit::singleline(&mut location)
                    .margin(egui::Margin::symmetric(8, 7))
                    .vertical_align(egui::Align::Center),
            )
            .labelled_by(label.id);
            ui.horizontal(|ui| {
                if self.palette.button(ui, "Choose folder…", enabled, true) {
                    let target = self.location.clone();
                    let owner = window as usize;
                    self.work(ctx, move || {
                        let chosen = platform::open_folder(
                            owner,
                            target,
                            true,
                            "Choose a folder for the QuickMPV cache",
                        )
                        .map_err(io::Error::other)?;
                        if let Some(chosen) = chosen {
                            save(&chosen)?;
                            return Ok(Some(Complete::Saved));
                        }
                        Ok(None)
                    });
                }
                if self.palette.button(ui, "Open folder", enabled, false) {
                    let explorer = std::env::var_os("WINDIR").map_or_else(
                        || PathBuf::from("explorer.exe"),
                        |windows| PathBuf::from(windows).join("explorer.exe"),
                    );
                    if let Err(error) = fs::create_dir_all(&self.location)
                        .and_then(|_| platform::command(&explorer).arg(&self.location).spawn())
                    {
                        self.status = error.to_string();
                    }
                }
                if self.palette.button(ui, "Use default", enabled, false) {
                    self.status = "Preparing the cache folder…".into();
                    self.work(ctx, || {
                        save(&platform::default_cache_root())?;
                        Ok(Some(Complete::Saved))
                    });
                }
            });
            ui.add_space(9.0);
            let status = ui.colored_label(self.palette.muted, &self.status);
            ctx.accesskit_node_builder(status.id, |node| {
                node.set_live(egui::accesskit::Live::Polite);
            });
        });
        #[cfg(feature = "capture-qa")]
        crate::capture_frame(ctx);
    }
}

fn save(path: &Path) -> io::Result<()> {
    let path = std::path::absolute(path)?;
    fs::create_dir_all(path.join(BROWSER))?;
    fs::create_dir_all(path.join(SEEK))?;
    let base = platform::default_cache_root();
    fs::create_dir_all(&base)?;
    platform::write_atomic(
        &base.join("cache-directory.txt"),
        path.to_string_lossy().as_bytes(),
    )
}

fn hexadecimal(value: &str, length: usize) -> bool {
    value.len() == length && value.bytes().all(|byte| byte.is_ascii_hexdigit())
}

fn decimal(value: &str) -> bool {
    !value.is_empty() && value.bytes().all(|byte| byte.is_ascii_digit())
}

fn cache_name(name: &str, kind: &str) -> bool {
    match kind {
        BROWSER => name.split_once(".jpg").is_some_and(|(hash, suffix)| {
            hexadecimal(hash, 64)
                && (suffix.is_empty()
                    || suffix
                        .strip_prefix('.')
                        .and_then(|tail| tail.strip_suffix(".tmp"))
                        .is_some_and(|tail| {
                            hexadecimal(tail, 32)
                                || tail.split_once('-').is_some_and(|(process, sequence)| {
                                    decimal(process) && decimal(sequence)
                                })
                        }))
        }),
        SEEK => {
            name.strip_prefix("frame-")
                .and_then(|name| name.strip_suffix(".qmf"))
                .is_some_and(|id| hexadecimal(id, 3))
                || name
                    .strip_prefix("write-")
                    .and_then(|name| name.strip_suffix(".tmp"))
                    .is_some_and(decimal)
        }
        _ => true,
    }
}

fn clear(root: &Path) -> io::Result<usize> {
    let mut skipped = 0;
    for kind in [BROWSER, SEEK, SHADERS, ICC] {
        let directory = root.join(kind);
        match fs::symlink_metadata(&directory) {
            Ok(metadata) if metadata.is_dir() && metadata.file_attributes() & 0x400 == 0 => {}
            Ok(_) => continue,
            Err(error) if error.kind() == io::ErrorKind::NotFound => continue,
            Err(error) => return Err(error),
        }
        if matches!(kind, SHADERS | ICC)
            && !fs::symlink_metadata(directory.join(GENERATED))
                .is_ok_and(|marker| marker.is_file() && marker.file_attributes() & 0x400 == 0)
        {
            continue;
        }
        for entry in fs::read_dir(directory)? {
            let entry = entry?;
            let metadata = fs::symlink_metadata(entry.path())?;
            let name = entry.file_name();
            let name = name.to_string_lossy();
            if metadata.is_file()
                && metadata.file_attributes() & 0x400 == 0
                && name != GENERATED
                && cache_name(&name.to_ascii_lowercase(), kind)
            {
                if fs::remove_file(entry.path()).is_err() {
                    skipped += 1;
                }
            }
        }
    }
    Ok(skipped)
}

pub fn run(root: PathBuf, owner: usize, theme: Option<&str>) -> eframe::Result {
    let palette = Palette::load(&root, theme);
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([650.0, 242.0])
            .with_resizable(false)
            .with_minimize_button(false)
            .with_maximize_button(false)
            .with_taskbar(owner == 0)
            .with_icon(icon(&root)),
        ..Default::default()
    };
    eframe::run_native(
        "QuickMPV Cache",
        options,
        Box::new(move |creation| {
            palette.apply(&creation.egui_ctx);
            Ok(Box::new(Cache {
                palette,
                theme_watch: crate::theme_picker::ThemeWatch::new(&root),
                owner,
                positioned: false,
                location: platform::cache_root(),
                status: String::new(),
                pending: None,
            }))
        }),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn cache_clear_keeps_unmanaged_files() {
        let root = platform::scratch().unwrap();
        for folder in [BROWSER, SEEK, SHADERS, ICC] {
            fs::create_dir(root.join(folder)).unwrap();
        }
        let files = [
            (BROWSER, format!("{}.jpg", "A".repeat(64)), true),
            (BROWSER, "personal.jpg".into(), false),
            (SEEK, "frame-002.qmf".into(), true),
            (SEEK, "recording.qmf".into(), false),
            (SHADERS, GENERATED.into(), false),
            (SHADERS, "generated".into(), true),
            (ICC, "personal.icc".into(), false),
        ];
        for (folder, name, _) in &files {
            fs::write(root.join(folder).join(name), []).unwrap();
        }
        assert_eq!(clear(&root).unwrap(), 0);
        for (folder, name, deleted) in files {
            let path = root.join(folder).join(name);
            assert_eq!(path.exists(), !deleted);
            if !deleted {
                fs::remove_file(path).unwrap();
            }
        }
        for folder in [BROWSER, SEEK, SHADERS, ICC] {
            fs::remove_dir(root.join(folder)).unwrap();
        }
        fs::remove_dir(root).unwrap();
    }
}
