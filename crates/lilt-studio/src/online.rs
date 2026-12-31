use std::time::Duration;

use serde::Deserialize;

const SEARCH_URL: &str = "https://lrclib.net/api/search";

pub(crate) struct LyricMatch {
    pub(crate) title: String,
    pub(crate) artist: String,
    pub(crate) album: String,
    pub(crate) duration_seconds: Option<f64>,
    pub(crate) lyrics: String,
    pub(crate) synced: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct SearchResult {
    track_name: String,
    artist_name: String,
    album_name: Option<String>,
    duration: Option<f64>,
    plain_lyrics: Option<String>,
    synced_lyrics: Option<String>,
}

impl SearchResult {
    fn into_match(self) -> Option<LyricMatch> {
        let synced_lyrics = self.synced_lyrics.filter(|text| !text.trim().is_empty());
        let synced = synced_lyrics.is_some();
        let lyrics =
            synced_lyrics.or_else(|| self.plain_lyrics.filter(|text| !text.trim().is_empty()))?;

        Some(LyricMatch {
            title: self.track_name,
            artist: self.artist_name,
            album: self.album_name.unwrap_or_default(),
            duration_seconds: self.duration,
            lyrics,
            synced,
        })
    }
}

/// Looks up lyrics using track metadata. Call this from a background worker.
pub(crate) fn search(title: &str, artist: &str) -> Result<Vec<LyricMatch>, String> {
    search_at(SEARCH_URL, title, artist)
}

fn search_at(endpoint: &str, title: &str, artist: &str) -> Result<Vec<LyricMatch>, String> {
    let title = title.trim();
    let artist = artist.trim();
    if title.is_empty() {
        return Err("Gib einen Titel ein, um nach Songtexten zu suchen.".into());
    }

    let agent: ureq::Agent = ureq::Agent::config_builder()
        .timeout_global(Some(Duration::from_secs(10)))
        .build()
        .into();
    let mut request = agent
        .get(endpoint)
        .header(
            "User-Agent",
            concat!("LILT Studio/", env!("CARGO_PKG_VERSION")),
        )
        .query("track_name", title);
    if !artist.is_empty() {
        request = request.query("artist_name", artist);
    }

    let results: Vec<SearchResult> = request
        .call()
        .map_err(|error| format!("Suche bei LRCLIB fehlgeschlagen ({error})."))?
        .body_mut()
        .read_json()
        .map_err(|error| {
            format!("Die Antwort von LRCLIB konnte nicht gelesen werden ({error}).")
        })?;

    Ok(results
        .into_iter()
        .filter_map(SearchResult::into_match)
        .collect())
}

#[cfg(test)]
mod tests {
    use std::io::{BufRead, BufReader, Write};
    use std::net::TcpListener;

    use super::*;

    #[test]
    fn lookup_sends_encoded_metadata_and_returns_usable_lyrics() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let endpoint = format!("http://{}/api/search", listener.local_addr().unwrap());
        let server = std::thread::spawn(move || {
            let (mut client, _) = listener.accept().unwrap();
            client
                .set_read_timeout(Some(Duration::from_secs(5)))
                .unwrap();
            let mut reader = BufReader::new(&mut client);
            let mut request_line = String::new();
            reader.read_line(&mut request_line).unwrap();
            loop {
                let mut header = String::new();
                if reader.read_line(&mut header).unwrap() == 0 || header == "\r\n" {
                    break;
                }
            }

            let body = r#"[
                {"trackName":"A&B","artistName":"Z",
                 "albumName":"Album","duration":120.5,
                 "plainLyrics":"Line","syncedLyrics":"[00:02.00]Line"},
                {"trackName":"A&B (live)","artistName":"Z",
                 "plainLyrics":"Another line","syncedLyrics":" "},
                {"trackName":"A&B (instrumental)","artistName":"Z",
                 "plainLyrics":null,"syncedLyrics":null}
            ]"#;
            write!(
                client,
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{body}",
                body.len()
            )
            .unwrap();
            assert_eq!(
                request_line,
                "GET /api/search?track_name=A%26B&artist_name=Z HTTP/1.1\r\n"
            );
        });

        let results = search_at(&endpoint, " A&B ", "Z").unwrap();
        server.join().unwrap();
        assert_eq!(results.len(), 2);
        assert_eq!(results[0].title, "A&B");
        assert_eq!(results[0].artist, "Z");
        assert_eq!(results[0].album, "Album");
        assert_eq!(results[0].duration_seconds, Some(120.5));
        assert_eq!(results[0].lyrics, "[00:02.00]Line");
        assert!(results[0].synced);
        assert_eq!(results[1].lyrics, "Another line");
        assert!(!results[1].synced);
    }
}
