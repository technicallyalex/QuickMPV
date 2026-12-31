use crate::{icon, platform, Palette};
use eframe::egui::{
    self, pos2, vec2, Align, Color32, Context, Key, Rect, Sense, Shape, Stroke, Ui, ViewportCommand,
};
use serde_json::Value;
use std::fs;
use std::io::{self, Read};
use std::path::PathBuf;
use std::process::Child;
use std::ptr::null_mut;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant};
use windows_sys::Win32::Foundation::HWND;

#[derive(Default)]
struct Playback {
    paused: bool,
    muted: bool,
    seekable: bool,
    seeking: bool,
    duration: f64,
    position: f64,
    aspect: f64,
    ack: u64,
}

#[derive(Default)]
struct Command {
    toggle: bool,
    mute: Option<bool>,
    seek: Option<f64>,
}

struct Preview {
    palette: Palette,
    theme_watch: crate::theme_picker::ThemeWatch,
    root: PathBuf,
    path: PathBuf,
    title: String,
    owner: usize,
    released: Arc<AtomicBool>,
    high_contrast: bool,
    initialized: bool,
    shown: bool,
    cloaked: bool,
    reveal_at: Option<Instant>,
    opening: Instant,
    surface: HWND,
    renderer: Option<Child>,
    session: Option<PathBuf>,
    ready: bool,
    fitted: bool,
    stopped: bool,
    last_pointer: Option<(i32, i32)>,
    keyboard: bool,
    sliding: bool,
    geometry: Option<(Rect, u32, bool, bool, bool)>,
    state: Playback,
    command: Command,
    sequence: u64,
    sent_seek: u64,
    sent_mute: u64,
    position: f64,
}

impl Preview {
    fn start(&mut self) -> io::Result<()> {
        let session = platform::scratch()?;
        self.session = Some(session.clone());
        let script = self.root.join("portable_config").join("quick-preview.lua");
        let mut script_arg = std::ffi::OsString::from("--script=");
        script_arg.push(script);
        let mut process = platform::command(&self.root.join("mpv.exe"));
        process
            .args([
                "--no-config",
                "--no-terminal",
                "--idle=no",
                "--keep-open=yes",
                "--no-input-vo-keyboard",
                "--input-cursor=no",
                "--osc=no",
                "--no-media-controls",
                "--keepaspect=yes",
                "--vo=gpu",
                "--gpu-context=win",
                "--hwdec=auto-safe",
            ])
            .args(platform::preview_caches())
            .arg(format!("--wid={}", self.surface as u32))
            .arg(script_arg)
            .env("QUICKMPV_PREVIEW_SESSION", &session);
        if self.state.muted {
            process.arg("--mute=yes");
        }
        self.renderer = Some(process.arg("--").arg(&self.path).spawn()?);
        Ok(())
    }

    fn exchange(&mut self, window: HWND, maximized: bool) {
        let Some(renderer) = self.renderer.as_mut() else {
            return;
        };
        if renderer.try_wait().ok().flatten().is_some() {
            self.renderer = None;
            self.ready = false;
            self.stopped = true;
            return;
        }
        let Some(session) = &self.session else {
            return;
        };
        let response = session.join("state.json");
        if let Ok(bytes) = fs::read(&response) {
            let _ = fs::remove_file(&response);
            if let Ok(value) = serde_json::from_slice::<Value>(&bytes) {
                if value["ready"].as_bool() == Some(true) {
                    self.ready = true;
                    let state = Playback {
                        paused: value["paused"].as_bool().unwrap_or(false),
                        muted: value["muted"].as_bool().unwrap_or(false),
                        seeking: value["seeking"].as_bool().unwrap_or(false),
                        seekable: value["seekable"].as_bool().unwrap_or(false),
                        duration: value["duration"].as_f64().unwrap_or(0.0).max(0.0),
                        position: value["position"].as_f64().unwrap_or(0.0).max(0.0),
                        aspect: value["aspect"].as_f64().unwrap_or(0.0),
                        ack: value["ack"].as_u64().unwrap_or(0),
                    };
                    if !self.fitted && !maximized && state.aspect.is_finite() && state.aspect > 0.0
                    {
                        platform::place_window(window, self.owner, Some(state.aspect), !self.shown);
                        self.fitted = true;
                    }
                    if !self.sliding
                        && self.command.seek.is_none()
                        && state.ack >= self.sent_seek
                        && !state.seeking
                    {
                        self.position = state.position;
                    }
                    let muted = if self.command.mute.is_some() || state.ack < self.sent_mute {
                        self.state.muted
                    } else {
                        state.muted
                    };
                    self.state = state;
                    self.state.muted = muted;
                }
            }
        }
        let request = session.join("command.json");
        if self.ready
            && !request.exists()
            && (self.command.toggle || self.command.mute.is_some() || self.command.seek.is_some())
        {
            let id = self.sequence + 1;
            let value = serde_json::json!({ "id":id, "toggle":self.command.toggle, "mute":self.command.mute, "seek":self.command.seek });
            if let Ok(bytes) = serde_json::to_vec(&value) {
                if platform::write_atomic(&request, &bytes).is_ok() {
                    self.sequence = id;
                    if self.command.seek.is_some() {
                        self.sent_seek = id;
                    }
                    if self.command.mute.is_some() {
                        self.sent_mute = id;
                    }
                    self.command = Command::default();
                }
            }
        }
    }

