#![windows_subsystem = "windows"]

mod cache_settings;
mod platform;
mod quick_preview;
mod theme_picker;
mod thumbnails;

use eframe::egui::{
    self, pos2, vec2, Color32, Context, Key, Modifiers, Rect, RichText, Sense, Stroke, Ui,
};
use quickmpv_browser::{scan, Index};
use std::collections::{BTreeSet, HashSet};
use std::ffi::OsString;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::process::{Child, Stdio};
use std::ptr::null_mut;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{channel, Receiver};
use std::sync::Arc;
use std::time::{Duration, Instant};
use thumbnails::{Frame, Priority, Thumbnails, FRAME_COUNT, POSTER};
const THUMBNAIL_SETTLE: Duration = Duration::from_millis(160);
use windows_sys::Win32::Foundation::HWND;

const SORTS: &[&str] = &["Name", "Newest first", "Largest first", "Media type"];
const VIEWS: &[&str] = &["Gallery", "Details", "List"];
const SIZES: &[&str] = &["Small", "Medium", "Large", "Extra large"];
const WIDTHS: &[f32] = &[120.0, 160.0, 200.0, 240.0];

struct GalleryRows {
    width: f32,
    columns: usize,
    tops: Vec<f32>,
}

struct Palette {
    id: String,
    background: Color32,
    panel: Color32,
    hover: Color32,
    selected: Color32,
    line: Color32,
    accent: Color32,
    on_accent: Color32,
    text: Color32,
    muted: Color32,
}

impl Palette {
    fn load(root: &Path, requested: Option<&str>) -> Self {
        let config = root.join("portable_config");
        let prefs = fs::read_to_string(config.join("quick-preferences.conf")).unwrap_or_default();
        let saved = theme_picker::saved_theme(&prefs);
        let id = requested
            .filter(|v| !v.is_empty())
            .or(saved)
            .unwrap_or("c2");
        let catalog = fs::read_to_string(config.join("quick-theme.json"))
            .ok()
            .and_then(|text| serde_json::from_str::<serde_json::Value>(&text).ok())
            .unwrap_or_default();
        let theme = catalog["themes"]
            .as_array()
            .and_then(|array| array.iter().find(|row| row[0] == id));
        let custom = theme_picker::parse_custom(id);
        let color = |role, fallback| {
            if let Some((colors, _)) = custom {
                if let Some(index) = theme_picker::ROLES.iter().position(|&name| name == role) {
                    return colors[index];
                }
            }
            let value = catalog["roles"]
                .as_array()
                .and_then(|roles| roles.iter().position(|x| x == role))
                .and_then(|index| theme.and_then(|row| row[index + 2].as_str()))
                .and_then(|hex| u32::from_str_radix(hex, 16).ok())
                .unwrap_or(fallback);
            rgb(value)
        };
        let id = if custom.is_some() || theme.is_some() {
            id
        } else {
            "c2"
        }
        .to_owned();
        if platform::high_contrast() {
            use windows_sys::Win32::Graphics::Gdi::*;
            let system = platform::system_color;
            return Self {
                id,
                background: system(COLOR_WINDOW),
                panel: system(COLOR_WINDOW),
                hover: system(COLOR_BTNFACE),
                selected: system(COLOR_HIGHLIGHT),
                line: system(COLOR_WINDOWFRAME),
                accent: system(COLOR_HIGHLIGHT),
                on_accent: system(COLOR_HIGHLIGHTTEXT),
                text: system(COLOR_WINDOWTEXT),
                muted: system(COLOR_WINDOWTEXT),
            };
        }
        Self {
            id,
            background: color("background", 0x0B1940),
            panel: color("panel", 0x14254D),
            hover: color("hover", 0x253868),
            selected: color("selected", 0x34477E),
            line: color("line", 0x455986),
            accent: color("accent", 0x9AA5FF),
            on_accent: color("on_accent", 0x0B1940),
            text: color("text", 0xEEF0FF),
            muted: color("muted", 0xC3CBEF),
        }
    }

    fn apply_style(&self, ctx: &Context) {
        let mut style = (*ctx.style()).clone();
        style.visuals.dark_mode = theme_picker::luminance(self.background) < 0.18;
        style.visuals.override_text_color = Some(self.text);
        style.visuals.panel_fill = self.background;
        style.visuals.window_fill = self.panel;
        style.visuals.extreme_bg_color = self.background;
        style.visuals.faint_bg_color = self.hover;
        style.visuals.selection.bg_fill = self.selected;
        style.visuals.selection.stroke = Stroke::new(1.0_f32, self.accent);
        for widget in [
            &mut style.visuals.widgets.inactive,
            &mut style.visuals.widgets.hovered,
            &mut style.visuals.widgets.active,
        ] {
            widget.bg_stroke = Stroke::new(1.0_f32, self.line);
            widget.bg_fill = self.panel;
            widget.weak_bg_fill = self.panel;
            widget.fg_stroke = Stroke::new(1.0_f32, self.text);
            widget.corner_radius = egui::CornerRadius::same(5);
        }
        style.visuals.widgets.hovered.weak_bg_fill = self.hover;
        style.visuals.widgets.active.weak_bg_fill = self.selected;
        style.spacing.item_spacing = vec2(7.0, 7.0);
        style.spacing.interact_size.y = 32.0;
        style.spacing.button_padding = vec2(11.0, 5.0);
        ctx.set_style(style);
    }

    fn apply(&self, ctx: &Context) {
        self.apply_style(ctx);
        if let Some(win) = std::env::var_os("WINDIR") {
            if let Ok(bytes) = fs::read(PathBuf::from(win).join("Fonts/segoeui.ttf")) {
                let mut fonts = egui::FontDefinitions::default();
                fonts.font_data.insert(
                    "Segoe UI".into(),
                    Arc::new(egui::FontData::from_owned(bytes)),
                );
                fonts
                    .families
                    .entry(egui::FontFamily::Proportional)
                    .or_default()
                    .insert(0, "Segoe UI".into());
                ctx.set_fonts(fonts);
            }
        }
    }

    fn button(&self, ui: &mut Ui, label: &str, enabled: bool, primary: bool) -> bool {
        let text = if primary && enabled {
            self.on_accent
        } else {
            self.text
        };
        let mut button = egui::Button::new(RichText::new(label).color(text));
        if primary && enabled {
            button = button.fill(self.accent).stroke(Stroke::NONE);
        }
        ui.add_enabled(enabled, button).clicked()
    }
}

fn rgb(value: u32) -> Color32 {
    Color32::from_rgb((value >> 16) as u8, (value >> 8) as u8, value as u8)
}

struct Scan {
    cancel: Arc<AtomicBool>,
    receiver: Receiver<io::Result<Index>>,
    folder: PathBuf,
}

struct Quick {
    process: Child,
    path: PathBuf,
}

struct Browser {
    launcher: PathBuf,
    engine: PathBuf,
    path: String,
    settings_path: PathBuf,
    settings: platform::Settings,
    palette: Palette,
    theme_watch: theme_picker::ThemeWatch,
    scan: Option<Scan>,
    picker: Option<Receiver<windows::core::Result<Option<PathBuf>>>>,
    index: Option<Index>,
    visible: Vec<i32>,
    filter: String,
    selected: BTreeSet<PathBuf>,
    focused: Option<usize>,
    pending_focus: Option<usize>,
    arrow_navigation: Option<(bool, Modifiers)>,
    anchor: Option<usize>,
    library_focus: bool,
    file_widgets: HashSet<egui::Id>,
    queue: Vec<PathBuf>,
    queue_item: Option<usize>,
    status: String,
    muted: bool,
    inline: Option<Child>,
    inline_path: Option<PathBuf>,
    inline_rect: Option<Rect>,
    inline_geometry: Option<(Rect, u32, bool)>,
    surface: HWND,
    quick: Option<Quick>,
    player: Option<(Child, PathBuf)>,
    sequence: u64,
    thumbs: Thumbnails,
    hover: Option<(usize, u8)>,
    shown: Option<(PathBuf, egui::TextureHandle)>,
    recent_scrub: Option<(Frame, Instant)>,
    preview_height: f32,
    gallery_rows: Option<GalleryRows>,
    gallery_still: Option<(PathBuf, egui::TextureHandle)>,
    #[cfg(feature = "capture-qa")]
    hover_qa: Option<HoverQa>,
}

