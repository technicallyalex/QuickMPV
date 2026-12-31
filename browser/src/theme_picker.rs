use crate::{icon, platform, rgb, Palette};
use eframe::egui::{self, Color32, Key};
use std::io::{self, Write};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime};

pub const ROLES: [&str; 13] = [
    "background",
    "panel",
    "hover",
    "selected",
    "line",
    "track",
    "accent",
    "accent_hover",
    "text",
    "muted",
    "scrim",
    "on_accent",
    "tooltip",
];
const PREFIX: &str = "custom1-";
const CUSTOM: &str = "custom";
const THEME_SETTING: &str = "script-opts-append=quick-ui-theme=";

pub fn saved_theme(contents: &str) -> Option<&str> {
    contents
        .lines()
        .filter_map(|line| line.trim().strip_prefix(THEME_SETTING))
        .next_back()
}

pub struct ThemeWatch {
    root: PathBuf,
    path: PathBuf,
    modified: Option<SystemTime>,
    saved: Option<String>,
    due: Instant,
}

impl ThemeWatch {
    pub fn new(root: &std::path::Path) -> Self {
        let path = root.join("portable_config/quick-preferences.conf");
        let modified = path.metadata().and_then(|meta| meta.modified()).ok();
        let saved = std::fs::read_to_string(&path)
            .ok()
            .and_then(|text| saved_theme(&text).map(str::to_owned));
        Self {
            root: root.to_path_buf(),
            path,
            modified,
            saved,
            due: Instant::now(),
        }
    }

    pub fn refresh(
        &mut self,
        ctx: &egui::Context,
        hwnd: windows_sys::Win32::Foundation::HWND,
        palette: &mut Palette,
    ) {
        let now = Instant::now();
        if now >= self.due {
            self.due = now + Duration::from_millis(450);
            if let Ok(modified) = self.path.metadata().and_then(|meta| meta.modified()) {
                if self.modified != Some(modified) {
                    if let Ok(contents) = std::fs::read_to_string(&self.path) {
                        self.modified = Some(modified);
                        let saved = saved_theme(&contents);
                        if self.saved.as_deref() != saved {
                            self.saved = saved.map(str::to_owned);
                            *palette = Palette::load(&self.root, saved);
                            palette.apply_style(ctx);
                            if !hwnd.is_null() {
                                platform::caption(hwnd, palette.background, palette.text);
                            }
                            #[cfg(feature = "capture-qa")]
                            if let Some(directory) = std::env::var_os("QUICKMPV_THEME_WATCH_QA") {
                                let output = PathBuf::from(directory)
                                    .join(format!("palette-{}.txt", std::process::id()));
                                let _ = std::fs::write(output, &palette.id);
                            }
                        }
                    }
                }
            }
        }
        ctx.request_repaint_after(self.due.saturating_duration_since(now));
    }
}

pub fn parse_custom(id: &str) -> Option<([Color32; 13], Color32)> {
    let (accent, encoded) = id.strip_prefix(PREFIX)?.split_once('-')?;
    let accent = parse_color(accent)?;
    if encoded.len() != ROLES.len() * 6 || !encoded.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return None;
    }
    let colors =
        std::array::from_fn(|i| rgb(u32::from_str_radix(&encoded[i * 6..i * 6 + 6], 16).unwrap()));
    Some((colors, accent))
}

fn parse_color(value: &str) -> Option<Color32> {
    let value = value.trim().trim_start_matches('#');
    if value.len() != 6 || !value.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return None;
    }
    u32::from_str_radix(value, 16).ok().map(rgb)
}

fn hex(color: Color32) -> String {
    format!("{:02X}{:02X}{:02X}", color.r(), color.g(), color.b())
}

pub fn luminance(color: Color32) -> f32 {
    let linear = |component: u8| {
        let value = f32::from(component) / 255.0;
        if value <= 0.04045 {
            value / 12.92
        } else {
            ((value + 0.055) / 1.055).powf(2.4)
        }
    };
    0.2126 * linear(color.r()) + 0.7152 * linear(color.g()) + 0.0722 * linear(color.b())
}

fn contrast(first: Color32, second: Color32) -> f32 {
    let (a, b) = (luminance(first), luminance(second));
    (a.max(b) + 0.05) / (a.min(b) + 0.05)
}

fn mix(first: Color32, second: Color32, ratio: f32) -> Color32 {
    let blend = |a, b| egui::lerp(f32::from(a)..=f32::from(b), ratio).round() as u8;
    Color32::from_rgb(
        blend(first.r(), second.r()),
        blend(first.g(), second.g()),
        blend(first.b(), second.b()),
    )
}

fn text_color(background: Color32) -> Color32 {
    if contrast(background, Color32::BLACK) >= contrast(background, Color32::WHITE) {
        Color32::BLACK
    } else {
        Color32::WHITE
    }
}

