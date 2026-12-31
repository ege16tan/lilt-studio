#![cfg_attr(all(windows, not(debug_assertions)), windows_subsystem = "windows")]

use std::{
    io,
    io::Write as _,
    path::{Path, PathBuf},
    sync::mpsc,
};

use eframe::egui;
use lilt_core::{Document, Entry, Millis, Source, Word};

mod editing;
mod online;
mod playback;
mod song;

use online::LyricMatch;
use song::{ImportedLyrics, Song};

fn main() -> eframe::Result {
    let options = eframe::NativeOptions {
        renderer: eframe::Renderer::Wgpu,
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([1060.0, 680.0])
            .with_min_inner_size([760.0, 480.0]),
        ..Default::default()
    };
    eframe::run_native(
        "LILT Studio",
        options,
        Box::new(|cc| {
            let mut style = egui::Style::default();
            style.visuals = egui::Visuals::light();
            style.visuals.panel_fill = egui::Color32::WHITE;
            style.visuals.selection.bg_fill = egui::Color32::from_gray(180);
            style.visuals.hyperlink_color = egui::Color32::BLACK;
            style.animation_time = 0.0;
            cc.egui_ctx.set_style(style);
            Ok(Box::<Studio>::default())
        }),
    )
}

#[derive(Default)]
struct Studio {
    session: Option<Session>,
    song: Option<Song>,
    player: Option<playback::Player>,
    player_error: Option<String>,
    cover_texture: Option<egui::TextureHandle>,
    ready_lyrics: Option<ImportedLyrics>,
    status: String,
    confirmation: Option<PendingAction>,
    lookup: Option<mpsc::Receiver<Result<Vec<LyricMatch>, String>>>,
    matches: Vec<LyricMatch>,
    paste: Option<String>,
}

#[derive(Clone, Copy)]
enum PendingAction {
    OpenSong,
    BackToPlayer,
    Close,
}

struct Session {
    path: PathBuf,
    document: Document,
    selected_line: Option<usize>,
    draft: Option<Draft>,
    dirty: bool,
    estimated_lines: bool,
}

struct Draft {
    word_index: usize,
    start: String,
    end: String,
    error: Option<String>,
}

impl Session {
    fn new(path: PathBuf, lyrics: ImportedLyrics) -> Self {
        let ImportedLyrics {
            document,
            estimated,
        } = lyrics;
        let selected_line = document
            .entries
            .iter()
            .position(|entry| matches!(entry, Entry::Timed(_)));
        Self {
            path,
            document,
            selected_line,
            draft: None,
            dirty: false,
            estimated_lines: estimated,
        }
    }

    fn has_unsaved_changes(&self) -> bool {
        self.dirty
            || self.draft.as_ref().is_some_and(|draft| {
                let Some(Entry::Timed(line)) =
                    self.selected_line.map(|i| &self.document.entries[i])
                else {
                    return false;
                };
                let word = &line.words()[draft.word_index];
                draft.start != word.start.ms.to_string() || draft.end != word.end.ms.to_string()
            })
    }

    fn export(&mut self, path: &Path) -> io::Result<()> {
        let directory = path
            .parent()
            .filter(|parent| !parent.as_os_str().is_empty())
            .unwrap_or_else(|| Path::new("."));
        let mut file = tempfile::NamedTempFile::new_in(directory)?;
        file.write_all(self.document.to_elrc().as_bytes())?;
        file.as_file().sync_all()?;
        file.persist_noclobber(path).map_err(|error| error.error)?;
        self.dirty = false;
        Ok(())
    }

    fn lines_ui(&mut self, ui: &mut egui::Ui) {
        let mut order = 0;
        egui::ScrollArea::vertical().show(ui, |ui| {
            for (index, entry) in self.document.entries.iter().enumerate() {
                let Entry::Timed(line) = entry else { continue };
                order += 1;
                let text: String = line.words().iter().map(|word| word.text.as_str()).collect();
                let label = format!("{order}   {}\n{}", timestamp(line.start), text.trim());
                let clicked = ui
                    .selectable_label(self.selected_line == Some(index), label)
                    .clicked();
                if clicked && self.selected_line != Some(index) && self.draft.is_none() {
                    self.selected_line = Some(index);
                }
            }
        });
    }