impl Browser {
    fn new(root: PathBuf, initial: Option<PathBuf>, theme: Option<&str>, ctx: &Context) -> Self {
        let settings_path = root.join("portable_config/browser-settings.txt");
        let settings = platform::Settings::load(&settings_path);
        let palette = Palette::load(&root, theme);
        palette.apply(ctx);
        let engine = root.join("mpv.exe");
        let launcher = root.join("QuickMPV.exe");
        let initial = initial
            .or_else(|| settings.remember.then(|| settings.folder.clone()))
            .filter(|path| path.is_dir());
        let mut browser = Self {
            launcher,
            engine: engine.clone(),
            path: String::new(),
            settings_path,
            settings,
            palette,
            theme_watch: theme_picker::ThemeWatch::new(&root),
            scan: None,
            picker: None,
            index: None,
            visible: Vec::new(),
            filter: String::new(),
            selected: BTreeSet::new(),
            focused: None,
            pending_focus: None,
            arrow_navigation: None,
            anchor: None,
            library_focus: false,
            file_widgets: HashSet::new(),
            queue: Vec::new(),
            queue_item: None,
            status: String::new(),
            muted: true,
            inline: None,
            inline_path: None,
            inline_rect: None,
            inline_geometry: None,
            surface: null_mut(),
            quick: None,
            player: None,
            sequence: 0,
            thumbs: Thumbnails::new(engine),
            hover: None,
            shown: None,
            recent_scrub: None,
            preview_height: 0.0,
            gallery_rows: None,
            gallery_still: None,
            #[cfg(feature = "capture-qa")]
            hover_qa: std::env::var_os("QUICKMPV_HOVER_QA")
                .map(|output| HoverQa::new(PathBuf::from(output))),
        };
        if let Some(folder) = initial {
            browser.load(folder, ctx);
        }
        browser
    }

    fn save(&mut self, remember: bool) {
        if let Err(error) = self.settings.save(&self.settings_path, remember) {
            self.status = format!("Could not save browser settings. {error}");
        }
    }

    fn load(&mut self, folder: PathBuf, ctx: &Context) {
        if let Some(old) = self.scan.take() {
            old.cancel.store(true, Ordering::Relaxed);
        }
        let Ok(folder) = std::path::absolute(folder) else {
            self.status = "Could not read folder.".into();
            return;
        };
        let (sender, receiver) = channel();
        let cancel = Arc::new(AtomicBool::new(false));
        let cancelled = cancel.clone();
        let target = folder.clone();
        let recursive = self.settings.recursive;
        let ctx = ctx.clone();
        std::thread::spawn(move || {
            let result = scan(&target, recursive, || cancelled.load(Ordering::Relaxed));
            let _ = sender.send(result);
            ctx.request_repaint();
        });
        self.status = "Scanning folder…".into();
        self.scan = Some(Scan {
            cancel,
            receiver,
            folder,
        });
    }

    fn poll(&mut self, ctx: &Context) {
        if let Some(result) = self
            .picker
            .as_ref()
            .and_then(|picker| picker.try_recv().ok())
        {
            self.picker = None;
            match result {
                Ok(Some(folder)) => self.load(folder, ctx),
                Ok(None) => {}
                Err(error) => self.status = format!("Could not open the folder picker. {error}"),
            }
        }
        if let Some(result) = self
            .scan
            .as_ref()
            .and_then(|scan| scan.receiver.try_recv().ok())
        {
            let scan = self.scan.take().unwrap();
            match result {
                Ok(index) => {
                    self.stop_inline();
                    self.path = scan.folder.to_string_lossy().into_owned();
                    self.settings.folder = scan.folder;
                    self.index = Some(index);
                    self.refresh();
                    self.save(false);
                }
                Err(error) => self.status = format!("Could not read folder. {error}"),
            }
        }
        if self
            .quick
            .as_mut()
            .is_some_and(|quick| quick.process.try_wait().ok().flatten().is_some())
        {
            self.quick = None;
        }
        if self
            .inline
            .as_mut()
            .is_some_and(|child| child.try_wait().ok().flatten().is_some())
        {
            self.stop_inline();
        }
        self.thumbs.poll(ctx);
        if self.inline.is_some() || self.quick.is_some() {
            ctx.request_repaint_after(Duration::from_millis(150));
        }
    }

    fn refresh(&mut self) {
        self.gallery_rows = None;
        self.pending_focus = None;
        self.visible = self
            .index
            .as_mut()
            .map(|index| {
                index.query(
                    self.settings.sort,
                    &self.filter.trim().encode_utf16().collect::<Vec<_>>(),
                )
            })
            .unwrap_or_default();
        let visible: BTreeSet<_> = self
            .visible
            .iter()
            .filter_map(|&index| self.index.as_ref()?.media().get(index as usize))
            .map(|media| media.path())
            .collect();
        self.selected.retain(|path| visible.contains(path));
        self.focused = self.visible.iter().position(|&index| {
            self.index.as_ref().is_some_and(|library| {
                self.selected
                    .contains(&library.media()[index as usize].path())
            })
        });
        self.anchor = self.focused;
        self.hover = None;
        self.shown = None;
        if self
            .inline_path
            .as_ref()
            .is_some_and(|path| !self.selected.contains(path))
        {
            self.stop_inline();
        }
        if self.index.is_none() {
            return;
        }
        self.status = match self.visible.len() {
            0 if self.filter.trim().is_empty() => "No supported media in this folder".into(),
            0 => "No files match the filter".into(),
            1 => "1 file".into(),
            count => format!("{count} files"),
        };
    }

    fn file(&self, visible: usize) -> Option<&quickmpv_browser::Media> {
        self.index
            .as_ref()?
            .media()
            .get(*self.visible.get(visible)? as usize)
    }

    fn primary(&self) -> Option<usize> {
        self.focused
            .filter(|&index| {
                self.file(index)
                    .is_some_and(|media| self.selected.contains(&media.path()))
            })
            .or_else(|| {
                (0..self.visible.len()).find(|&index| {
                    self.file(index)
                        .is_some_and(|media| self.selected.contains(&media.path()))
                })
            })
    }

    fn selected_paths(&self) -> Vec<PathBuf> {
        (0..self.visible.len())
            .filter_map(|row| self.file(row).map(|media| media.path()))
            .filter(|path| self.selected.contains(path))
            .collect()
    }

    fn select_all(&mut self) {
        self.selected = (0..self.visible.len())
            .filter_map(|row| self.file(row).map(|media| media.path()))
            .collect();
        if !self.visible.is_empty() && self.focused.is_none() {
            self.focused = Some(0);
        }
        self.library_focus = true;
    }