fn contrast_color(color: Color32, toward: Color32, surfaces: &[Color32], minimum: f32) -> Color32 {
    for step in 0..=100 {
        let candidate = mix(color, toward, step as f32 / 100.0);
        if surfaces
            .iter()
            .all(|surface| contrast(*surface, candidate) >= minimum)
        {
            return candidate;
        }
    }
    toward
}

fn custom(background: Color32, chosen_accent: Color32) -> String {
    let text = text_color(background);
    let surface_tint = if contrast(background, text) >= 8.0 {
        text
    } else {
        text_color(text)
    };
    let panel = mix(background, surface_tint, 0.06);
    let hover = mix(background, surface_tint, 0.12);
    let selected = mix(background, surface_tint, 0.18);
    let surfaces = [background, panel, hover, selected];
    let accent = contrast_color(chosen_accent, text, &surfaces, 3.0);
    let accent_hover = contrast_color(mix(accent, text, 0.22), text, &surfaces, 3.0);
    let track = contrast_color(mix(background, text, 0.35), text, &[panel], 3.0);
    let muted = contrast_color(mix(text, background, 0.30), text, &surfaces, 4.5);
    let tooltip = contrast_color(mix(panel, chosen_accent, 0.13), surface_tint, &[text], 4.5);
    let colors = [
        background,
        panel,
        hover,
        selected,
        mix(background, text, 0.28),
        track,
        accent,
        accent_hover,
        text,
        muted,
        mix(background, Color32::BLACK, 0.66),
        text_color(accent),
        tooltip,
    ];
    format!(
        "{PREFIX}{}-{}",
        hex(chosen_accent),
        colors.into_iter().map(hex).collect::<String>()
    )
}

struct Preset {
    id: String,
    name: String,
    background: Color32,
    accent: Color32,
}

fn presets(root: &std::path::Path) -> Vec<Preset> {
    let catalog = std::fs::read_to_string(root.join("portable_config/quick-theme.json"))
        .ok()
        .and_then(|json| serde_json::from_str::<serde_json::Value>(&json).ok())
        .unwrap_or_default();
    let mut presets: Vec<_> = catalog["themes"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(|row| {
            Some(Preset {
                id: row[0].as_str()?.into(),
                name: row[1].as_str()?.into(),
                background: parse_color(row[2].as_str()?)?,
                accent: parse_color(row[8].as_str()?)?,
            })
        })
        .collect();
    if presets.is_empty() {
        presets.push(Preset {
            id: "c2".into(),
            name: "Navy and Periwinkle".into(),
            background: rgb(0x0B1940),
            accent: rgb(0x9AA5FF),
        });
    }
    presets
}

struct Picker {
    root: PathBuf,
    presets: Vec<Preset>,
    selection: String,
    active: String,
    background: String,
    accent: String,
    result: Arc<Mutex<Option<String>>>,
    palette: Palette,
    positioned: bool,
}

impl Picker {
    fn selection_id(&self) -> Option<String> {
        if self.selection == CUSTOM {
            Some(custom(
                parse_color(&self.background)?,
                parse_color(&self.accent)?,
            ))
        } else {
            Some(self.selection.clone())
        }
    }

    fn color_field(ui: &mut egui::Ui, title: &str, value: &mut String) -> bool {
        let label = ui.label(title);
        ui.horizontal(|ui| {
            let mut components = parse_color(value).unwrap_or(Color32::BLACK).to_array();
            let picker = ui
                .color_edit_button_srgb((&mut components[..3]).try_into().unwrap())
                .labelled_by(label.id);
            let changed = picker.changed();
            if changed {
                *value = format!(
                    "#{}",
                    hex(Color32::from_rgb(
                        components[0],
                        components[1],
                        components[2]
                    ))
                );
            }
            let edit = ui
                .add(egui::TextEdit::singleline(value).desired_width(92.0))
                .labelled_by(label.id);
            changed || edit.changed()
        })
        .inner
    }
}

impl eframe::App for Picker {
    fn update(&mut self, ctx: &egui::Context, frame: &mut eframe::Frame) {
        let hwnd = platform::hwnd(frame);
        if !self.positioned && !hwnd.is_null() {
            self.positioned = true;
            platform::place_window(hwnd, 0, None, true);
            platform::caption(hwnd, self.palette.background, self.palette.text);
        }
        if let Some(id) = self.selection_id().filter(|id| *id != self.active) {
            self.palette = Palette::load(&self.root, Some(&id));
            self.palette.apply_style(ctx);
            platform::caption(hwnd, self.palette.background, self.palette.text);
            self.active = id;
        }
        if ctx.input(|input| input.key_pressed(Key::Escape)) {
            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
        }
        egui::CentralPanel::default()
            .frame(
                egui::Frame::new()
                    .fill(self.palette.background)
                    .inner_margin(18),
            )
            .show(ctx, |ui| {
                ui.heading("Interface theme");
                ui.add_space(4.0);
                let width = (ui.available_width() - ui.spacing().item_spacing.x) * 0.5;
                egui::ScrollArea::vertical()
                    .max_height((ui.available_height() - 160.0).max(110.0))
                    .auto_shrink([false, true])
                    .show(ui, |ui| {
                        egui::Grid::new("theme presets")
                            .num_columns(2)
                            .show(ui, |ui| {
                                for (index, preset) in self.presets.iter().enumerate() {
                                    let response = ui.add_sized(
                                        [width, 32.0],
                                        egui::Button::selectable(
                                            self.selection == preset.id,
                                            &preset.name,
                                        ),
                                    );
                                    let point =
                                        response.rect.right_center() - egui::vec2(15.0, 0.0);
                                    ui.painter().circle_filled(point, 7.0, preset.background);
                                    ui.painter().circle_filled(point, 4.0, preset.accent);
                                    if response.clicked() {
                                        self.selection.clone_from(&preset.id);
                                        ctx.request_repaint();
                                    }
                                    if index % 2 == 1 {
                                        ui.end_row();
                                    }
                                }
                            });
                    });
                ui.separator();
                if ui
                    .selectable_label(self.selection == CUSTOM, "Custom colors")
                    .clicked()
                {
                    self.selection = CUSTOM.into();
                    ctx.request_repaint();
                }
                ui.horizontal(|ui| {
                    let background_changed = ui
                        .vertical(|ui| Self::color_field(ui, "Background", &mut self.background))
                        .inner;
                    let accent_changed = ui
                        .vertical(|ui| Self::color_field(ui, "Accent", &mut self.accent))
                        .inner;
                    if background_changed || accent_changed {
                        self.selection = CUSTOM.into();
                        ctx.request_repaint();
                    }
                });
                let id = self.selection_id();
                if id.is_none() {
                    ui.colored_label(
                        self.palette.muted,
                        "Enter a six-digit hex color for each field.",
                    );
                }
                ui.add_space(4.0);
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    if self.palette.button(ui, "Apply theme", id.is_some(), true) {
                        *self.result.lock().unwrap() = id;
                        ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                    }
                    if self.palette.button(ui, "Cancel", true, false) {
                        ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                    }
                });
            });
        #[cfg(feature = "capture-qa")]
        crate::capture_frame(ctx);
    }
}