    fn words_ui(&mut self, ui: &mut egui::Ui) {
        let Some(Entry::Timed(line)) = self
            .selected_line
            .map(|index| &mut self.document.entries[index])
        else {
            ui.label("Die Datei enthält keine Zeilen mit Zeitmarken.");
            return;
        };

        ui.heading(format!("Zeile bei {}", timestamp(line.start)));
        if line.words().is_empty() {
            ui.label("Diese Zeile enthält keine Wörter.");
            return;
        }

        if let Some(draft) = &mut self.draft {
            let mut apply = false;
            let mut cancel = false;
            ui.group(|ui| {
                ui.label(format!(
                    "Timing für „{}“",
                    line.words()[draft.word_index].text.trim()
                ));
                ui.horizontal(|ui| {
                    ui.label("Start (ms)");
                    ui.add(egui::TextEdit::singleline(&mut draft.start).desired_width(80.0));
                    ui.label("Ende (ms)");
                    ui.add(egui::TextEdit::singleline(&mut draft.end).desired_width(80.0));
                });
                ui.horizontal(|ui| {
                    apply = ui.button("Übernehmen").clicked();
                    cancel = ui.button("Abbrechen").clicked();
                });
                if let Some(error) = &draft.error {
                    ui.colored_label(ui.visuals().error_fg_color, error);
                }
            });

            if apply {
                let word = &line.words()[draft.word_index];
                let parsed =
                    draft.start.trim().parse::<Millis>().and_then(|start| {
                        draft.end.trim().parse::<Millis>().map(|end| (start, end))
                    });
                match parsed {
                    Ok((start, end)) => {
                        let changed = (start, end) != (word.start.ms, word.end.ms);
                        let earliest = draft
                            .word_index
                            .checked_sub(1)
                            .map_or(line.start, |index| line.words()[index].end.ms);
                        let latest = line
                            .words()
                            .get(draft.word_index + 1)
                            .map_or(Millis::MAX, |word| word.start.ms);
                        if line.set_word_times(draft.word_index, start, end) {
                            self.dirty |= changed;
                            self.draft = None;
                        } else {
                            draft.error = Some(format!(
                                "Start und Ende müssen in dieser Reihenfolge zwischen {earliest} und {latest} ms liegen."
                            ));
                        }
                    }
                    Err(_) => {
                        draft.error =
                            Some("Gib beide Werte als ganze Millisekunden ein.".to_owned())
                    }
                }
            } else if cancel {
                self.draft = None;
            }
        }

        egui::ScrollArea::both().show(ui, |ui| {
            egui::Grid::new("word-timings")
                .striped(true)
                .show(ui, |ui| {
                    for heading in ["Wort", "Start", "Ende", "Quelle (Start / Ende)", ""] {
                        ui.strong(heading);
                    }
                    ui.end_row();
                    for (index, word) in line.words().iter().enumerate() {
                        ui.label(word.text.trim());
                        ui.monospace(timestamp(word.start.ms));
                        ui.monospace(timestamp(word.end.ms));
                        ui.label(format!(
                            "{} / {}",
                            source(word.start.source),
                            source(word.end.source)
                        ));
                        if ui
                            .add_enabled(self.draft.is_none(), egui::Button::new("Bearbeiten"))
                            .clicked()
                        {
                            self.draft = Some(word_draft(index, word));
                        }
                        ui.end_row();
                    }
                });
        });
    }
}

fn word_draft(word_index: usize, word: &Word) -> Draft {
    Draft {
        word_index,
        start: word.start.ms.to_string(),
        end: word.end.ms.to_string(),
        error: None,
    }
}

fn timestamp(ms: Millis) -> String {
    format!("{:02}:{:02}.{:03}", ms / 60_000, ms / 1000 % 60, ms % 1000)
}

fn source(value: Source) -> &'static str {
    match value {
        Source::Original => "Original",
        Source::Estimated => "Geschätzt",
        Source::Edited => "Bearbeitet",
    }
}

impl Studio {
    fn request(&mut self, action: PendingAction, unsaved: bool, ctx: &egui::Context) {
        if unsaved {
            self.confirmation = Some(action);
        } else {
            self.perform(action, ctx);
        }
    }