    fn select(&mut self, row: usize, modifiers: Modifiers) {
        let Some(path) = self.file(row).map(|media| media.path()) else {
            return;
        };
        if !modifiers.ctrl {
            self.selected.clear();
        }
        if modifiers.shift {
            let anchor = self.anchor.unwrap_or(row);
            let paths: Vec<_> = (anchor.min(row)..=anchor.max(row))
                .filter_map(|i| self.file(i).map(|media| media.path()))
                .collect();
            self.selected.extend(paths);
        } else if modifiers.ctrl && self.selected.contains(&path) {
            self.selected.remove(&path);
        } else {
            self.selected.insert(path);
        }
        if !modifiers.shift {
            self.anchor = Some(row);
        }
        self.focused = Some(row);
        self.library_focus = true;
        if self
            .inline_path
            .as_ref()
            .is_some_and(|path| !self.selected.contains(path))
        {
            self.stop_inline();
        }
    }

    fn stop_inline(&mut self) {
        platform::stop_preview(&mut self.inline);
        self.inline_path = None;
    }

    fn toggle_inline(&mut self) {
        if self.inline.is_some() {
            self.stop_inline();
            return;
        }
        let Some(path) = self
            .primary()
            .and_then(|row| self.file(row))
            .map(|media| media.path())
        else {
            return;
        };
        if !self.engine.is_file() {
            self.status = "Open a file once to install the mpv engine.".into();
            return;
        }
        if self.surface.is_null() {
            self.status = "Could not create the preview surface.".into();
            return;
        }
        let mut player = platform::command(&self.engine);
        player
            .args([
                "--no-config",
                "--no-terminal",
                "--idle=no",
                "--no-input-vo-keyboard",
                "--input-cursor=no",
                "--osc=no",
                "--no-media-controls",
                "--vo=gpu",
                "--gpu-context=win",
                "--hwdec=auto-safe",
            ])
            .args(platform::preview_caches())
            .arg(format!("--wid={}", self.surface as u32));
        if self.muted {
            player.arg("--mute=yes");
        }
        match player.arg("--").arg(&path).spawn() {
            Ok(child) => {
                self.inline = Some(child);
                self.inline_path = Some(path);
            }
            Err(error) => self.status = format!("Could not start preview. {error}"),
        }
    }

    fn dismiss_quick(&mut self) {
        // Closing the child's stdin lets the preview dispose of its renderer normally.
        self.quick = None;
    }

    fn quick_preview(&mut self, hwnd: HWND) {
        let Some(path) = self
            .primary()
            .and_then(|row| self.file(row))
            .map(|media| media.path())
        else {
            return;
        };
        if !self.engine.is_file() {
            self.status = "Open a file once to install the mpv engine.".into();
            return;
        }
        if !path.is_file() {
            self.status = "This file is no longer available.".into();
            return;
        }
        let same = self.quick.as_ref().is_some_and(|quick| quick.path == path);
        self.dismiss_quick();
        if same {
            return;
        }
        self.stop_inline();
        let result = std::env::current_exe()
            .and_then(|executable| {
                platform::command(&executable)
                    .arg("--preview")
                    .arg((hwnd as usize).to_string())
                    .arg(&path)
                    .arg(if self.muted { "mute" } else { "audio" })
                    .arg(&self.palette.id)
                    .stdin(Stdio::piped())
                    .spawn()
            })
            .map(|process| Quick { process, path });
        match result {
            Ok(quick) => self.quick = Some(quick),
            Err(error) => self.status = format!("Could not open Quick Preview. {error}"),
        }
    }

    fn open_files(&mut self, paths: Vec<PathBuf>, queue: bool) {
        self.dismiss_quick();
        self.stop_inline();
        let paths: Vec<_> = paths.into_iter().filter(|path| path.is_file()).collect();
        if paths.is_empty() {
            self.status = "The selected files are no longer available.".into();
            return;
        }
        let start = |launcher: &Path| {
            let mut command = platform::command(launcher);
            command.env_remove(platform::SESSION);
            command
        };
        let result = (|| -> io::Result<()> {
            if self.settings.separate && !queue {
                for path in &paths {
                    start(&self.launcher).arg(path).spawn()?;
                }
            } else if !self.engine.is_file() {
                start(&self.launcher).args(&paths).spawn()?;
            } else {
                if self.player.as_mut().is_none_or(|(child, path)| {
                    !path.is_dir() || child.try_wait().ok().flatten().is_some()
                }) {
                    let session = platform::scratch()?;
                    let child = start(&self.launcher)
                        .env(platform::SESSION, &session)
                        .spawn()?;
                    self.player = Some((child, session));
                }
                self.sequence += 1;
                let (_, session) = self.player.as_ref().unwrap();
                platform::player_request(session, self.sequence, &paths)?;
            }
            Ok(())
        })();
        self.status = match result {
            Ok(()) => format!(
                "Opened {} {}",
                paths.len(),
                if paths.len() == 1 { "file" } else { "files" }
            ),
            Err(error) => format!("Could not open media. {error}"),
        };
    }

    fn add_queue(&mut self) {
        for path in self.selected_paths() {
            if !self.queue.contains(&path) {
                self.queue.push(path);
            }
        }
        if self.queue_item.is_none() && !self.queue.is_empty() {
            self.queue_item = Some(0);
        }
    }

    fn library_has_focus(&self, ctx: &Context) -> bool {
        let focus = ctx.memory(|memory| memory.focused());
        self.library_focus && focus.is_none_or(|id| self.file_widgets.contains(&id))
    }

    fn keys(&mut self, ctx: &Context, hwnd: HWND) {
        let arrow = self.arrow_navigation.take();
        if !self.library_has_focus(ctx) {
            return;
        }
        let (none, all, enter, space) = ctx.input_mut(|input| {
            (
                input.consume_key(Modifiers::CTRL | Modifiers::SHIFT, Key::A),
                input.consume_key(Modifiers::CTRL, Key::A),
                input.consume_key(Modifiers::NONE, Key::Enter),
                input.consume_key(Modifiers::NONE, Key::Space),
            )
        });
        if all {
            self.select_all();
        }
        if none {
            self.selected.clear();
        }
        if enter && !self.selected.is_empty() {
            self.open_files(self.selected_paths(), false);
        }
        if space {
            self.quick_preview(hwnd);
        }
        if let Some((next, modifiers)) = arrow.filter(|_| !self.visible.is_empty()) {
            let row = self.focused.unwrap_or(0);
            let row = if next {
                (row + 1).min(self.visible.len() - 1)
            } else {
                row.saturating_sub(1)
            };
            self.select(row, modifiers);
            self.pending_focus = Some(row);
        }
    }

    fn needs_folder(&self) -> bool {
        self.index.is_none() && self.scan.is_none()
    }

    fn choose_folder(&mut self, ui: &mut Ui, hwnd: HWND) {
        if !self
            .palette
            .button(ui, "Choose folder…", self.picker.is_none(), true)
        {
            return;
        }
        let owner = hwnd as usize;
        let initial = PathBuf::from(&self.path);
        let remember = self.settings.remember;
        let ctx = ui.ctx().clone();
        let (send, receive) = channel();
        self.picker = Some(receive);
        std::thread::spawn(move || {
            let _ = send.send(platform::open_folder(
                owner,
                initial,
                remember,
                "Choose a media folder",
            ));
            ctx.request_repaint();
        });
    }

