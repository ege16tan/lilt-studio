use std::{
    fs,
    path::{Path, PathBuf},
};

use lilt_core::{Document, Entry, Millis};
use lofty::{
    config::ParsingMode,
    file::{AudioFile, TaggedFileExt},
    id3::v2::{Frame, Id3v2Tag, SyncTextContentType, SynchronizedTextFrame, TimestampFormat},
    mp4::{AtomData, AtomIdent, Ilst},
    ogg::tag::VorbisComments,
    picture::PictureType,
    probe,
    tag::{Accessor, ItemKey, Tag, TagType},
};

pub(crate) const AUDIO_EXTENSIONS: &[&str] = &[
    "mp3", "flac", "ogg", "opus", "wav", "m4a", "mp4", "aac", "aiff", "aif",
];

pub(crate) struct Song {
    pub path: PathBuf,
    pub title: String,
    pub artist: String,
    album: String,
    duration: Millis,
    cover: Option<Vec<u8>>,
    genre: String,
    track: Option<u32>,
}

#[derive(Debug)]
pub struct ImportedLyrics {
    pub document: Document,
    pub estimated: bool,
}

impl Song {
    pub fn open(
        path: PathBuf,
    ) -> Result<(Self, Option<ImportedLyrics>), Box<dyn std::error::Error>> {
        let file = probe::read_from_path(&path)?;
        let primary = file.primary_tag();
        let tags: Vec<_> = primary
            .into_iter()
            .chain(
                file.tags()
                    .iter()
                    .filter(|tag| !primary.is_some_and(|primary| std::ptr::eq(primary, *tag))),
            )
            .collect();
        let title = tags
            .iter()
            .find_map(|tag| tag.title())
            .map(|value| value.into_owned())
            .unwrap_or_else(|| {
                path.file_stem()
                    .unwrap_or_default()
                    .to_string_lossy()
                    .into_owned()
            });
        let artist = tags
            .iter()
            .find_map(|tag| tag.artist())
            .map_or_else(String::new, |value| value.into_owned());
        let album = tags
            .iter()
            .find_map(|tag| tag.album())
            .map_or_else(String::new, |value| value.into_owned());
        let genre = tags
            .iter()
            .find_map(|tag| tag.genre())
            .map_or_else(String::new, |value| value.into_owned());
        let track = tags.iter().find_map(|tag| tag.track());
        let cover = tags
            .iter()
            .find_map(|tag| tag.get_picture_type(PictureType::CoverFront))
            .or_else(|| tags.iter().find_map(|tag| tag.pictures().first()))
            .map(|picture| picture.data().to_vec());
        let song = Self {
            path,
            title,
            artist,
            album,
            duration: file
                .properties()
                .duration()
                .as_millis()
                .min(Millis::MAX.into()) as Millis,
            cover,
            genre,
            track,
        };

        let lyrics = collect_lyrics(&tags);
        let embedded = select_embedded(&lyrics, |text| song.import_text(text));
        Ok((song, embedded))
    }

    pub fn embedded_lyrics(&self) -> Result<Option<ImportedLyrics>, Box<dyn std::error::Error>> {
        let file = probe::read_from_path(&self.path)?;
        let primary = file.primary_tag();
        let tags: Vec<_> = primary
            .into_iter()
            .chain(
                file.tags()
                    .iter()
                    .filter(|tag| !primary.is_some_and(|primary| std::ptr::eq(primary, *tag))),
            )
            .collect();
        let lyrics = collect_lyrics(&tags);
        Ok(select_embedded(&lyrics, |text| self.import_text(text)))
    }

    #[allow(dead_code)]
    pub fn duration(&self) -> Millis {
        self.duration
    }

    pub fn album(&self) -> &str {
        &self.album
    }

    pub fn cover(&self) -> Option<&[u8]> {
        self.cover.as_deref()
    }

    pub fn genre(&self) -> &str {
        &self.genre
    }

    pub fn track(&self) -> Option<u32> {
        self.track
    }

    pub fn import_text(&self, text: &str) -> Result<ImportedLyrics, Box<dyn std::error::Error>> {
        let mut lyrics = import_text(text, self.duration)?;
        lyrics.document = inject_metadata(
            text,
            lyrics.document,
            &self.title,
            &self.artist,
            &self.album,
        )?;
        Ok(lyrics)
    }
}