    fn perform(&mut self, action: PendingAction, ctx: &egui::Context) {
        match action {
            PendingAction::OpenSong => self.open_song(ctx),
            PendingAction::BackToPlayer => self.session = None,
            PendingAction::Close => {
                self.session = None;
                self.cover_texture = None;
                ctx.send_viewport_cmd(egui::ViewportCommand::Close);
            }
        }
    }

    fn open_song(&mut self, ctx: &egui::Context) {
        let mut dialog = rfd::FileDialog::new().add_filter("Audio", song::AUDIO_EXTENSIONS);
        if let Some(directory) = self.song.as_ref().and_then(|song| song.path.parent()) {
            dialog = dialog.set_directory(directory);
        } else if let Some(profile) = std::env::var_os("USERPROFILE") {
            let music = PathBuf::from(profile).join("Music");
            if music.is_dir() {
                dialog = dialog.set_directory(music);
            }
        }
        let Some(path) = dialog.pick_file() else {
            return;
        };
        match Song::open(path) {
            Ok((song, embedded)) => {
                self.session = None;
                self.cover_texture = song.cover().and_then(|bytes| {
                    let image = image::load_from_memory(bytes).ok()?;
                    let rgba = image.thumbnail(768, 768).into_rgba8();
                    let size = [rgba.width() as usize, rgba.height() as usize];
                    Some(ctx.load_texture(
                        "song-cover",
                        egui::ColorImage::from_rgba_unmultiplied(size, &rgba),
                        Default::default(),
                    ))
                });
                self.lookup = None;
                self.matches.clear();
                self.player = match playback::Player::open(&song.path) {
                    Ok(player) => {
                        self.player_error = None;
                        Some(player)
                    }
                    Err(error) => {
                        self.player_error = Some(error.to_string());
                        None
                    }
                };
                self.song = Some(song);
                self.ready_lyrics = embedded;
                self.status.clear();
            }
            Err(error) => self.status = format!("Song konnte nicht geöffnet werden. {error}"),
        }
    }

    fn search_online(&mut self, ctx: &egui::Context) {
        let Some(song) = &self.song else { return };
        let (title, artist) = (song.title.clone(), song.artist.clone());
        let (sender, receiver) = mpsc::channel();
        let ctx = ctx.clone();
        self.lookup = Some(receiver);
        self.matches.clear();
        self.status = "Suche nach Liedtext …".to_owned();
        std::thread::spawn(move || {
            let _ = sender.send(online::search(&title, &artist));
            ctx.request_repaint();
        });
    }

    fn poll_lookup(&mut self) {
        let Some(receiver) = &self.lookup else { return };
        let result = match receiver.try_recv() {
            Ok(result) => result,
            Err(mpsc::TryRecvError::Empty) => return,
            Err(mpsc::TryRecvError::Disconnected) => Err("Suche wurde unterbrochen.".to_owned()),
        };
        self.lookup = None;
        match result {
            Ok(matches) if matches.is_empty() => {
                self.status =
                    "Kein Online-Treffer. Öffne eine LRC/ELRC-Datei oder füge Liedtext ein."
                        .to_owned();
            }
            Ok(matches) => {
                self.matches = matches;
                self.status.clear();
            }
            Err(error) => {
                self.status = format!("Online-Suche fehlgeschlagen. {error}");
            }
        }
    }

    fn use_lyrics(&mut self, lyrics: ImportedLyrics, status: &str) {
        let Some(song) = &self.song else { return };
        self.session = Some(Session::new(song.path.clone(), lyrics));
        self.lookup = None;
        self.matches.clear();
        self.status = status.to_owned();
    }

    fn edit_lyrics(&mut self, _ctx: &egui::Context) {
        if self.session.is_some() {
            return;
        }
        let embedded = self.ready_lyrics.take().or_else(|| {
            self.song
                .as_ref()
                .and_then(|song| song.embedded_lyrics().ok().flatten())
        });
        if let (Some(song), Some(lyrics)) = (&self.song, embedded) {
            self.session = Some(Session::new(song.path.clone(), lyrics));
            self.status = "Eingebetteter Liedtext geladen.".to_owned();
            return;
        }
        self.status =
            "Kein eingebetteter Liedtext. Öffne eine Lyrics-Datei oder füge Text ein.".to_owned();
    }