    fn toolbar(&mut self, ui: &mut Ui, hwnd: HWND) {
        ui.horizontal(|ui| {
            ui.label(RichText::new("Media browser").size(22.0).strong());
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                if ui
                    .checkbox(&mut self.settings.remember, "Remember last folder")
                    .changed()
                {
                    self.save(true);
                }
                if ui
                    .checkbox(&mut self.settings.recursive, "Include subfolders")
                    .changed()
                {
                    self.save(false);
                    let folder = self
                        .scan
                        .as_ref()
                        .map(|scan| scan.folder.clone())
                        .unwrap_or_else(|| self.settings.folder.clone());
                    if !folder.as_os_str().is_empty() {
                        self.load(folder, ui.ctx());
                    }
                }
            });
        });
        ui.add_space(6.0);
        ui.horizontal(|ui| {
            let path = ui.add_sized(
                [
                    (ui.available_width() - if self.needs_folder() { 80.0 } else { 220.0 })
                        .max(80.0),
                    32.0,
                ],
                egui::TextEdit::singleline(&mut self.path)
                    .hint_text("Media folder")
                    .margin(egui::Margin::symmetric(8, 7))
                    .vertical_align(egui::Align::Center)
                    .desired_width(f32::INFINITY),
            );
            ui.ctx().accesskit_node_builder(path.id, |node| {
                node.set_label("Media folder");
            });
            if path.has_focus() {
                self.library_focus = false;
            }
            if path.lost_focus()
                && ui.input(|input| input.key_pressed(Key::Enter))
                && !self.path.trim().is_empty()
            {
                self.load(PathBuf::from(self.path.trim().trim_matches('"')), ui.ctx());
            }
            if !self.needs_folder() {
                self.choose_folder(ui, hwnd);
            }
            if self.palette.button(ui, "Cache…", true, false) {
                if let Err(error) = std::env::current_exe().and_then(|executable| {
                    platform::command(&executable)
                        .arg("--cache")
                        .arg((hwnd as usize).to_string())
                        .arg(&self.palette.id)
                        .spawn()
                }) {
                    self.status = format!("Could not open Cache Settings. {error}");
                }
            }
        });
        ui.add_space(5.0);
        ui.horizontal_wrapped(|ui| {
            let find = ui.label("Find files");
            let search = ui
                .add_sized(
                    [155.0, 32.0],
                    egui::TextEdit::singleline(&mut self.filter)
                        .desired_width(155.0)
                        .margin(egui::Margin::symmetric(8, 7))
                        .vertical_align(egui::Align::Center),
                )
                .labelled_by(find.id);
            if search.has_focus() {
                self.library_focus = false;
            }
            if search.changed() {
                self.refresh();
            }
            let mut sort = self.settings.sort as usize;
            ui.label("Sort");
            if choice(ui, "Sort", &mut sort, SORTS) {
                self.settings.sort = sort as i32;
                self.refresh();
                self.save(false);
            }
            ui.label("View");
            if choice(ui, "View", &mut self.settings.view, VIEWS) {
                self.save(false);
            }
            ui.label("Thumbnails");
            let resized = ui
                .add_enabled_ui(self.settings.view == 0, |ui| {
                    choice(ui, "Thumbnails", &mut self.settings.thumbnail, SIZES)
                })
                .inner;
            if resized {
                self.save(false);
            }
        });
    }

    fn library(&mut self, ui: &mut Ui, hwnd: HWND) {
        self.file_widgets.clear();
        egui::Frame::new()
            .fill(self.palette.panel)
            .inner_margin(10)
            .show(ui, |ui| {
                ui.horizontal(|ui| {
                    if self
                        .palette
                        .button(ui, "Select all", !self.visible.is_empty(), false)
                    {
                        self.select_all();
                        ui.memory_mut(|memory| {
                            if let Some(id) = memory.focused() {
                                memory.surrender_focus(id);
                            }
                        });
                        ui.ctx().request_repaint();
                    }
                    if self
                        .palette
                        .button(ui, "Select none", !self.selected.is_empty(), false)
                    {
                        self.selected.clear();
                        self.stop_inline();
                        self.library_focus = true;
                        ui.memory_mut(|memory| {
                            if let Some(id) = memory.focused() {
                                memory.surrender_focus(id);
                            }
                        });
                        ui.ctx().request_repaint();
                    }
                    if !self.selected.is_empty() {
                        ui.colored_label(
                            self.palette.muted,
                            format!("{} selected", self.selected.len()),
                        );
                    }
                });
                let height = (ui.available_height() - 47.0).max(0.0);
                let starting_hover = self.hover;
                self.hover = None;
                if self.visible.is_empty() {
                    ui.allocate_ui_with_layout(
                        vec2(ui.available_width(), height),
                        egui::Layout::top_down(egui::Align::Center),
                        |ui| {
                            ui.set_min_height(height);
                            ui.add_space((height * 0.5 - 16.0).max(0.0));
                            if self.needs_folder() {
                                self.choose_folder(ui, hwnd);
                            } else if self.scan.is_none() && !self.filter.trim().is_empty() {
                                ui.label("No files match the filter");
                                if ui.button("Clear filter").clicked() {
                                    self.filter.clear();
                                    self.refresh();
                                }
                            }
                        },
                    );
                } else if self.settings.view == 0 {
                    let scroll = ui.input(|input| {
                        if input.modifiers.ctrl && ui.rect_contains_pointer(ui.max_rect()) {
                            input.raw_scroll_delta.y
                        } else {
                            0.0
                        }
                    });
                    if scroll.abs() >= 1.0 {
                        self.settings.thumbnail = (self.settings.thumbnail as i32
                            + if scroll > 0.0 { 1 } else { -1 })
                        .clamp(0, 3) as usize;
                        ui.input_mut(|input| {
                            input.smooth_scroll_delta.y = 0.0;
                        });
                        self.save(false);
                    }
                    let width =
                        WIDTHS[self.settings.thumbnail].min((ui.available_width() - 19.0).max(1.0));
                    let columns = ((ui.available_width() - 9.0 + ui.spacing().item_spacing.x)
                        / (width + 10.0 + ui.spacing().item_spacing.x))
                        .floor()
                        .max(1.0) as usize;
                    self.gallery(ui, width, columns, height);
                } else {
                    let details = self.settings.view == 1;
                    if details {
                        detail_row(
                            ui,
                            ["Name", "Type", "Size", "Modified"],
                            self.palette.hover,
                            self.palette.text,
                        );
                    }
                    egui::ScrollArea::vertical()
                        .id_salt("file rows")
                        .max_height((height - if details { 29.0 } else { 0.0 }).max(0.0))
                        .auto_shrink(false)
                        .show_rows(ui, 24.0, self.visible.len(), |ui, rows| {
                            if let Some(target) =
                                self.pending_focus.filter(|row| !rows.contains(row))
                            {
                                let step = 24.0 + ui.spacing().item_spacing.y;
                                let y =
                                    ui.cursor().top() + (target as f32 - rows.start as f32) * step;
                                ui.scroll_to_rect(
                                    Rect::from_min_size(
                                        pos2(ui.cursor().left(), y),
                                        vec2(1.0, 24.0),
                                    ),
                                    Some(egui::Align::Center),
                                );
                            }
                            for row in rows {
                                let media = self.file(row).unwrap();
                                let selected = self.selected.contains(&media.path());
                                let (name, relative, kind, size, date) = (
                                    media.name(),
                                    media.relative(),
                                    media.kind(),
                                    file_size(media.size),
                                    platform::modified(media.modified),
                                );
                                let fill = if selected {
                                    self.palette.selected
                                } else {
                                    self.palette.panel
                                };
                                let response = if details {
                                    detail_row(
                                        ui,
                                        [&name, &kind, &size, &date],
                                        fill,
                                        self.palette.text,
                                    )
                                } else {
                                    ui.add_sized(
                                        [ui.available_width(), 24.0],
                                        egui::Button::new(&name).fill(fill).frame(selected),
                                    )
                                };
                                let response = response.on_hover_text(relative);
                                self.file_response(ui, response, row);
                            }
                        });
                }
                ui.separator();
                ui.horizontal_wrapped(|ui| {
                    let any = !self.selected.is_empty();
                    if self.palette.button(ui, "Open selected", any, true) {
                        self.open_files(self.selected_paths(), false);
                    }
                    if self.palette.button(ui, "Quick Preview", any, false) {
                        self.quick_preview(hwnd);
                    }
                    if self.palette.button(ui, "Add to queue", any, false) {
                        self.add_queue();
                    }
                    if ui
                        .checkbox(&mut self.settings.separate, "Separate windows")
                        .changed()
                    {
                        self.save(false);
                    }
                });
                if starting_hover != self.hover {
                    ui.ctx().request_repaint();
                }
            });
    }

    fn gallery(&mut self, ui: &mut Ui, width: f32, columns: usize, height: f32) {
        if self
            .gallery_rows
            .as_ref()
            .is_none_or(|rows| rows.columns != columns || rows.width != width)
        {
            let font = egui::TextStyle::Body.resolve(ui.style());
            let line = ui.fonts(|fonts| fonts.row_height(&font));
            let mut tops = vec![0.0];
            let base = width * 9.0 / 16.0 + 12.0;
            for row in (0..self.visible.len()).step_by(columns) {
                let text = (row..(row + columns).min(self.visible.len()))
                    .filter_map(|item| self.file(item))
                    .map(|media| {
                        ui.painter()
                            .layout(media.name(), font.clone(), self.palette.text, width - 2.0)
                            .size()
                            .y
                    })
                    .fold(line, f32::max);
                tops.push(
                    tops.last().copied().unwrap_or(0.0) + base + text + ui.spacing().item_spacing.y,
                );
            }
            self.gallery_rows = Some(GalleryRows {
                width,
                columns,
                tops,
            });
        }
        let rows = self.gallery_rows.take().unwrap();
        let tops = &rows.tops;
        egui::ScrollArea::vertical()
            .id_salt("gallery")
            .max_height(height)
            .auto_shrink(false)
            .show_viewport(ui, |ui, viewport| {
                let first = tops
                    .partition_point(|&top| top <= viewport.min.y)
                    .saturating_sub(1)
                    .min(tops.len() - 2);
                let last = tops
                    .partition_point(|&top| top < viewport.max.y)
                    .min(tops.len() - 1)
                    .max(first + 1);
                let origin = ui.cursor().top();
                if let Some(target) = self.pending_focus.map(|row| row / columns) {
                    if target < first || target >= last {
                        ui.scroll_to_rect(
                            Rect::from_min_max(
                                pos2(ui.cursor().left(), origin + tops[target]),
                                pos2(ui.cursor().left() + 1.0, origin + tops[target + 1]),
                            ),
                            Some(egui::Align::Center),
                        );
                    }
                }
                ui.add_space(tops[first]);
                for row in first..last {
                    let tile_height = tops[row + 1] - tops[row] - ui.spacing().item_spacing.y;
                    ui.horizontal_top(|ui| {
                        for item in row * columns..((row + 1) * columns).min(self.visible.len()) {
                            self.tile(ui, item, width, tile_height);
                        }
                    });
                }
                ui.set_min_height(
                    origin + tops.last().copied().unwrap_or(0.0) - ui.min_rect().top(),
                );
            });
        self.gallery_rows = Some(rows);
        if self.hover.is_none() {
            self.gallery_still = None;
        }
    }

    fn file_response(&mut self, ui: &Ui, response: egui::Response, row: usize) {
        self.file_widgets.insert(response.id);
        if self.pending_focus == Some(row) {
            response.request_focus();
            self.pending_focus = None;
            ui.ctx().request_repaint();
        }
        if response.has_focus() && self.pending_focus.is_none() {
            self.library_focus = true;
            self.focused = Some(row);
        }
        if response.clicked() || response.double_clicked() {
            response.request_focus();
            self.select(row, ui.input(|input| input.modifiers));
            ui.ctx().request_repaint();
        }
        if response.double_clicked() {
            self.open_files(self.selected_paths(), false);
        }
    }

    fn tile(&mut self, ui: &mut Ui, row: usize, width: f32, height: f32) {
        let media = self.file(row).unwrap();
        let path = media.path();
        let name = media.name();
        let tooltip = format!("{}\n{}", media.relative(), file_size(media.size));
        let poster = media.video.then(|| Frame::new(media, POSTER, false));
        let (rect, response) = ui.allocate_exact_size(vec2(width + 10.0, height), Sense::click());
        let picture =
            Rect::from_min_size(rect.min + vec2(5.0, 5.0), vec2(width, width * 9.0 / 16.0));
        let selected = self.selected.contains(&path);
        let scrub_bucket = response.hover_pos().and_then(|pointer| {
            picture.contains(pointer).then(|| {
                (((pointer.x - picture.left()) / picture.width() * f32::from(FRAME_COUNT)).floor()
                    as u8)
                    .min(FRAME_COUNT - 1)
            })
        });
        ui.painter().rect(
            rect,
            6.0,
            if selected {
                self.palette.selected
            } else {
                self.palette.background
            },
            Stroke::new(
                1.0_f32,
                if response.has_focus() {
                    self.palette.accent
                } else if response.hovered() {
                    self.palette.hover
                } else {
                    self.palette.line
                },
            ),
            egui::StrokeKind::Inside,
        );
        ui.painter().rect_filled(picture, 3.0, self.palette.hover);
        if let Some(poster) = poster {
            let scrub = scrub_bucket;
            let exact = scrub.map(|bucket| Frame::new(self.file(row).unwrap(), bucket, false));
            if let Some(bucket) = scrub.filter(|_| self.inline.is_none()) {
                self.hover = Some((row, bucket));
            }
            let scrub_image = exact
                .as_ref()
                .and_then(|frame| self.scrub_image(frame, ui.ctx()));
            let image = scrub_image
                .or_else(|| {
                    if scrub.is_some() {
                        self.gallery_still
                            .as_ref()
                            .filter(|(shown, _)| *shown == path)
                            .map(|(_, image)| image.clone())
                    } else {
                        None
                    }
                })
                .or_else(|| self.thumbs.get(&poster));
            #[cfg(feature = "capture-qa")]
            if row == 0 {
                let refined = exact
                    .as_ref()
                    .and_then(|frame| self.thumbs.get(&frame.inspector()))
                    .is_some();
                if let Some(qa) = &mut self.hover_qa {
                    qa.observe(picture, scrub, image.as_ref(), refined);
                }
            }
            if let Some(image) = image {
                paint_image(ui, picture, &image);
                if scrub.is_some() {
                    self.gallery_still = Some((path, image));
                }
            }
            if let Some(bucket) = scrub {
                let y = picture.bottom() - 1.0;
                let x = egui::lerp(
                    picture.x_range(),
                    (f32::from(bucket) + 0.5) / f32::from(FRAME_COUNT),
                );
                ui.painter().line_segment(
                    [pos2(picture.left(), y), pos2(x, y)],
                    Stroke::new(2.0_f32, self.palette.accent),
                );
            }
            self.thumbs.request(poster, Priority::Gallery);
        } else {
            ui.painter().text(
                picture.center(),
                egui::Align2::CENTER_CENTER,
                "Audio",
                egui::FontId::proportional(15.0),
                self.palette.muted,
            );
        }
        let text = Rect::from_min_max(
            pos2(rect.left() + 6.0, picture.bottom() + 4.0),
            rect.max - vec2(6.0, 3.0),
        );
        let painter = ui.painter().with_clip_rect(text);
        let galley = painter.layout(
            name.clone(),
            egui::TextStyle::Body.resolve(ui.style()),
            self.palette.text,
            text.width(),
        );
        painter.galley(text.min, galley, self.palette.text);
        response.widget_info(|| {
            egui::WidgetInfo::selected(egui::WidgetType::SelectableLabel, true, selected, &name)
        });
        let response = if scrub_bucket.is_none() {
            response.on_hover_text(tooltip)
        } else {
            response
        };
        self.file_response(ui, response, row);
    }

    fn thumbnail_age(&mut self, frame: &Frame) -> Duration {
        if self
            .recent_scrub
            .as_ref()
            .is_none_or(|(previous, _)| previous != frame)
        {
            self.recent_scrub = Some((frame.clone(), Instant::now()));
        }
        self.recent_scrub.as_ref().unwrap().1.elapsed()
    }

    fn scrub_image(&mut self, frame: &Frame, ctx: &Context) -> Option<egui::TextureHandle> {
        let age = self.thumbnail_age(frame);
        let detail = frame.inspector();
        let exact = self.thumbs.get(&detail).or_else(|| self.thumbs.get(frame));
        let quick = frame.keyframe();
        if exact.is_none() {
            self.thumbs.request(quick.clone(), Priority::Hover);
        }
        if age >= THUMBNAIL_SETTLE {
            if self.thumbs.failed(&detail) {
                self.thumbs.request(frame.clone(), Priority::Preview);
            } else {
                self.thumbs.request(detail, Priority::Preview);
            }
        } else {
            ctx.request_repaint_after(THUMBNAIL_SETTLE - age);
        }
        exact.or_else(|| self.thumbs.get(&quick))
    }

    fn inspector(&mut self, ui: &mut Ui) {
        let available = ui.available_height();
        let target = if self.preview_height <= 0.0 {
            available * 0.52
        } else {
            self.preview_height
        };
        let preview_height = target.clamp(153.0, (available - 154.0).max(153.0));
        ui.allocate_ui_with_layout(
            vec2(ui.available_width(), preview_height),
            egui::Layout::top_down(egui::Align::Min),
            |ui| {
                egui::Frame::new()
                    .fill(self.palette.panel)
                    .inner_margin(10)
                    .show(ui, |ui| self.preview(ui, preview_height - 20.0));
            },
        );
        let (_, divider) = ui.allocate_exact_size(vec2(ui.available_width(), 4.0), Sense::drag());
        if divider.hovered() {
            ui.ctx().set_cursor_icon(egui::CursorIcon::ResizeVertical);
        }
        if divider.dragged() {
            self.preview_height = preview_height + ui.input(|input| input.pointer.delta().y);
        }
        egui::Frame::new()
            .fill(self.palette.panel)
            .inner_margin(10)
            .show(ui, |ui| self.queue_ui(ui));
    }

    fn preview(&mut self, ui: &mut Ui, height: f32) {
        let target = self
            .hover
            .or_else(|| self.primary().map(|row| (row, POSTER)));
        let target = target.and_then(|(row, bucket)| {
            let media = self.file(row)?;
            Some((
                media.path(),
                media.name(),
                media.video,
                Frame::new(media, bucket, false),
                Frame::new(media, bucket, true),
                Frame::new(media, POSTER, false),
            ))
        });
        let title = target
            .as_ref()
            .map_or("Preview", |(_, name, _, _, _, _)| name);
        ui.add(egui::Label::new(RichText::new(title).strong()).truncate())
            .on_hover_text(title);
        let (rect, _) = ui.allocate_exact_size(
            vec2(ui.available_width(), (height - 87.0).max(56.0)),
            Sense::hover(),
        );
        self.inline_rect = Some(rect);
        ui.painter().rect_filled(rect, 4.0, self.palette.background);
        if self.inline.is_none() {
            let mut placeholder = "Select a file to preview";
            if let Some((path, _, video, key, sharp, poster)) = target {
                if video {
                    if self.hover.is_none() {
                        self.thumbs.request(key.clone(), Priority::Preview);
                        let age = self.thumbnail_age(&key);
                        if age >= THUMBNAIL_SETTLE {
                            self.thumbs.request(sharp.clone(), Priority::Preview);
                        } else {
                            ui.ctx().request_repaint_after(THUMBNAIL_SETTLE - age);
                        }
                    }
                    let quick = key.keyframe();
                    let image = self
                        .thumbs
                        .get(&sharp)
                        .or_else(|| self.thumbs.get(&key))
                        .or_else(|| self.thumbs.get(&quick))
                        .or_else(|| {
                            self.shown
                                .as_ref()
                                .filter(|(shown, _)| *shown == path)
                                .map(|(_, image)| image.clone())
                        })
                        .or_else(|| self.thumbs.get(&poster));
                    if let Some(image) = image {
                        paint_image(ui, rect, &image);
                        self.shown = Some((path, image));
                        placeholder = "";
                    } else {
                        self.shown = None;
                        placeholder = if self.thumbs.failed(&key) {
                            "Thumbnail unavailable"
                        } else {
                            "Preparing thumbnail…"
                        };
                    }
                } else {
                    self.shown = None;
                    placeholder = "Audio file";
                }
            } else {
                self.shown = None;
            }
            if !placeholder.is_empty() {
                ui.painter().text(
                    rect.center(),
                    egui::Align2::CENTER_CENTER,
                    placeholder,
                    egui::FontId::proportional(14.0),
                    self.palette.muted,
                );
            }
        }
        ui.horizontal(|ui| {
            let action = if self.inline.is_some() {
                "Stop preview"
            } else {
                "Play preview"
            };
            if self.palette.button(
                ui,
                action,
                self.primary().is_some() || self.inline.is_some(),
                false,
            ) {
                self.toggle_inline();
            }
            if ui.checkbox(&mut self.muted, "Mute preview").changed() && self.inline.is_some() {
                self.stop_inline();
                self.toggle_inline();
            }
        });
        if self.inline.is_some() {
            ui.colored_label(
                self.palette.muted,
                if self.muted {
                    "Previewing in browser · muted"
                } else {
                    "Previewing in browser"
                },
            );
        } else if self.settings.view == 0 && !self.visible.is_empty() {
            ui.colored_label(self.palette.muted, "Move across a thumbnail to scrub");
        } else {
            ui.add_space(18.0);
        }
    }

    fn queue_ui(&mut self, ui: &mut Ui) {
        ui.label(RichText::new("Playback queue").strong());
        let height = (ui.available_height() - 39.0).max(50.0);
        let mut play_from = None;
        if self.queue.is_empty() {
            let size = vec2(ui.available_width(), height);
            ui.allocate_ui_with_layout(size, egui::Layout::top_down(egui::Align::Min), |ui| {
                ui.set_min_size(size);
                ui.add_space(5.0);
                ui.colored_label(
                    self.palette.muted,
                    "Select files, then choose Add to queue.",
                );
            });
        } else {
            egui::ScrollArea::vertical()
                .id_salt("Playback queue")
                .max_height(height)
                .auto_shrink(false)
                .show_rows(ui, 24.0, self.queue.len(), |ui, rows| {
                    for row in rows {
                        let path = &self.queue[row];
                        let response = ui
                            .add_sized(
                                [ui.available_width(), 24.0],
                                egui::Button::selectable(self.queue_item == Some(row), name(path)),
                            )
                            .on_hover_text(path.to_string_lossy());
                        if response.clicked() {
                            self.queue_item = Some(row);
                            self.library_focus = false;
                        }
                        if response.double_clicked() {
                            play_from = Some(row);
                        }
                    }
                });
        }
        if let Some(row) = play_from {
            self.open_files(self.queue[row..].to_vec(), true);
        }
        ui.horizontal_wrapped(|ui| {
            if self
                .palette
                .button(ui, "Play queue", !self.queue.is_empty(), true)
            {
                self.open_files(self.queue.clone(), true);
            }
            if let Some(row) = self.queue_item {
                if self.palette.button(ui, "Remove", true, false) {
                    self.queue.remove(row);
                    self.queue_item = self.queue.len().checked_sub(1).map(|last| row.min(last));
                } else if self.palette.button(ui, "Up", row > 0, false) {
                    self.queue.swap(row, row - 1);
                    self.queue_item = Some(row - 1);
                } else if self
                    .palette
                    .button(ui, "Down", row + 1 < self.queue.len(), false)
                {
                    self.queue.swap(row, row + 1);
                    self.queue_item = Some(row + 1);
                }
            } else {
                for label in ["Remove", "Up", "Down"] {
                    self.palette.button(ui, label, false, false);
                }
            }
        });
    }
}