    fn mute(&mut self) {
        self.state.muted = !self.state.muted;
        self.command.mute = Some(self.state.muted);
    }

    fn header(&self, ui: &mut Ui, rect: Rect, close: Rect, maximized: bool) {
        rounded(ui, rect, &self.palette);
        rounded(ui, close, &self.palette);
        let width = 33.0;
        let minimize = Rect::from_min_size(
            pos2(rect.right() - 2.0 * width - 3.0, rect.top()),
            vec2(width, rect.height()),
        );
        let maximize = minimize.translate(vec2(width, 0.0));
        let label = Rect::from_min_max(
            rect.min + vec2(12.0, 1.0),
            pos2(minimize.left() - 7.0, rect.bottom()),
        );
        let mut text = ui.new_child(
            egui::UiBuilder::new()
                .max_rect(label)
                .layout(egui::Layout::left_to_right(Align::Center)),
        );
        text.add(egui::Label::new(&self.title).truncate());
        let drag = ui.interact(label, ui.id().with("drag caption"), Sense::click_and_drag());
        if drag.double_clicked() {
            ui.ctx()
                .send_viewport_cmd(ViewportCommand::Maximized(!maximized));
        } else if drag.drag_started() {
            ui.ctx().send_viewport_cmd(ViewportCommand::StartDrag);
        }
        if symbol(
            ui,
            minimize,
            "Minimize",
            Glyph::Minimize,
            &self.palette,
            true,
        ) {
            ui.ctx().send_viewport_cmd(ViewportCommand::Minimized(true));
        }
        if symbol(
            ui,
            maximize,
            if maximized { "Restore" } else { "Maximize" },
            Glyph::Maximize,
            &self.palette,
            true,
        ) {
            ui.ctx()
                .send_viewport_cmd(ViewportCommand::Maximized(!maximized));
        }
        if symbol(
            ui,
            close,
            "Close preview",
            Glyph::Close,
            &self.palette,
            true,
        ) {
            ui.ctx().send_viewport_cmd(ViewportCommand::Close);
        }
    }

