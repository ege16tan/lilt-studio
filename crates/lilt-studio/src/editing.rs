use std::path::Path;

use crate::song::{ImportedLyrics, import_text, inject_metadata, read_lyrics};
use lilt_core::Document;

#[derive(Debug, PartialEq, Eq)]
pub enum LyricsKind {
    Elrc,
    Lrc,
}

pub struct LyricsMetadata<'a> {
    pub title: Option<&'a str>,
    pub artist: Option<&'a str>,
    pub album: Option<&'a str>,
}

pub fn detect(text: &str, path: &Path) -> LyricsKind {
    if contains_word_timestamps(text) {
        return LyricsKind::Elrc;
    }
    match path.extension().and_then(|extension| extension.to_str()) {
        Some("elrc") => LyricsKind::Elrc,
        _ => LyricsKind::Lrc,
    }
}

pub fn load(
    path: &Path,
    duration: u32,
    metadata: Option<&LyricsMetadata<'_>>,
) -> Result<ImportedLyrics, String> {
    let text = read_lyrics(path).map_err(|error| error.to_string())?;
    let kind = detect(&text, path);
    let mut lyrics = match kind {
        LyricsKind::Elrc => ImportedLyrics {
            document: Document::parse(&text).map_err(|error| error.to_string())?,
            estimated: false,
        },
        LyricsKind::Lrc => import_text(&text, duration).map_err(|error| error.to_string())?,
    };
    if let Some(metadata) = metadata {
        lyrics.document = inject_metadata(
            &text,
            lyrics.document,
            metadata.title.unwrap_or_default(),
            metadata.artist.unwrap_or_default(),
            metadata.album.unwrap_or_default(),
        )
        .map_err(|error| error.to_string())?;
    }
    if lyrics.document.entries.is_empty() {
        return Err("Der Liedtext ist leer.".into());
    }
    Ok(lyrics)
}

fn contains_word_timestamps(text: &str) -> bool {
    let mut start = 0;
    while let Some(position) = text[start..].find('<') {
        let absolute = start + position;
        let inner = &text[absolute + 1..];
        let end = inner.find('>').unwrap_or(inner.len());
        if is_word_timestamp(&inner[..end]) {
            return true;
        }
        start = absolute + 1;
    }
    false
}

fn is_word_timestamp(candidate: &str) -> bool {
    let candidate = candidate.trim();
    if candidate.is_empty() {
        return false;
    }
    let Some((minutes, rest)) = candidate.split_once(':') else {
        return false;
    };
    let (seconds, fraction) = rest.split_once('.').unwrap_or((rest, ""));
    !(minutes.is_empty() || seconds.is_empty() || fraction.is_empty())
        && [minutes, seconds, fraction]
            .iter()
            .all(|part| part.bytes().all(|byte| byte.is_ascii_digit()))
        && fraction.len() <= 3
}

#[cfg(test)]
mod tests {
    use std::{fs, path::Path};

    use lilt_core::{Document, Entry, Source};

    use super::*;

    #[test]
    fn elrc_word_times_are_preserved_and_round_trip() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("song.elrc");
        fs::write(&path, "[00:02.045]<00:02.045>Eins<00:02.980>\n").unwrap();

        let lyrics = load(&path, 0, None).unwrap();
        assert!(!lyrics.estimated);
        assert_eq!(
            detect(&fs::read_to_string(&path).unwrap(), &path),
            LyricsKind::Elrc
        );

        let Entry::Timed(line) = &lyrics.document.entries[0] else {
            panic!("expected lyric line");
        };
        assert_eq!(
            (line.words()[0].start.ms, line.words()[0].end.ms),
            (2045, 2980)
        );
        assert_eq!(line.words()[0].start.source, Source::Original);
        assert_eq!(line.words()[0].end.source, Source::Original);

