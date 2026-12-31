use std::{
    fs::File,
    io::BufReader,
    path::{Path, PathBuf},
    process::{Command, Stdio},
    sync::atomic::{AtomicBool, AtomicU64, Ordering},
    time::Duration,
};

use lilt_core::Millis;
use lofty::{file::AudioFile, probe};
use rodio::{
    Decoder, Player as RodioPlayer,
    decoder::DecoderError,
    source::Source,
    stream::{DeviceSinkBuilder, MixerDeviceSink},
};
pub const SKIP_MS: Millis = 1_000;

#[derive(Debug)]
pub enum PlaybackError {
    NoDevice,
    Io(String),
    UnsupportedFormat,
    CorruptFile,
    Other(String),
}

impl std::fmt::Display for PlaybackError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            PlaybackError::NoDevice => f.write_str("No audio output device is available."),
            PlaybackError::Io(message) => f.write_str(message),
            PlaybackError::UnsupportedFormat => f.write_str("The audio format is not supported."),
            PlaybackError::CorruptFile => {
                f.write_str("The audio file is corrupt or could not be decoded.")
            }
            PlaybackError::Other(message) => f.write_str(message),
        }
    }
}

impl std::error::Error for PlaybackError {}

impl From<DeviceSinkError> for PlaybackError {
    fn from(error: DeviceSinkError) -> Self {
        match error {
            DeviceSinkError::NoDevice => PlaybackError::NoDevice,
            error => PlaybackError::Other(error.to_string()),
        }
    }
}

impl From<DecoderError> for PlaybackError {
    fn from(error: DecoderError) -> Self {
        match error {
            DecoderError::IoError(message) => PlaybackError::Io(message),
            DecoderError::UnrecognizedFormat => PlaybackError::UnsupportedFormat,
            DecoderError::DecodeError(_)
            | DecoderError::LimitError(_)
            | DecoderError::ResetRequired
            | DecoderError::NoStreams => PlaybackError::CorruptFile,
        }
    }
}

type DeviceSinkError = rodio::stream::DeviceSinkError;

pub struct Player {
    _stream: MixerDeviceSink,
    player: RodioPlayer,
    path: Option<PathBuf>,
    duration_ms: AtomicU64,
    base_ms: AtomicU64,
    playing: AtomicBool,
    _converted_audio: Option<tempfile::TempDir>,
}

impl Player {
    pub fn open(path: &Path) -> Result<Self, PlaybackError> {
        let stream = DeviceSinkBuilder::open_default_sink()?;
        let player = RodioPlayer::connect_new(&stream.mixer());

        let (source_path, decoder, converted_audio) = match open_decoder(path) {
            Ok(decoder) => (path.to_path_buf(), decoder, None),
            Err(error @ (PlaybackError::UnsupportedFormat | PlaybackError::CorruptFile))
                if path
                    .extension()
                    .and_then(|ext| ext.to_str())
                    .is_some_and(|ext| {
                        ["m4a", "mp4"]
                            .iter()
                            .any(|format| ext.eq_ignore_ascii_case(format))
                    }) =>
            {
                let directory = convert_mp4(path, error)?;
                let wav = directory.path().join("audio.wav");
                let decoder = open_decoder(&wav)?;
                (wav, decoder, Some(directory))
            }
            Err(error) => return Err(error),
        };
        let decoded_duration = decoder.total_duration();
        player.pause();
        player.append(decoder);

        let duration_ms = decoded_duration
            .or_else(|| {
                probe::read_from_path(path)
                    .ok()
                    .map(|file| file.properties().duration())
            })
            .map(|duration| duration.as_millis().min(Millis::MAX.into()) as u64)
            .unwrap_or(0);

        Ok(Self {
            _stream: stream,
            player,
            path: Some(source_path),
            duration_ms: AtomicU64::new(duration_ms),
            base_ms: AtomicU64::new(0),
            playing: AtomicBool::new(false),
            _converted_audio: converted_audio,
        })
    }

    pub fn play(&self) {
        if self.player.empty() && self.seek(0).is_err() {
            return;
        }
        self.player.play();
        self.playing.store(true, Ordering::Relaxed);
    }

    pub fn pause(&self) {
        self.player.pause();
        self.playing.store(false, Ordering::Relaxed);
    }

    pub fn toggle(&self) {
        if self.is_playing() {
            self.pause();
        } else {
            self.play();
        }
    }

    pub fn stop(&self) {
        self.player.stop();
        self.playing.store(false, Ordering::Relaxed);
        self.base_ms.store(0, Ordering::Relaxed);
    }

    pub fn is_playing(&self) -> bool {
        self.playing.load(Ordering::Relaxed) && !self.player.is_paused() && !self.player.empty()
    }

    pub fn position_ms(&self) -> Millis {
        let duration = self.duration_ms();
        if self.player.empty() {
            return if self.playing.load(Ordering::Relaxed) && duration > 0 {
                duration
            } else {
                0
            };
        }
        let mut pos =
            self.base_ms.load(Ordering::Relaxed) + self.player.get_pos().as_millis() as u64;
        pos = pos.min(u32::MAX as u64);
        if duration > 0 {
            pos = pos.min(duration as u64);
        }
        pos as Millis
    }