    fn controls(&mut self, ui: &mut Ui, rect: Rect) {
        rounded(ui, rect, &self.palette);
        let controls_y = rect.top() + 2.0;
        let play =
            Rect::from_center_size(pos2(rect.center().x, controls_y + 16.0), vec2(42.0, 32.0));
        let mute = Rect::from_min_size(pos2(rect.left() + 9.0, controls_y), vec2(39.0, 32.0));
        let (label, glyph) = if self.state.paused {
            ("Play", Glyph::Play)
        } else {
            ("Pause", Glyph::Pause)
        };
        if symbol(ui, play, label, glyph, &self.palette, self.ready) {
            self.command.toggle = !self.command.toggle;
        }
        let (label, glyph) = if self.state.muted {
            ("Unmute", Glyph::Muted)
        } else {
            ("Mute", Glyph::Volume)
        };
        if symbol(ui, mute, label, glyph, &self.palette, self.ready) {
            self.mute();
        }

        let compact = rect.width() < 290.0;
        let clock = format!(
            "{} / {}",
            clock(self.position),
            if self.state.duration > 0.0 {
                clock(self.state.duration)
            } else {
                "—".into()
            }
        );
        let clock_width = ui
            .painter()
            .layout_no_wrap(
                clock.clone(),
                egui::FontId::proportional(13.0),
                self.palette.muted,
            )
            .size()
            .x
            .max(if self.state.duration >= 3600.0 {
                114.0
            } else {
                84.0
            });
        let track = Rect::from_min_size(
            pos2(rect.left() + 14.0, rect.top() + 34.0),
            vec2(
                (rect.width() - 28.0 - if compact { 0.0 } else { clock_width + 7.0 }).max(25.0),
                22.0,
            ),
        );
        let mut slider = ui.new_child(
            egui::UiBuilder::new()
                .max_rect(track)
                .layout(egui::Layout::left_to_right(Align::Center)),
        );
        slider.spacing_mut().slider_width = track.width();
        slider.visuals_mut().widgets.inactive.bg_fill = self.palette.line;
        let response = slider.add_enabled(
            self.ready && self.state.seekable && self.state.duration > 0.0,
            egui::Slider::new(&mut self.position, 0.0..=self.state.duration.max(1.0))
                .show_value(false),
        );
        response.widget_info(|| {
            egui::WidgetInfo::slider(self.ready, self.position, "Preview position")
        });
        self.sliding = response.dragged();
        if response.changed() {
            self.command.seek = Some(self.position / self.state.duration.max(f64::EPSILON) * 100.0);
        }
        if response.drag_stopped() {
            self.command.seek = Some(self.position / self.state.duration.max(f64::EPSILON) * 100.0);
        }
        let clock_center = if compact {
            rect.top() + 62.0
        } else {
            track.center().y
        };
        let clock_rect = Rect::from_min_size(
            pos2(rect.right() - 14.0 - clock_width, clock_center - 11.0),
            vec2(clock_width, 22.0),
        );
        ui.new_child(
            egui::UiBuilder::new()
                .max_rect(clock_rect)
                .layout(egui::Layout::right_to_left(Align::Center)),
        )
        .label(
            egui::RichText::new(clock)
                .size(13.0)
                .color(self.palette.muted),
        );
    }
}

