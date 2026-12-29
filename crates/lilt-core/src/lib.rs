use std::fmt::{self, Write};

pub type Millis = u32;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Source {
    Original,
    Estimated,
    Edited,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Time {
    pub ms: Millis,
    pub source: Source,
}

#[derive(Debug, PartialEq, Eq)]
pub struct Word {
    pub text: String,
    pub start: Time,
    pub end: Time,
}

#[derive(Debug, PartialEq, Eq)]
pub struct Line {
    pub start: Millis,
    words: Vec<Word>,
}

impl Line {
    pub fn words(&self) -> &[Word] {
        &self.words
    }

    /// Keep adjacent words independent so an edit can leave a silence.
    pub fn set_word_times(&mut self, index: usize, start: Millis, end: Millis) -> bool {
        if index >= self.words.len()
            || start < self.start
            || end < start
            || index
                .checked_sub(1)
                .is_some_and(|i| self.words[i].end.ms > start)
            || self
                .words
                .get(index + 1)
                .is_some_and(|next| next.start.ms < end)
        {
            return false;
        }
        let word = &mut self.words[index];
        for (time, ms) in [(&mut word.start, start), (&mut word.end, end)] {
            if time.ms != ms {
                *time = Time {
                    ms,
                    source: Source::Edited,
                };
            }
        }
        true
    }
}

#[derive(Debug, PartialEq, Eq)]
pub enum Entry {
    Timed(Line),
    Raw(String),
}

#[derive(Debug, PartialEq, Eq)]
pub struct Document {
    pub entries: Vec<Entry>,
}

#[derive(Debug, PartialEq, Eq)]
pub struct ParseError {
    pub line: usize,
}

impl fmt::Display for ParseError {
    fn fmt(&self, out: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(
            out,
            "Invalid lyric timestamp or order on line {}",
            self.line
        )
    }
}

impl std::error::Error for ParseError {}

fn timestamp(value: &str) -> Option<Millis> {
    let (minutes, rest) = value.split_once(':')?;
    let (seconds, fraction) = rest.split_once('.').unwrap_or((rest, ""));
    if minutes.is_empty()
        || seconds.is_empty()
        || ![minutes, seconds, fraction]
            .iter()
            .all(|part| part.bytes().all(|b| b.is_ascii_digit()))
        || fraction.len() > 3
        || rest.ends_with('.')
    {
        return None;
    }
    let seconds: Millis = seconds.parse().ok()?;
    if seconds >= 60 {
        return None;
    }
    let fraction_ms =
        fraction.parse::<Millis>().unwrap_or(0) * 10u32.pow(3 - fraction.len() as u32);
    minutes
        .parse::<Millis>()
        .ok()?
        .checked_mul(60_000)?
        .checked_add(seconds * 1000 + fraction_ms)
}

fn tag(input: &str, open: char, close: char) -> Option<(&str, &str)> {
    input.strip_prefix(open)?.split_once(close)
}

fn timed_line(start: Millis, body: &str, limit: Millis) -> Option<Line> {
    let original = |ms| Time {
        ms,
        source: Source::Original,
    };
    let estimated = |ms| Time {
        ms,
        source: Source::Estimated,
    };
    let mut words = Vec::new();
    if body.contains('<') {
        let first = body.find('<')?;
        let mut pending_start = start;
        if !body[..first].trim().is_empty() {
            words.push(Word {
                text: body[..first].to_owned(),
                start: original(start),
                end: estimated(start),
            });
        }
        let mut rest = &body[first..];
        while !rest.is_empty() {
            let (time, tail) = tag(rest, '<', '>')?;
            let time = timestamp(time)?;
            if time < pending_start {
                return None;
            }
            let (text, next) = tail.split_at(tail.find('<').unwrap_or(tail.len()));
            if let Some(word) = words
                .last_mut()
                .filter(|w| w.end.source == Source::Estimated)
            {
                word.end = if text.trim().is_empty() {
                    original(time)
                } else {
                    estimated(time)
                };
                if text.trim().is_empty() {
                    word.text.push_str(text);
                }
            }
            if !text.trim().is_empty() {
                words.push(Word {
                    text: text.to_owned(),
                    start: original(time),
                    end: estimated(time),
                });
            }
            pending_start = time;
            rest = next;
        }
        if let Some(word) = words
            .last_mut()
            .filter(|w| w.end.source == Source::Estimated)
        {
            word.end = estimated(limit.max(word.start.ms));
        }
    } else {
        let mut offset = 0;
        let tokens: Vec<_> = body.split_inclusive(char::is_whitespace).fold(
            Vec::<String>::new(),
            |mut tokens, part| {
                if part.trim().is_empty() && !tokens.is_empty() {
                    tokens.last_mut().unwrap().push_str(part);
                } else if !part.trim().is_empty() {
                    tokens.push(part.to_owned());
                }
                tokens
            },
        );
        let total: u64 = tokens
            .iter()
            .map(|word| word.trim().chars().count() as u64)
            .sum();
        let boundary = |weight: u64| {
            let duration = u64::from(limit - start);
            if weight == total {
                return limit;
            }
            start + ((duration * weight / total + 5) / 10 * 10).min(duration) as Millis
        };
        for text in tokens {
            let from = boundary(offset);
            offset += text.trim().chars().count() as u64;
            words.push(Word {
                text,
                start: estimated(from),
                end: estimated(boundary(offset)),
            });
        }
    }
    Some(Line { start, words })
}

impl Document {
    /// Preserves metadata, blank lines, and untimed text in source order.
    pub fn parse(input: &str) -> Result<Self, ParseError> {
        let input = input.strip_prefix('\u{feff}').unwrap_or(input);
        let mut rows = Vec::new();
        let mut starts = Vec::new();
        for (index, row) in input.split_terminator('\n').enumerate() {
            let row = row.strip_suffix('\r').unwrap_or(row);
            let mut body = row;
            let mut times = Vec::new();
            while let Some((value, tail)) = tag(body, '[', ']') {
                if !value.starts_with(|c: char| c.is_ascii_digit()) {
                    break;
                }
                let time = timestamp(value).ok_or(ParseError { line: index + 1 })?;
                times.push(time);
                body = tail;
            }
            if times.is_empty() {
                rows.push((index, None, row));
            } else {
                for time in times {
                    starts.push(time);
                    rows.push((index, Some(time), body));
                }
            }
        }
        starts.sort_unstable();
        let entries = rows
            .into_iter()
            .map(|(index, start, body)| {
                let Some(start) = start else {
                    return Ok(Entry::Raw(body.to_owned()));
                };
                let next = starts
                    .get(starts.partition_point(|&time| time <= start))
                    .copied();
                let limit = next.unwrap_or_else(|| start.saturating_add(2000));
                timed_line(start, body, limit)
                    .map(Entry::Timed)
                    .ok_or(ParseError { line: index + 1 })
            })
            .collect::<Result<_, _>>()?;
        Ok(Self { entries })
    }

    pub fn to_elrc(&self) -> String {
        let mut output = String::new();
        for entry in &self.entries {
            match entry {
                Entry::Raw(raw) => output.push_str(raw),
                Entry::Timed(line) => {
                    write!(output, "[{}]", format_time(line.start)).unwrap();
                    for (i, word) in line.words.iter().enumerate() {
                        write!(output, "<{}>{}", format_time(word.start.ms), word.text).unwrap();
                        if line
                            .words
                            .get(i + 1)
                            .is_none_or(|next| next.start.ms != word.end.ms)
                        {
                            write!(output, "<{}>", format_time(word.end.ms)).unwrap();
                        }
                    }
                }
            }
            output.push('\n');
        }
        output
    }
}

fn format_time(ms: Millis) -> String {
    let minutes = ms / 60_000;
    let seconds = ms / 1000 % 60;
    let fraction = ms % 1000;
    if fraction % 10 == 0 {
        format!("{minutes:02}:{seconds:02}.{:02}", fraction / 10)
    } else {
        format!("{minutes:02}:{seconds:02}.{fraction:03}")
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn imports_edits_and_reopens_a_gap() {
        let mut doc = Document::parse(
            "[ti:Probe]\n[00:02.00]Wind im Nu\n\n[00:06.00]<00:06.00>Weiter<00:07.00>\n",
        )
        .unwrap();
        let Entry::Timed(line) = &mut doc.entries[1] else {
            panic!("expected lyric line")
        };
        assert_eq!(line.words()[0].end.ms, 4000);
        assert!(line.set_word_times(0, 2000, 3505));
        assert_eq!(line.words()[0].end.source, Source::Edited);
        assert!(!line.set_word_times(0, 2000, 4500));
        let exported = doc.to_elrc();
        assert!(exported.contains("<00:03.505><00:04.00>"));
        let reopened = Document::parse(&exported).unwrap();
        let Entry::Timed(line) = &reopened.entries[1] else {
            panic!("expected lyric line")
        };
        assert_eq!(
            line.words()[0].end,
            Time {
                ms: 3505,
                source: Source::Original
            }
        );
        assert_eq!(line.words()[1].start.ms, 4000);
        assert_eq!(reopened.to_elrc(), exported);
    }

    #[test]
    fn rejects_backward_and_overflowing_timestamps() {
        assert_eq!(
            Document::parse("[ti:Probe]\n[00:03]<00:02>Wind"),
            Err(ParseError { line: 2 })
        );
        assert_eq!(timestamp("999999999:12"), None);
    }
}