fn collect_lyrics(tags: &[&Tag]) -> Vec<String> {
    let mut lyrics = Vec::new();
    for &tag in tags {
        match tag.tag_type() {
            TagType::Id3v2 => {
                let id3 = Id3v2Tag::from(tag.clone());
                lyrics.extend(id3.into_iter().filter_map(|frame| match frame {
                    Frame::Binary(frame) if frame.id().as_str() == "SYLT" => {
                        let frame = SynchronizedTextFrame::parse(
                            &frame.data,
                            ParsingMode::Relaxed,
                            frame.flags(),
                        )
                        .ok()?;
                        (frame.content_type == SyncTextContentType::Lyrics
                            && frame.timestamp_format == TimestampFormat::MS)
                            .then(|| sylt_to_elrc(frame.content))
                    }
                    _ => None,
                }));
            }
            TagType::VorbisComments => {
                let vorbis = VorbisComments::from(tag.clone());
                lyrics.extend(vorbis.get_all("SYNCEDLYRICS").map(str::to_owned));
            }
            TagType::Mp4Ilst => {
                let ilst = Ilst::from(tag.clone());
                if let Some(atom) = ilst.get(&AtomIdent::Fourcc(*b"\xA9lrc")) {
                    lyrics.extend(atom.data().filter_map(|data| match data {
                        AtomData::UTF8(text) | AtomData::UTF16(text) => Some(text.clone()),
                        _ => None,
                    }));
                }
            }
            _ => {}
        }
        for key in [ItemKey::Lyrics, ItemKey::UnsyncLyrics] {
            lyrics.extend(tag.get_strings(key).map(str::to_owned));
        }
    }
    lyrics
}

fn select_embedded<F>(lyrics: &[String], parse: F) -> Option<ImportedLyrics>
where
    F: Fn(&str) -> Result<ImportedLyrics, Box<dyn std::error::Error>>,
{
    let mut candidates = lyrics.iter().filter_map(|text| parse(text).ok());
    let first = candidates.next();
    match first {
        Some(first) if first.estimated => candidates
            .find(|candidate| !candidate.estimated)
            .or(Some(first)),
        _ => first,
    }
}

pub(crate) fn inject_metadata(
    text: &str,
    mut document: Document,
    title: &str,
    artist: &str,
    album: &str,
) -> Result<Document, Box<dyn std::error::Error>> {
    let mut metadata = String::new();
    for (key, value) in [("ti", title), ("ar", artist), ("al", album)] {
        if !value.is_empty()
            && !text.lines().any(|line| {
                line.trim_start_matches('\u{feff}')
                    .starts_with(&format!("[{key}:"))
            })
        {
            let clean = value.replace(['\n', '\r', '[', ']'], " ");
            metadata.push_str(&format!("[{key}:{clean}]\n"));
        }
    }
    if !metadata.is_empty() {
        let mut entries = Document::parse(&metadata)?.entries;
        entries.append(&mut document.entries);
        document.entries = entries;
    }
    Ok(document)
}

pub(crate) fn read_lyrics(path: &Path) -> Result<String, Box<dyn std::error::Error>> {
    let bytes = fs::read(path)?;
    if let Some((bom, payload)) = bytes.split_first_chunk::<2>()
        && matches!(bom, [0xff, 0xfe] | [0xfe, 0xff])
    {
        let (units, remainder) = payload.as_chunks::<2>();
        if !remainder.is_empty() {
            return Err("Unvollständige UTF-16-Datei.".into());
        }
        let decode = if bom[0] == 0xff {
            u16::from_le_bytes
        } else {
            u16::from_be_bytes
        };
        return Ok(String::from_utf16(
            &units.iter().copied().map(decode).collect::<Vec<_>>(),
        )?);
    }
    Ok(String::from_utf8(bytes)?)
}

pub(crate) fn import_text(
    text: &str,
    duration: Millis,
) -> Result<ImportedLyrics, Box<dyn std::error::Error>> {
    let text = text.trim_start_matches('\u{feff}');
    let document = Document::parse(text)?;
    if document
        .entries
        .iter()
        .any(|entry| matches!(entry, Entry::Timed(_)))
    {
        return Ok(ImportedLyrics {
            document,
            estimated: false,
        });
    }
    let lines: Vec<_> = text
        .lines()
        .map(str::trim)
        .filter(|line| {
            !line.is_empty()
                && !line
                    .strip_prefix('[')
                    .and_then(|line| line.strip_suffix(']'))
                    .and_then(|tag| tag.split_once(':'))
                    .is_some_and(|(key, _)| {
                        matches!(
                            key,
                            "ti" | "ar" | "al" | "by" | "offset" | "length" | "re" | "ve"
                        )
                    })
        })
        .collect();
    if lines.is_empty() {
        return Err("Der Liedtext ist leer.".into());
    }
    let duration = if duration == 0 {
        lines.len() as u64 * 2_000
    } else {
        u64::from(duration)
    };
    let mut timed = String::new();
    for (index, line) in lines.iter().enumerate() {
        let start =
            (duration * index as u64 / lines.len() as u64).min(Millis::MAX.into()) as Millis;
        timed.push_str(&format!("[{}]{line}\n", lrc_time(start)));
    }
    Ok(ImportedLyrics {
        document: Document::parse(&timed)?,
        estimated: true,
    })
}