impl eframe::App for Preview {
    fn update(&mut self, ctx: &Context, frame: &mut eframe::Frame) {
        let window = platform::hwnd(frame);
        self.theme_watch.refresh(ctx, window, &mut self.palette);
        if self.released.load(Ordering::Relaxed)
            || ctx.input(|input| input.key_pressed(Key::Escape))
        {
            ctx.send_viewport_cmd(ViewportCommand::Close);
            return;
        }
        if !self.initialized && !window.is_null() {
            self.initialized = true;
            self.cloaked = platform::cloak(window, true);
            if !self.cloaked {
                ctx.send_viewport_cmd(ViewportCommand::Visible(false));
            }
            platform::own_window(window, self.owner);
            platform::caption(window, self.palette.background, self.palette.text);
            platform::place_window(window, self.owner, None, true);
            self.surface = platform::preview_surface(window);
            if self.surface.is_null() || self.start().is_err() {
                self.stopped = true;
            }
        }
        let maximized = ctx.input(|input| input.viewport().maximized.unwrap_or(false));
        self.exchange(window, maximized);
        if self.ready && self.reveal_at.is_none() {
            // Let the child surface settle at the fitted size before revealing the first frame.
            self.reveal_at = Some(Instant::now() + Duration::from_millis(80));
        }
        let reveal = self.initialized
            && !self.shown
            && (self.stopped
                || self.reveal_at.is_some_and(|at| Instant::now() >= at)
                || self.opening.elapsed() >= Duration::from_millis(2500));
        let pointer = platform::cursor_over(window);
        if pointer.is_some() && pointer != self.last_pointer {
            self.keyboard = false;
        }
        self.last_pointer = pointer;
        let focus_transport = self.ready
            && !self.keyboard
            && pointer.is_none()
            && ctx.input(|input| input.key_pressed(Key::Tab));
        ctx.input_mut(|input| {
            if input.key_pressed(Key::Tab) {
                self.keyboard = true;
            }
            if self.ready && input.consume_key(egui::Modifiers::NONE, Key::Space) {
                self.command.toggle = !self.command.toggle;
            }
            if self.ready && input.consume_key(egui::Modifiers::NONE, Key::M) {
                self.mute();
            }
        });
        #[cfg(feature = "capture-qa")]
        if std::env::var_os("QUICKMPV_BROWSER_QA_IMAGE").is_some() {
            self.keyboard = true;
        }
        let chrome = self.high_contrast || pointer.is_some() || self.keyboard || self.sliding;
        let mut overlays = Vec::new();
        let panel = egui::Frame::new().fill(Color32::BLACK);
        let bounds = egui::CentralPanel::default()
            .frame(panel)
            .show(ctx, |ui| {
                let area = ui.max_rect();
                if !self.high_contrast && !maximized {
                    resize_edges(ui, area);
                }
                if chrome {
                    if !self.high_contrast {
                        let close = Rect::from_min_size(
                            pos2(area.right() - 48.0, area.top() + 13.0),
                            vec2(35.0, 30.0),
                        );
                        let header = Rect::from_min_max(
                            area.min + vec2(13.0, 13.0),
                            pos2(close.left() - 10.0, close.bottom()),
                        );
                        self.header(ui, header, close, maximized);
                        overlays.extend([header, close]);
                    }
                    let width = 500.0_f32.min(area.width() - 26.0);
                    let height = if width < 290.0 { 74.0 } else { 62.0 };
                    let controls = Rect::from_center_size(
                        pos2(area.center().x, area.bottom() - 13.0 - height / 2.0),
                        vec2(width, height),
                    );
                    self.controls(ui, controls);
                    if focus_transport {
                        let id = ui.id().with("preview transport");
                        ui.memory_mut(|memory| memory.request_focus(id));
                    }
                    overlays.push(controls);
                }
                if !self.ready {
                    ui.painter().text(
                        area.center(),
                        egui::Align2::CENTER_CENTER,
                        if self.stopped {
                            "Preview stopped"
                        } else {
                            "Opening preview…"
                        },
                        egui::FontId::proportional(15.0),
                        self.palette.text,
                    );
                }
                area
            })
            .inner;
        let scale = ctx.pixels_per_point();
        let geometry = (bounds, scale.to_bits(), chrome, maximized, !self.stopped);
        if self.geometry != Some(geometry) && !self.surface.is_null() {
            self.geometry = Some(geometry);
            let border = if self.high_contrast || maximized {
                0.0
            } else {
                5.0
            };
            if !platform::clip_video(self.surface, bounds, scale, border, &overlays) {
                self.stopped = true;
            }
            platform::move_surface(self.surface, bounds, scale, !self.stopped);
        }
        if reveal {
            self.shown = true;
            if self.cloaked {
                platform::cloak(window, false);
            } else {
                ctx.send_viewport_cmd(ViewportCommand::Visible(true));
            }
        }
        #[cfg(feature = "capture-qa")]
        if self.shown {
            crate::capture_frame(ctx);
        }
        ctx.request_repaint_after(Duration::from_millis(if self.shown { 55 } else { 30 }));
    }
}

impl Drop for Preview {
    fn drop(&mut self) {
        if let Some(mut process) = self.renderer.take() {
            if process.try_wait().ok().flatten().is_none() && process.kill().is_ok() {
                let _ = process.wait();
            }
        }
        if let Some(session) = self.session.take() {
            if let Ok(files) = fs::read_dir(&session) {
                for entry in files.flatten() {
                    if entry.file_type().is_ok_and(|kind| kind.is_file()) {
                        let _ = fs::remove_file(entry.path());
                    }
                }
            }
            let _ = fs::remove_dir(session);
        }
    }
}