impl eframe::App for Browser {
    fn raw_input_hook(&mut self, ctx: &Context, input: &mut egui::RawInput) {
        if self.library_has_focus(ctx) {
            // The file library owns arrow navigation. Leave arrows in the input
            // stream for the toolbar and other controls when they have focus.
            input.events.retain(|event| {
                let egui::Event::Key {
                    key,
                    pressed: true,
                    modifiers,
                    ..
                } = event
                else {
                    return true;
                };
                let next = match key {
                    Key::ArrowDown | Key::ArrowRight => true,
                    Key::ArrowUp | Key::ArrowLeft => false,
                    _ => return true,
                };
                self.arrow_navigation = Some((next, *modifiers));
                false
            });
        }
        #[cfg(feature = "capture-qa")]
        if let Some(qa) = &self.hover_qa {
            qa.move_pointer(input);
        }
    }

    fn update(&mut self, ctx: &Context, frame: &mut eframe::Frame) {
        let hwnd = platform::hwnd(frame);
        self.theme_watch.refresh(ctx, hwnd, &mut self.palette);
        if self.surface.is_null() && !hwnd.is_null() {
            platform::caption(hwnd, self.palette.background, self.palette.text);
            self.surface = platform::preview_surface(hwnd);
        }
        self.poll(ctx);
        self.keys(ctx, hwnd);
        egui::TopBottomPanel::top("Media browser toolbar")
            .frame(
                egui::Frame::new()
                    .inner_margin(egui::Margin::symmetric(18, 12))
                    .fill(self.palette.background),
            )
            .show(ctx, |ui| self.toolbar(ui, hwnd));
        egui::TopBottomPanel::bottom("Folder status")
            .frame(
                egui::Frame::new()
                    .inner_margin(egui::Margin::symmetric(18, 9))
                    .fill(self.palette.background),
            )
            .show(ctx, |ui| {
                if self.status.is_empty() {
                    ui.add_space(18.0);
                    return;
                }
                let status = ui.colored_label(self.palette.muted, &self.status);
                ctx.accesskit_node_builder(status.id, |node| {
                    node.set_live(egui::accesskit::Live::Polite);
                });
            });
        let inspector_max = (ctx.screen_rect().width() - 560.0).clamp(340.0, 600.0);
        let mut inspector = egui::SidePanel::right("Preview and queue")
            .default_width(390.0)
            .width_range(340.0..=inspector_max)
            .frame(
                egui::Frame::new()
                    .inner_margin(egui::Margin::symmetric(8, 0))
                    .fill(self.palette.background),
            )
            .show(ctx, |ui| {
                let rect = ui.available_rect_before_wrap();
                ui.allocate_space(rect.size());
                ui.new_child(egui::UiBuilder::new().max_rect(rect))
            })
            .inner;
        egui::CentralPanel::default()
            .frame(
                egui::Frame::new()
                    .inner_margin(egui::Margin::symmetric(8, 0))
                    .fill(self.palette.background),
            )
            .show(ctx, |ui| self.library(ui, hwnd));
        self.inspector(&mut inspector);
        self.thumbs.dispatch(ctx);
        if let Some(rect) = self.inline_rect {
            let scale = ctx.pixels_per_point();
            let geometry = (rect, scale.to_bits(), self.inline.is_some());
            if self.inline_geometry != Some(geometry) && !self.surface.is_null() {
                self.inline_geometry = Some(geometry);
                platform::move_surface(self.surface, rect, scale, self.inline.is_some());
            }
        }
        #[cfg(feature = "capture-qa")]
        {
            if let Some(qa) = &self.hover_qa {
                qa.finish(ctx);
            }
            capture_frame(ctx);
        }
    }
}