fn lrc_time(ms: Millis) -> String {
    format!("{:02}:{:02}.{:03}", ms / 60_000, ms / 1000 % 60, ms % 1000)
}

fn sylt_to_elrc(content: Vec<(u32, String)>) -> String {
    let mut lyrics = String::new();
    let mut at_line_start = true;
    for (ms, text) in content {
        for fragment in text.split_inclusive('\n') {
            let body = fragment.trim_end_matches(['\n', '\r']);
            if !body.trim().is_empty() {
                let stamp = lrc_time(ms);
                if at_line_start {
                    lyrics.push_str(&format!("[{stamp}]"));
                    at_line_start = false;
                }
                lyrics.push_str(&format!("<{stamp}>{body}"));
            }
            if !at_line_start && fragment.ends_with('\n') {
                lyrics.push('\n');
                at_line_start = true;
            }
        }
    }
    lyrics
}

#[cfg(test)]
mod tests {
    use std::{fs, io::Write as _};

    use lofty::{
        TextEncoding,
        config::WriteOptions,
        id3::v2::{BinaryFrame, Frame, FrameId, UnsynchronizedTextFrame},
        tag::TagExt,
    };

    use super::*;

    #[test]
    fn plain_text_is_estimated_but_lrc_line_starts_are_kept() {
        let plain = import_text("Paper lantern\nBlue window", 6000).unwrap();
        assert!(plain.estimated);
        assert_eq!(starts(&plain), [0, 3000]);

        let timed = import_text("[00:01.230]Paper lantern\n[00:04.560]Blue window", 6000).unwrap();
        assert!(!timed.estimated);
        assert_eq!(starts(&timed), [1230, 4560]);
    }

    #[test]
    fn embedded_sylt_precedes_uslt() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("lantern.wav");
        let mut file = fs::File::create(&path).unwrap();
        // One second of 8-bit PCM silence. The fixture itself is generated by the test.
        file.write_all(b"RIFF\x64\x1f\0\0WAVEfmt \x10\0\0\0\x01\0\x01\0\x40\x1f\0\0\x40\x1f\0\0\x01\0\x08\0data\x40\x1f\0\0").unwrap();
        file.write_all(&[128; 8000]).unwrap();
        drop(file);

        let mut tag = Id3v2Tag::default();
        tag.set_title("Paper Lantern".into());
        tag.set_artist("Test Artist".into());
        tag.insert(Frame::UnsynchronizedText(UnsynchronizedTextFrame::new(
            TextEncoding::UTF8,
            *b"eng",
            String::new(),
            "Blue window",
        )));
        let sync = SynchronizedTextFrame::new(
            TextEncoding::UTF8,
            *b"eng",
            TimestampFormat::MS,
            SyncTextContentType::Lyrics,
            None,
            vec![
                (125, "Paper ".into()),
                (250, "lantern".into()),
                (500, "\nTurns".into()),
            ],
        );
        tag.insert(Frame::Binary(BinaryFrame::new(
            FrameId::new("SYLT").unwrap(),
            sync.as_bytes(WriteOptions::default()).unwrap(),
        )));
        tag.save_to_path(&path, WriteOptions::default()).unwrap();

        let (song, lyrics) = Song::open(path).unwrap();
        assert_eq!(song.title, "Paper Lantern");
        assert_eq!(song.artist, "Test Artist");
        let lyrics = lyrics.unwrap();
        assert!(!lyrics.estimated);
        assert_eq!(starts(&lyrics), [125, 500]);
        let line = lyrics
            .document
            .entries
            .iter()
            .find_map(|entry| match entry {
                Entry::Timed(line) => Some(line),
                _ => None,
            })
            .unwrap();
        assert_eq!(line.words()[1].start.ms, 250);
    }

    fn starts(lyrics: &ImportedLyrics) -> Vec<Millis> {
        lyrics
            .document
            .entries
            .iter()
            .filter_map(|entry| match entry {
                Entry::Timed(line) => Some(line.start),
                _ => None,
            })
            .collect()
    }
}