fn clock(seconds: f64) -> String {
    let seconds = seconds.max(0.0) as u64;
    if seconds >= 3600 {
        format!(
            "{}:{:02}:{:02}",
            seconds / 3600,
            seconds / 60 % 60,
            seconds % 60
        )
    } else {
        format!("{}:{:02}", seconds / 60, seconds % 60)
    }
}

fn rounded(ui: &Ui, rect: Rect, palette: &Palette) {
    ui.painter().rect(
        rect,
        9.0,
        palette.panel,
        Stroke::new(1.0_f32, palette.line),
        egui::StrokeKind::Inside,
    );
}

enum Glyph {
    Play,
    Pause,
    Volume,
    Muted,
    Close,
    Minimize,
    Maximize,
}

fn symbol(
    ui: &mut Ui,
    rect: Rect,
    name: &str,
    glyph: Glyph,
    palette: &Palette,
    enabled: bool,
) -> bool {
    let id = match glyph {
        Glyph::Play | Glyph::Pause => "preview transport",
        Glyph::Volume | Glyph::Muted => "preview mute",
        Glyph::Close => "preview close",
        Glyph::Minimize => "preview minimize",
        Glyph::Maximize => "preview maximize",
    };
    let response = ui.interact(
        rect,
        ui.id().with(id),
        if enabled {
            Sense::click()
        } else {
            Sense::hover()
        },
    );
    response.widget_info(|| egui::WidgetInfo::labeled(egui::WidgetType::Button, enabled, name));
    let painter = ui.painter();
    if response.hovered() || response.has_focus() {
        painter.rect_filled(rect.shrink(2.0), 6.0, palette.hover);
    }
    if response.has_focus() {
        painter.rect_stroke(
            rect.shrink(2.0),
            5.0,
            Stroke::new(1.0_f32, palette.accent),
            egui::StrokeKind::Inside,
        );
    }
    let c = rect.center();
    let color = if enabled { palette.text } else { palette.muted };
    let stroke = Stroke::new(1.6_f32, color);
    let p = |x, y| c + vec2(x, y);
    let line = |a, b| painter.line_segment([a, b], stroke);
    match glyph {
        Glyph::Play => {
            painter.add(Shape::convex_polygon(
                vec![p(-5.0, -7.0), p(7.0, 0.0), p(-5.0, 7.0)],
                color,
                Stroke::NONE,
            ));
        }
        Glyph::Pause => {
            for x in [-4.0, 4.0] {
                painter.rect_filled(
                    Rect::from_center_size(p(x, 0.0), vec2(3.6, 15.0)),
                    0.0,
                    color,
                );
            }
        }
        Glyph::Volume | Glyph::Muted => {
            painter.add(Shape::convex_polygon(
                vec![
                    p(-9.0, -3.0),
                    p(-5.0, -3.0),
                    p(-1.0, -7.0),
                    p(-1.0, 7.0),
                    p(-5.0, 3.0),
                    p(-9.0, 3.0),
                ],
                color,
                Stroke::NONE,
            ));
            if matches!(glyph, Glyph::Muted) {
                line(p(3.0, -3.0), p(9.0, 3.0));
                line(p(3.0, 3.0), p(9.0, -3.0));
            } else {
                painter.add(Shape::line(
                    vec![p(4.0, -5.0), p(7.0, -2.0), p(7.0, 2.0), p(4.0, 5.0)],
                    stroke,
                ));
            }
        }
        Glyph::Close => {
            line(p(-5.0, -5.0), p(5.0, 5.0));
            line(p(-5.0, 5.0), p(5.0, -5.0));
        }
        Glyph::Minimize => {
            line(p(-6.0, 3.0), p(6.0, 3.0));
        }
        Glyph::Maximize => {
            painter.rect_stroke(
                Rect::from_center_size(c, vec2(11.0, 11.0)),
                0.0,
                stroke,
                egui::StrokeKind::Inside,
            );
        }
    }
    response.clicked()
}