    fn open_lyrics(&mut self) {
        let mut dialog = rfd::FileDialog::new().add_filter("Lyrics", &["lrc", "elrc"]);
        if let Some(song) = &self.song
            && let Some(parent) = song.path.parent()
        {
            dialog = dialog.set_directory(parent);
        }
        let Some(path) = dialog.pick_file() else {
            return;
        };
        let metadata = self.song.as_ref().map(|song| editing::LyricsMetadata {
            title: Some(&song.title),
            artist: Some(&song.artist),
            album: Some(song.album()),
        });
        let duration = self.song.as_ref().map_or(0, |song| song.duration());
        match editing::load(&path, duration, metadata.as_ref()) {
            Ok(lyrics) => {
                self.session = Some(Session::new(path, lyrics));
                self.lookup = None;
                self.matches.clear();
                self.status.clear();
            }
            Err(error) => self.status = format!("Öffnen fehlgeschlagen: {error}"),
        }
    }

    fn export(&mut self) {
        let Some(session) = &mut self.session else {
            return;
        };
        let stem = session
            .path
            .file_stem()
            .unwrap_or_default()
            .to_string_lossy();
        let Some(mut path) = rfd::FileDialog::new()
            .add_filter("Enhanced LRC", &["elrc"])
            .set_file_name(format!("{stem}-edited.elrc"))
            .save_file()
        else {
            return;
        };
        if !path
            .extension()
            .is_some_and(|extension| extension.eq_ignore_ascii_case("elrc"))
        {
            path.set_extension("elrc");
        }
        let result = session.export(&path);
        self.status = match result {
            Ok(()) => format!("Gespeichert unter {}", path.display()),
            Err(error) if error.kind() == io::ErrorKind::AlreadyExists => {
                format!(
                    "{} existiert bereits. Wähle einen neuen Dateinamen.",
                    path.display()
                )
            }
            Err(error) => format!("Speichern fehlgeschlagen: {error}"),
        };
    }
}

impl eframe::App for Studio {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.poll_lookup();
        let unsaved = self
            .session
            .as_ref()
            .is_some_and(Session::has_unsaved_changes);
        if unsaved && ctx.input(|input| input.viewport().close_requested()) {
            ctx.send_viewport_cmd(egui::ViewportCommand::CancelClose);
            self.confirmation = Some(PendingAction::Close);
        }