#[cfg(feature = "capture-qa")]
struct HoverQa {
    output: PathBuf,
    rect: Rect,
    start: Option<Instant>,
    buckets: HashSet<u8>,
    textures: HashSet<egui::TextureId>,
    blank_frames: u32,
    refined_after_dwell: bool,
}

#[cfg(feature = "capture-qa")]
impl HoverQa {
    fn new(output: PathBuf) -> Self {
        Self {
            output,
            rect: Rect::NOTHING,
            start: None,
            buckets: HashSet::new(),
            textures: HashSet::new(),
            blank_frames: 0,
            refined_after_dwell: false,
        }
    }

    fn move_pointer(&self, input: &mut egui::RawInput) {
        if let Some(start) = self.start {
            let elapsed = start.elapsed().as_millis();
            let fraction = match elapsed {
                0..=649 => 0.12,
                650..=2649 => 0.08 + ((elapsed / 35) % 14) as f32 * 0.063,
                _ => 0.92,
            };
            input.events.push(egui::Event::PointerMoved(pos2(
                egui::lerp(self.rect.x_range(), fraction),
                self.rect.center().y,
            )));
        }
    }

    fn observe(
        &mut self,
        rect: Rect,
        scrub: Option<u8>,
        image: Option<&egui::TextureHandle>,
        refined: bool,
    ) {
        self.rect = rect;
        if image.is_some() && self.start.is_none() {
            self.start = Some(Instant::now());
        }
        if let Some(bucket) = scrub {
            self.buckets.insert(bucket);
            self.refined_after_dwell |= refined
                && self
                    .start
                    .is_some_and(|start| start.elapsed() >= Duration::from_millis(2650));
            if let Some(texture) = image {
                self.textures.insert(texture.id());
            } else {
                self.blank_frames += 1;
            }
        }
    }