        let exported = lyrics.document.to_elrc();
        let reopened = Document::parse(&exported).unwrap();
        let Entry::Timed(line) = &reopened.entries[0] else {
            panic!("expected lyric line");
        };
        assert_eq!(
            (line.words()[0].start.ms, line.words()[0].end.ms),
            (2045, 2980)
        );
        assert_eq!(line.words()[0].start.source, Source::Original);
        assert_eq!(line.words()[0].end.source, Source::Original);
    }

    #[test]
    fn synced_lrc_keeps_line_starts_with_estimated_words() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("song.lrc");
        fs::write(&path, "[00:01.230]Paper lantern\n[00:04.560]Blue window\n").unwrap();

        let lyrics = load(&path, 6000, None).unwrap();
        assert!(!lyrics.estimated);
        assert_eq!(starts(&lyrics), [1230, 4560]);

        let Entry::Timed(line) = &lyrics.document.entries[0] else {
            panic!("expected lyric line");
        };
        assert_eq!(line.words()[0].start.source, Source::Estimated);
    }

    #[test]
    fn plain_text_lrc_gets_estimated_line_starts() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("song.lrc");
        fs::write(&path, "Paper lantern\nBlue window\n").unwrap();

        let lyrics = load(&path, 6000, None).unwrap();
        assert!(lyrics.estimated);
        assert_eq!(starts(&lyrics), [0, 3000]);
        for entry in &lyrics.document.entries {
            let Entry::Timed(line) = entry else { continue };
            for word in line.words() {
                assert_eq!(word.start.source, Source::Estimated);
                assert_eq!(word.end.source, Source::Estimated);
            }
        }
    }

    #[test]
    fn detect_uses_content_then_extension() {
        assert_eq!(
            detect(
                "[00:02.045]<00:02.045>Eins<00:02.980>\n",
                Path::new("song.lrc")
            ),
            LyricsKind::Elrc
        );
        assert_eq!(
            detect("[00:01.000]Hallo Welt\n", Path::new("song.elrc")),
            LyricsKind::Elrc
        );
        assert_eq!(
            detect("[00:01.000]Hallo Welt\n", Path::new("song.lrc")),
            LyricsKind::Lrc
        );
        assert_eq!(
            detect("Hallo Welt\n", Path::new("song.txt")),
            LyricsKind::Lrc
        );
    }

    #[test]
    fn metadata_is_injected_without_duplicates() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("song.lrc");
        fs::write(&path, "[ti:Existing]\n[00:01.000]Hallo Welt\n").unwrap();

        let metadata = LyricsMetadata {
            title: Some("Neu"),
            artist: Some("Künstler"),
            album: Some("Album"),
        };
        let lyrics = load(&path, 6000, Some(&metadata)).unwrap();
        let ti_entries: Vec<_> = lyrics
            .document
            .entries
            .iter()
            .filter(|entry| matches!(entry, Entry::Raw(raw) if raw.starts_with("[ti:")))
            .collect();
        assert_eq!(ti_entries.len(), 1);
        assert_eq!(ti_entries[0], &Entry::Raw("[ti:Existing]".to_owned()));

        let path = directory.path().join("plain.lrc");
        fs::write(&path, "[00:01.000]Hallo Welt\n").unwrap();
        let lyrics = load(&path, 6000, Some(&metadata)).unwrap();
        let raw: Vec<_> = lyrics
            .document
            .entries
            .iter()
            .filter_map(|entry| match entry {
                Entry::Raw(raw) => Some(raw.as_str()),
                _ => None,
            })
            .collect();
        assert_eq!(raw, &["[ti:Neu]", "[ar:Künstler]", "[al:Album]"]);
    }

    #[test]
    fn utf16_bom_elrc_is_read() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("song.elrc");
        let text = "[00:02.045]<00:02.045>Eins<00:02.980>\n";
        let mut bytes = Vec::from([0xff, 0xfe]);
        for unit in text.encode_utf16() {
            bytes.extend_from_slice(&unit.to_le_bytes());
        }
        fs::write(&path, bytes).unwrap();

        let lyrics = load(&path, 0, None).unwrap();
        assert!(!lyrics.estimated);
        let Entry::Timed(line) = &lyrics.document.entries[0] else {
            panic!("expected lyric line");
        };
        assert_eq!(
            (line.words()[0].start.ms, line.words()[0].end.ms),
            (2045, 2980)
        );
    }

    #[test]
    fn empty_input_is_rejected() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("empty.elrc");
        fs::write(&path, "").unwrap();

        let error = load(&path, 0, None).unwrap_err();
        assert!(!error.is_empty());
    }

    #[test]
    fn unparseable_input_is_rejected() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("song.elrc");
        fs::write(&path, "[00:03.000]<00:02.000>Wind<00:02.500>\n").unwrap();

        let error = load(&path, 0, None).unwrap_err();
        assert!(!error.is_empty());
    }

    fn starts(lyrics: &ImportedLyrics) -> Vec<u32> {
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