        if self.session.is_some() {
            egui::TopBottomPanel::top("editor-header").show(ctx, |ui| {
                ui.horizontal(|ui| {
                    if ui.button("Zurück zum Player").clicked() {
                        self.request(PendingAction::BackToPlayer, unsaved, ctx);
                    }
                    ui.heading("Liedtext bearbeiten");
                    if unsaved {
                        ui.weak("Ungespeicherte Änderungen");
                    }
                });
            });
            egui::TopBottomPanel::bottom("editor-actions").show(ctx, |ui| {
                if !self.status.is_empty() {
                    ui.label(&self.status);
                }
                let enabled = self
                    .session
                    .as_ref()
                    .is_some_and(|s| s.selected_line.is_some() && s.draft.is_none());
                ui.horizontal(|ui| {
                    if ui
                        .add_enabled(enabled, egui::Button::new("ELRC kopieren"))
                        .clicked()
                    {
                        if let Some(session) = &self.session {
                            ctx.copy_text(session.document.to_elrc());
                        }
                        self.status = "ELRC wurde kopiert.".to_owned();
                    }
                    if ui
                        .add_enabled(enabled, egui::Button::new("Als ELRC speichern …"))
                        .clicked()
                    {
                        self.export();
                    }
                });
            });
            egui::SidePanel::left("lines")
                .default_width(260.0)
                .show(ctx, |ui| {
                    ui.heading("Zeilen");
                    if let Some(session) = &mut self.session {
                        session.lines_ui(ui);
                    }
                });
            egui::CentralPanel::default().show(ctx, |ui| {
                if let Some(session) = &mut self.session {
                    if session.estimated_lines { ui.label("Die Zeilenstarts sind grob geschätzt und können hier nicht verschoben werden."); }
                    session.words_ui(ui);
                }
            });
        } else {
            if self.song.is_some() {
                egui::TopBottomPanel::top("player-header").show(ctx, |ui| {
                    if ui.button("Song wechseln …").clicked() {
                        self.request(PendingAction::OpenSong, false, ctx);
                    }
                });
                egui::TopBottomPanel::bottom("lyrics-actions").show(ctx, |ui| {
                    ui.add_space(8.0);
                    ui.horizontal_wrapped(|ui| {
                        if ui.button("Lyrics bearbeiten").clicked() {
                            self.edit_lyrics(ctx);
                        }
                        if ui.button("Lyrics-Datei öffnen …").clicked() {
                            self.open_lyrics();
                        }
                        if ui.button("Lyrics einfügen …").clicked() {
                            self.paste = Some(String::new());
                        }
                        if self.lookup.is_none() && ui.button("Lyrics suchen").clicked() {
                            self.search_online(ctx);
                        }
                    });
                    ui.add_space(8.0);
                });
            }
            egui::CentralPanel::default().show(ctx, |ui| {
                if self.song.is_some() {
                    egui::ScrollArea::vertical().show(ui, |ui| {
                        ui.vertical_centered(|ui| {
                            let song = self.song.as_ref().unwrap();
                            ui.add_space(24.0);
                            let size = (ui.available_height() - 230.0).clamp(150.0, 248.0);
                            if let Some(texture) = &self.cover_texture {
                                let dimensions = texture.size_vec2();
                                let scale = size / dimensions.x.max(dimensions.y);
                                ui.image((texture.id(), dimensions * scale));
                            } else {
                                let (rect, _) = ui.allocate_exact_size(
                                    egui::Vec2::splat(size),
                                    egui::Sense::hover(),
                                );
                                ui.painter()
                                    .rect_filled(rect, 4.0, egui::Color32::from_gray(240));
                                ui.painter().text(
                                    rect.center(),
                                    egui::Align2::CENTER_CENTER,
                                    "Kein Cover",
                                    egui::FontId::proportional(14.0),
                                    egui::Color32::DARK_GRAY,
                                );
                            }
                            ui.add_space(14.0);
                            ui.label(egui::RichText::new(&song.title).size(28.0).strong());
                            ui.label(
                                egui::RichText::new(if song.artist.is_empty() {
                                    "Unbekannter Künstler"
                                } else {
                                    &song.artist
                                })
                                .size(17.0),
                            );
                            let track = song.track().map(|n| format!("Track {n}"));
                            let details =
                                [song.album(), song.genre(), track.as_deref().unwrap_or("")]
                                    .into_iter()
                                    .filter(|s| !s.is_empty())
                                    .collect::<Vec<_>>()
                                    .join(" · ");
                            if !details.is_empty() {
                                ui.weak(details);
                            }
                            ui.add_space(14.0);
                            if let Some(player) = &self.player {
                                if player.is_playing() {
                                    ctx.request_repaint_after(std::time::Duration::from_millis(
                                        100,
                                    ));
                                }
                                let duration = player.duration_ms();
                                let mut position = player.position_ms();
                                ui.scope(|ui| {
                                    let width = ui.available_width().min(360.0);
                                    ui.spacing_mut().slider_width = width;
                                    let area = ui.available_rect_before_wrap();
                                    let rect = egui::Rect::from_center_size(
                                        egui::pos2(area.center().x, area.top() + 10.0),
                                        egui::vec2(width, 20.0),
                                    );
                                    if duration == 0 {
                                        ui.disable();
                                    }
                                    if ui
                                        .put(
                                            rect,
                                            egui::Slider::new(&mut position, 0..=duration)
                                                .show_value(false)
                                                .trailing_fill(true),
                                        )
                                        .on_hover_text("Wiedergabeposition")
                                        .changed()
                                        && let Err(error) = player.seek(position)
                                    {
                                        self.player_error = Some(error.to_string());
                                    }
                                });
                                ui.weak(format!(
                                    "{} / {}",
                                    timestamp(position),
                                    timestamp(duration)
                                ));
                                ui.add_space(10.0);
                                let row = egui::Rect::from_center_size(
                                    egui::pos2(
                                        ui.available_rect_before_wrap().center().x,
                                        ui.cursor().top() + 24.0,
                                    ),
                                    egui::vec2(246.0, 48.0),
                                );
                                ui.allocate_rect(row, egui::Sense::hover());
                                let playing = player.is_playing();
                                let label = if playing { "Pause" } else { "Abspielen" };
                                let play_rect = egui::Rect::from_center_size(
                                    row.center(),
                                    egui::Vec2::splat(48.0),
                                );
                                let button = ui.put(
                                    play_rect,
                                    egui::Button::new("")
                                        .fill(egui::Color32::BLACK)
                                        .corner_radius(24),
                                );
                                button.widget_info(|| {
                                    egui::WidgetInfo::labeled(egui::WidgetType::Button, true, label)
                                });
                                let center = button.rect.center();
                                let painter = ui.painter();
                                let white = egui::Color32::WHITE;
                                if playing {
                                    for offset in [-5.0, 5.0] {
                                        painter.rect_filled(
                                            egui::Rect::from_center_size(
                                                center + egui::vec2(offset, 0.0),
                                                egui::vec2(4.0, 17.0),
                                            ),
                                            1.0,
                                            white,
                                        );
                                    }
                                } else {
                                    painter.add(egui::Shape::convex_polygon(
                                        vec![
                                            center + egui::vec2(-5.0, -9.0),
                                            center + egui::vec2(9.0, 0.0),
                                            center + egui::vec2(-5.0, 9.0),
                                        ],
                                        white,
                                        egui::Stroke::NONE,
                                    ));
                                }
                                if button.on_hover_text(label).clicked() {
                                    player.toggle();
                                }
                                for (offset, label) in
                                    [(-88.0, "-1 s"), (54.0, "Stop"), (94.0, "+1 s")]
                                {
                                    let rect = egui::Rect::from_center_size(
                                        row.center() + egui::vec2(offset, 0.0),
                                        egui::vec2(36.0, 28.0),
                                    );
                                    if ui.put(rect, egui::Button::new(label)).clicked() {
                                        let result = match label {
                                            "-1 s" => player.rewind(),
                                            "+1 s" => player.forward(),
                                            _ => {
                                                player.stop();
                                                Ok(())
                                            }
                                        };
                                        if let Err(error) = result {
                                            self.player_error = Some(error.to_string());
                                        }
                                    }
                                }
                            }
                            if let Some(error) = &self.player_error {
                                ui.colored_label(ui.visuals().error_fg_color, error);
                            }
                        });

                        if !self.matches.is_empty() {
                            ui.separator();
                            ui.heading("Liedtext auswählen");
                            let mut selected = None;
                            for (index, candidate) in self.matches.iter().enumerate() {
                                if ui
                                    .button(format!(
                                        "{} · {} · {} · {}{}",
                                        candidate.title,
                                        candidate.artist,
                                        candidate.album,
                                        candidate.duration_seconds.map_or_else(
                                            || "? s".to_owned(),
                                            |s| format!("{s:.0} s")
                                        ),
                                        if candidate.synced {
                                            " · synchronisiert"
                                        } else {
                                            ""
                                        }
                                    ))
                                    .clicked()
                                {
                                    selected = Some(index);
                                }
                            }
                            if let Some(index) = selected {
                                if let Some(song) = &self.song {
                                    match song.import_text(&self.matches[index].lyrics) {
                                        Ok(lyrics) => {
                                            self.use_lyrics(lyrics, "Online-Liedtext geladen.")
                                        }
                                        Err(error) => {
                                            self.status = format!(
                                                "Liedtext konnte nicht übernommen werden. {error}"
                                            )
                                        }
                                    }
                                }
                            }
                        }
                        if self.lookup.is_some() {
                            ui.spinner();
                        }
                        if !self.status.is_empty() {
                            ui.label(&self.status);
                        }
                    });
                } else {
                    let center = ui.available_rect_before_wrap().center();
                    let button = egui::Rect::from_center_size(center, egui::vec2(220.0, 64.0));
                    if ui
                        .put(button, egui::Button::new("Song auswählen"))
                        .clicked()
                    {
                        self.open_song(ctx);
                    }
                    if !self.status.is_empty() {
                        let status = egui::Rect::from_min_max(
                            egui::pos2(ui.min_rect().left(), button.bottom() + 8.0),
                            egui::pos2(ui.max_rect().right(), button.bottom() + 60.0),
                        );
                        ui.put(status, egui::Label::new(&self.status).wrap());
                    }
                }
            });
        }
        if let Some(text) = &mut self.paste {
            enum PasteAction {
                Cancel,
                Import,
            }
            let action = egui::Modal::new(egui::Id::new("paste-lyrics"))
                .show(ctx, |ui| {
                    ui.heading("Liedtext einfügen");
                    ui.add(
                        egui::TextEdit::multiline(text)
                            .desired_width(460.0)
                            .desired_rows(12),
                    );
                    if self
                        .status
                        .starts_with("Liedtext konnte nicht übernommen werden.")
                    {
                        ui.colored_label(ui.visuals().error_fg_color, &self.status);
                    }
                    ui.horizontal(|ui| {
                        if ui.button("Abbrechen").clicked() {
                            Some(PasteAction::Cancel)
                        } else if ui.button("Übernehmen").clicked() {
                            Some(PasteAction::Import)
                        } else {
                            None
                        }
                    })
                    .inner
                })
                .inner;
            match action {
                Some(PasteAction::Cancel) => self.paste = None,
                Some(PasteAction::Import) => {
                    let result = match &self.song {
                        Some(song) => song.import_text(text),
                        None => song::import_text(text, 0),
                    };
                    match result {
                        Ok(lyrics) => {
                            self.paste = None;
                            if self.song.is_some() {
                                self.use_lyrics(lyrics, "Liedtext eingefügt.");
                            } else {
                                self.session =
                                    Some(Session::new(PathBuf::from("lyrics.elrc"), lyrics));
                                self.status = "Liedtext eingefügt.".to_owned();
                            }
                        }
                        Err(error) => {
                            self.status =
                                format!("Liedtext konnte nicht übernommen werden. {error}")
                        }
                    }
                }
                None => {}
            }
        }