    fn finish(&self, ctx: &Context) {
        if self
            .start
            .is_some_and(|start| start.elapsed() > Duration::from_secs(4))
        {
            std::fs::write(
                &self.output,
                format!(
                    "Buckets visited: {}\nDistinct textures presented: {}\nBlank frames: {}\nExact detail after settling: {}\n",
                    self.buckets.len(),
                    self.textures.len(),
                    self.blank_frames,
                    self.refined_after_dwell
                ),
            )
            .expect("write hover QA report");
            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
        } else {
            ctx.request_repaint_after(Duration::from_millis(16));
        }
    }
}

impl Drop for Browser {
    fn drop(&mut self) {
        if let Some(scan) = self.scan.take() {
            scan.cancel.store(true, Ordering::Relaxed);
        }
        self.stop_inline();
        self.dismiss_quick();
    }
}

fn name(path: &Path) -> String {
    path.file_name()
        .unwrap_or(path.as_os_str())
        .to_string_lossy()
        .into()
}

fn file_size(size: u64) -> String {
    let mut value = size as f64;
    for unit in ["B", "KB", "MB", "GB"] {
        if value < 1024.0 || unit == "GB" {
            return format!("{value:.1} {unit}");
        }
        value /= 1024.0;
    }
    String::new()
}

fn choice(ui: &mut Ui, label: &str, current: &mut usize, values: &[&str]) -> bool {
    let previous = *current;
    let response = egui::ComboBox::from_id_salt(label)
        .width(98.0)
        .selected_text(values[*current])
        .show_ui(ui, |ui| {
            for (i, value) in values.iter().enumerate() {
                ui.selectable_value(current, i, *value);
            }
        })
        .response;
    ui.ctx().accesskit_node_builder(response.id, |node| {
        node.set_label(label);
    });
    *current != previous
}