pub fn run(root: PathBuf, requested: Option<&str>, previous: Option<&str>) -> eframe::Result {
    let result = Arc::new(Mutex::new(None));
    let palette = Palette::load(&root, requested);
    let initial = palette.id.clone();
    let saved = parse_custom(&initial).or_else(|| previous.and_then(parse_custom));
    let (background, accent) = saved.map_or_else(
        || {
            let seed = presets(&root)
                .into_iter()
                .find(|preset| preset.id == initial);
            seed.map_or((palette.background, palette.accent), |preset| {
                (preset.background, preset.accent)
            })
        },
        |(colors, accent)| (colors[0], accent),
    );
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([590.0, 560.0])
            .with_min_inner_size([465.0, 400.0])
            .with_icon(icon(&root)),
        ..Default::default()
    };
    let picked = result.clone();
    eframe::run_native(
        "QuickMPV Themes",
        options,
        Box::new(move |creation| {
            palette.apply(&creation.egui_ctx);
            let selection = if initial.starts_with(PREFIX) {
                CUSTOM.into()
            } else {
                initial.clone()
            };
            Ok(Box::new(Picker {
                presets: presets(&root),
                root,
                selection,
                active: initial,
                background: format!("#{}", hex(background)),
                accent: format!("#{}", hex(accent)),
                palette,
                result: picked,
                positioned: false,
            }))
        }),
    )?;
    if let Some(value) = result.lock().unwrap().as_ref() {
        let mut stdout = io::stdout().lock();
        let _ = writeln!(stdout, "{value}").and_then(|_| stdout.flush());
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn custom_palette_keeps_seed_and_legible_foregrounds() {
        for shade in (0..=255).step_by(3) {
            let background = Color32::from_gray(shade);
            let seed = rgb(0xED245B);
            let (roles, saved_seed) = parse_custom(&custom(background, seed)).unwrap();
            assert_eq!(roles[0], background);
            assert_eq!(saved_seed, seed);
            for surface in &roles[..4] {
                assert!(contrast(*surface, roles[8]) >= 4.5, "{shade}");
                assert!(contrast(*surface, roles[9]) >= 4.5, "{shade}");
            }
            assert!(contrast(roles[6], roles[11]) >= 4.5, "{shade}");
        }
        assert!(parse_custom("custom1-XXXXXX-GARBAGE").is_none());
    }
}