fn resize_edges(ui: &mut Ui, rect: Rect) {
    use egui::ResizeDirection::*;
    let hit = 5.0;
    let edge = rect.shrink(hit);
    let areas = [
        (
            North,
            Rect::from_min_max(
                pos2(edge.left(), rect.top()),
                pos2(edge.right(), edge.top()),
            ),
            egui::CursorIcon::ResizeVertical,
        ),
        (
            South,
            Rect::from_min_max(
                pos2(edge.left(), edge.bottom()),
                pos2(edge.right(), rect.bottom()),
            ),
            egui::CursorIcon::ResizeVertical,
        ),
        (
            West,
            Rect::from_min_max(
                pos2(rect.left(), edge.top()),
                pos2(edge.left(), edge.bottom()),
            ),
            egui::CursorIcon::ResizeHorizontal,
        ),
        (
            East,
            Rect::from_min_max(
                pos2(edge.right(), edge.top()),
                pos2(rect.right(), edge.bottom()),
            ),
            egui::CursorIcon::ResizeHorizontal,
        ),
        (
            NorthWest,
            Rect::from_min_max(rect.min, edge.min),
            egui::CursorIcon::ResizeNwSe,
        ),
        (
            SouthEast,
            Rect::from_min_max(edge.max, rect.max),
            egui::CursorIcon::ResizeNwSe,
        ),
        (
            NorthEast,
            Rect::from_min_max(
                pos2(edge.right(), rect.top()),
                pos2(rect.right(), edge.top()),
            ),
            egui::CursorIcon::ResizeNeSw,
        ),
        (
            SouthWest,
            Rect::from_min_max(
                pos2(rect.left(), edge.bottom()),
                pos2(edge.left(), rect.bottom()),
            ),
            egui::CursorIcon::ResizeNeSw,
        ),
    ];
    for (index, (direction, area, cursor)) in areas.into_iter().enumerate() {
        let response = ui
            .interact(area, ui.id().with(("preview resize", index)), Sense::drag())
            .on_hover_cursor(cursor);
        if response.drag_started() {
            ui.ctx()
                .send_viewport_cmd(ViewportCommand::BeginResize(direction));
        }
    }
}

pub fn run(
    root: PathBuf,
    owner: usize,
    path: PathBuf,
    muted: bool,
    theme: Option<&str>,
) -> eframe::Result {
    let palette = Palette::load(&root, theme);
    let title = path
        .file_name()
        .unwrap_or(path.as_os_str())
        .to_string_lossy()
        .into_owned();
    let high_contrast = platform::high_contrast();
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([860.0, 540.0])
            .with_min_inner_size([210.0, 152.0])
            .with_decorations(high_contrast)
            .with_visible(false)
            .with_taskbar(false)
            .with_icon(icon(&root)),
        ..Default::default()
    };
    eframe::run_native(
        &format!("{title} — Quick Preview"),
        options,
        Box::new(move |creation| {
            palette.apply(&creation.egui_ctx);
            let released = Arc::new(AtomicBool::new(false));
            let closing = released.clone();
            let ctx = creation.egui_ctx.clone();
            std::thread::spawn(move || {
                let _ = io::stdin().read(&mut [0]);
                closing.store(true, Ordering::Relaxed);
                ctx.request_repaint();
            });
            Ok(Box::new(Preview {
                palette,
                theme_watch: crate::theme_picker::ThemeWatch::new(&root),
                root,
                path,
                title,
                owner,
                released,
                high_contrast,
                initialized: false,
                shown: false,
                cloaked: false,
                reveal_at: None,
                opening: Instant::now(),
                surface: null_mut(),
                renderer: None,
                session: None,
                ready: false,
                fitted: false,
                stopped: false,
                last_pointer: None,
                keyboard: false,
                sliding: false,
                geometry: None,
                state: Playback {
                    muted,
                    ..Default::default()
                },
                command: Command::default(),
                sequence: 0,
                sent_seek: 0,
                sent_mute: 0,
                position: 0.0,
            }))
        }),
    )
}

#[cfg(test)]
mod tests {
    use super::clock;
    #[test]
    fn preview_clock_does_not_wrap_at_24_hours() {
        assert_eq!(clock(89.0 * 3600.0 + 30.0), "89:00:30");
    }
}