fn paint_image(ui: &Ui, bounds: Rect, image: &egui::TextureHandle) {
    let size = image.size_vec2();
    let ratio = (bounds.width() / size.x).min(bounds.height() / size.y);
    let centered = Rect::from_center_size(bounds.center(), size * ratio);
    ui.painter().image(
        image.id(),
        centered,
        Rect::from_min_max(pos2(0.0, 0.0), pos2(1.0, 1.0)),
        Color32::WHITE,
    );
}

fn detail_row(ui: &mut Ui, content: [&str; 4], fill: Color32, text: Color32) -> egui::Response {
    let (rect, response) = ui.allocate_exact_size(vec2(ui.available_width(), 24.0), Sense::click());
    ui.painter().rect_filled(rect, 0.0, fill);
    let widths = [(rect.width() - 240.0).max(40.0), 48.0, 76.0, 116.0];
    let mut x = rect.left() + 5.0;
    for (value, width) in content.into_iter().zip(widths) {
        let cell = Rect::from_min_size(pos2(x, rect.top()), vec2(width - 5.0, rect.height()));
        let mut column = ui.new_child(
            egui::UiBuilder::new()
                .max_rect(cell)
                .layout(egui::Layout::top_down(egui::Align::Min)),
        );
        column.set_clip_rect(ui.clip_rect().intersect(cell));
        column.add(egui::Label::new(RichText::new(value).color(text)).truncate());
        x += width;
    }
    response.widget_info(|| {
        egui::WidgetInfo::labeled(egui::WidgetType::SelectableLabel, true, content[0])
    });
    response
}

fn icon(root: &Path) -> egui::IconData {
    image::open(root.join("QuickMPV.ico"))
        .map(|image| {
            let image = image.into_rgba8();
            egui::IconData {
                width: image.width(),
                height: image.height(),
                rgba: image.into_raw(),
            }
        })
        .unwrap_or_default()
}

#[cfg(feature = "capture-qa")]
fn capture_frame(ctx: &Context) {
    let Some(path) = std::env::var_os("QUICKMPV_BROWSER_QA_IMAGE") else {
        return;
    };
    let captured = ctx.input(|input| {
        input.events.iter().find_map(|event| match event {
            egui::Event::Screenshot { image, .. } => Some(image.clone()),
            _ => None,
        })
    });
    if let Some(image) = captured {
        let rgba: Vec<u8> = image
            .pixels
            .iter()
            .flat_map(|pixel| pixel.to_array())
            .collect();
        image::save_buffer(
            path,
            &rgba,
            image.size[0] as u32,
            image.size[1] as u32,
            image::ColorType::Rgba8,
        )
        .expect("save browser QA image");
        ctx.send_viewport_cmd(egui::ViewportCommand::Close);
        return;
    }
    let (start, sent) = ctx.data_mut(|data| {
        *data.get_temp_mut_or_insert_with(egui::Id::new("QA render"), || (Instant::now(), false))
    });
    if !sent && start.elapsed() >= Duration::from_millis(1100) {
        ctx.data_mut(|data| data.insert_temp(egui::Id::new("QA render"), (start, true)));
        ctx.send_viewport_cmd(egui::ViewportCommand::Screenshot(egui::UserData::default()));
    } else {
        ctx.request_repaint_after(Duration::from_millis(80));
    }
}

fn main() -> eframe::Result {
    platform::apply_identity();
    let root = std::env::current_exe()
        .map_err(|error| eframe::Error::AppCreation(Box::new(error)))?
        .parent()
        .unwrap_or_else(|| Path::new("."))
        .to_path_buf();
    let mut args = std::env::args_os().skip(1);
    let first = args.next();
    if first.as_deref() == Some(std::ffi::OsStr::new("--themes")) {
        let current = args.next().and_then(|arg| arg.into_string().ok());
        let previous = args.next().and_then(|arg| arg.into_string().ok());
        return theme_picker::run(root, current.as_deref(), previous.as_deref());
    }
    if matches!(
        first.as_deref().and_then(|arg| arg.to_str()),
        Some("--cache" | "--preview")
    ) {
        let owner = args
            .next()
            .and_then(|arg| arg.to_str().and_then(|value| value.parse::<usize>().ok()))
            .unwrap_or(0);
        if first.as_deref() == Some(std::ffi::OsStr::new("--cache")) {
            let theme = args.next();
            return cache_settings::run(root, owner, theme.as_deref().and_then(|arg| arg.to_str()));
        }
        let path = args
            .next()
            .map(PathBuf::from)
            .ok_or_else(|| eframe::Error::AppCreation("No preview file was supplied.".into()))?;
        let muted = args.next().is_some_and(|arg| arg == "mute");
        let theme = args.next();
        return quick_preview::run(
            root,
            owner,
            path,
            muted,
            theme.as_deref().and_then(|arg| arg.to_str()),
        );
    }
    let initial = first.filter(|arg| !arg.is_empty()).map(PathBuf::from);
    let theme: Option<OsString> = args.next();
    let initial_size =
        if cfg!(feature = "capture-qa") && std::env::var_os("QUICKMPV_COMPACT_QA").is_some() {
            [980.0, 610.0]
        } else {
            [1260.0, 770.0]
        };
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size(initial_size)
            .with_min_inner_size([980.0, 610.0])
            .with_icon(icon(&root)),
        ..Default::default()
    };
    eframe::run_native(
        "QuickMPV Media Browser",
        options,
        Box::new(move |creation| {
            #[cfg(feature = "capture-qa")]
            if let Some(zoom) = std::env::var("QUICKMPV_QA_ZOOM")
                .ok()
                .and_then(|value| value.parse::<f32>().ok())
            {
                creation.egui_ctx.set_zoom_factor(zoom);
            }
            Ok(Box::new(Browser::new(
                root,
                initial,
                theme.as_ref().and_then(|arg| arg.to_str()),
                &creation.egui_ctx,
            )))
        }),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn library_shortcuts_and_queue_keep_file_order() {
        let root = platform::scratch().unwrap();
        let alpha = root.join("Alpha.mp4");
        let zebra = root.join("Zebra.mp4");
        fs::write(&zebra, []).unwrap();
        fs::write(&alpha, []).unwrap();
        let ctx = Context::default();
        let mut browser = Browser::new(root.clone(), None, None, &ctx);
        browser.index = Some(scan(&root, false, || false).unwrap());
        browser.refresh();
        browser.library_focus = true;
        let mut shortcut = |key, modifiers| {
            let input = egui::RawInput {
                modifiers,
                events: vec![
                    egui::Event::Key {
                        key,
                        physical_key: None,
                        pressed: true,
                        repeat: false,
                        modifiers,
                    },
                    egui::Event::Key {
                        key,
                        physical_key: None,
                        pressed: false,
                        repeat: false,
                        modifiers,
                    },
                ],
                ..Default::default()
            };
            let _ = ctx.run(input, |ctx| browser.keys(ctx, null_mut()));
            browser.selected.clone()
        };
        assert_eq!(shortcut(Key::A, Modifiers::CTRL).len(), 2);
        assert!(shortcut(Key::A, Modifiers::CTRL | Modifiers::SHIFT).is_empty());
        shortcut(Key::A, Modifiers::CTRL);
        shortcut(Key::Space, Modifiers::NONE);
        assert_eq!(
            browser.status,
            "Open a file once to install the mpv engine."
        );
        browser.select_all();
        browser.add_queue();
        browser.add_queue();
        assert_eq!(browser.queue, [alpha.clone(), zebra.clone()]);
        fs::remove_file(alpha).unwrap();
        fs::remove_file(zebra).unwrap();
        fs::remove_dir(root).unwrap();
    }
}