        if let Some(action) = self.confirmation {
            egui::Modal::new(egui::Id::new("unsaved-changes")).show(ctx, |ui| {
                ui.heading("Ungespeicherte Änderungen");
                ui.label("Sollen die Änderungen verworfen werden?");
                ui.horizontal(|ui| {
                    if ui.button("Zurück").clicked() {
                        self.confirmation = None;
                    }
                    if ui.button("Änderungen verwerfen").clicked() {
                        self.confirmation = None;
                        self.perform(action, ctx);
                    }
                });
            });
        }
    }
}

#[cfg(test)]
mod tests {
    use std::fs;

    use super::*;

    #[test]
    fn exports_edited_timing_without_replacing_either_existing_file() {
        let directory = tempfile::tempdir().unwrap();
        let original = directory.path().join("lyrics.elrc");
        let output = directory.path().join("lyrics-edited.elrc");
        let input = "[ti:Test]\n[00:02.00]<00:02.00>Eins<00:03.00>\n";
        fs::write(&original, input).unwrap();

        let lyrics = editing::load(&original, 0, None).unwrap();
        let mut session = Session::new(original.clone(), lyrics);
        let Entry::Timed(line) = &mut session.document.entries[1] else {
            panic!("expected lyric line");
        };
        assert!(line.set_word_times(0, 2045, 2980));
        session.dirty = true;

        assert_eq!(
            session.export(&original).unwrap_err().kind(),
            io::ErrorKind::AlreadyExists
        );
        assert!(session.dirty);
        assert_eq!(fs::read_to_string(&original).unwrap(), input);

        session.export(&output).unwrap();
        assert!(!session.dirty);
        let reopened_lyrics = editing::load(&output, 0, None).unwrap();
        let reopened = Session::new(output.clone(), reopened_lyrics);
        let Entry::Timed(line) = &reopened.document.entries[1] else {
            panic!("expected lyric line");
        };
        assert_eq!(
            (line.words()[0].start.ms, line.words()[0].end.ms),
            (2045, 2980)
        );

        assert_eq!(
            session.export(&output).unwrap_err().kind(),
            io::ErrorKind::AlreadyExists
        );
        assert_eq!(fs::read_dir(directory.path()).unwrap().count(), 2);
    }
}