    pub fn duration_ms(&self) -> Millis {
        self.duration_ms.load(Ordering::Relaxed) as Millis
    }

    pub fn rewind(&self) -> Result<(), PlaybackError> {
        self.seek(rewind_target(self.position_ms()))
    }

    pub fn forward(&self) -> Result<(), PlaybackError> {
        self.seek(forward_target(self.position_ms(), self.duration_ms()))
    }

    pub fn seek(&self, ms: Millis) -> Result<(), PlaybackError> {
        let path = self
            .path
            .as_deref()
            .ok_or(PlaybackError::Other("no audio file loaded".to_string()))?;
        let playing = self.is_playing();
        let target = seek_target(ms, self.duration_ms());

        let decoder = open_decoder(path)?;
        self.player.clear();
        let skipped = decoder.skip_duration(Duration::from_millis(target as u64));
        self.player.append(skipped);
        self.base_ms.store(target as u64, Ordering::Relaxed);
        self.playing.store(playing, Ordering::Relaxed);
        if playing {
            self.player.play();
        }
        Ok(())
    }
}

fn open_decoder(path: &Path) -> Result<Decoder<BufReader<File>>, PlaybackError> {
    let file = File::open(path).map_err(|error| PlaybackError::Io(error.to_string()))?;
    Ok(Decoder::new(BufReader::new(file))?)
}

fn convert_mp4(
    path: &Path,
    original_error: PlaybackError,
) -> Result<tempfile::TempDir, PlaybackError> {
    let directory = tempfile::tempdir().map_err(|error| PlaybackError::Io(error.to_string()))?;
    let mut ffmpeg = Command::new("ffmpeg");
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        ffmpeg.creation_flags(0x0800_0000); // CREATE_NO_WINDOW
    }
    let result = ffmpeg
        .args([
            "-nostdin",
            "-loglevel",
            "error",
            "-f",
            "mov",
            "-protocol_whitelist",
            "file",
            "-i",
        ])
        .arg(path)
        .args(["-map", "0:a:0", "-map_metadata", "-1", "-c:a", "pcm_s16le"])
        .arg(directory.path().join("audio.wav"))
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status();
    match result {
        Ok(status) if status.success() => Ok(directory),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Err(PlaybackError::Other(
            format!("{original_error} FFmpeg is required for this MP4 audio codec."),
        )),
        _ => Err(original_error),
    }
}

fn seek_target(ms: Millis, duration: Millis) -> Millis {
    if duration == 0 { ms } else { ms.min(duration) }
}

fn rewind_target(position: Millis) -> Millis {
    position.saturating_sub(SKIP_MS)
}

fn forward_target(position: Millis, duration: Millis) -> Millis {
    seek_target(position.saturating_add(SKIP_MS), duration)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn seek_target_clamps_at_duration() {
        assert_eq!(seek_target(0, 10_000), 0);
        assert_eq!(seek_target(500, 10_000), 500);
        assert_eq!(seek_target(15_000, 10_000), 10_000);
        assert_eq!(seek_target(5000, 0), 5000);
    }

    #[test]
    fn rewind_clamps_at_zero() {
        assert_eq!(rewind_target(0), 0);
        assert_eq!(rewind_target(500), 0);
        assert_eq!(rewind_target(1500), 500);
    }

    #[test]
    fn forward_clamps_at_duration() {
        assert_eq!(forward_target(9000, 10_000), 10_000);
        assert_eq!(forward_target(500, 10_000), 1500);
        assert_eq!(forward_target(9000, 0), 10_000);
    }

    #[test]
    #[ignore]
    fn generated_wav_playback_and_position() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("tone.wav");
        let sample_rate = 44100u32;
        let data_size = sample_rate * 2;
        let mut bytes = Vec::new();
        bytes.extend(b"RIFF");
        bytes.extend(&(36u32 + data_size).to_le_bytes());
        bytes.extend(b"WAVE");
        bytes.extend(b"fmt ");
        bytes.extend(&16u32.to_le_bytes());
        bytes.extend(&1u16.to_le_bytes());
        bytes.extend(&1u16.to_le_bytes());
        bytes.extend(&sample_rate.to_le_bytes());
        bytes.extend(&(sample_rate * 2).to_le_bytes());
        bytes.extend(&2u16.to_le_bytes());
        bytes.extend(&16u16.to_le_bytes());
        bytes.extend(b"data");
        bytes.extend(&data_size.to_le_bytes());
        bytes.extend(&vec![0u8; data_size as usize]);
        std::fs::write(&path, &bytes).unwrap();

        let player = Player::open(&path).unwrap();
        assert!(player.duration_ms() >= 900);
        assert!(!player.is_playing());
        player.play();
        assert!(player.is_playing());
        let first = player.position_ms();
        player.pause();
        let second = player.position_ms();
        assert!(second >= first);
        player.seek(500).unwrap();
        assert!(player.position_ms() >= 400);
        player.rewind().unwrap();
        assert!(player.position_ms() <= 500);
        player.forward().unwrap();
        player.stop();
        assert!(!player.is_playing());
        assert_eq!(player.position_ms(), 0);
    }
}
