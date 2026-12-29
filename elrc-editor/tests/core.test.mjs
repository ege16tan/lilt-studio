import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import core from '../src/core.js';

const here = dirname(fileURLToPath(import.meta.url));
const fixtures = join(here, '..', 'fixtures');

function checkLineInvariants(line) {
  const ws = line.words;
  assert.ok(ws.length > 0);
  assert.equal(ws[0].startMs, line.timeMs, 'first word starts at line time');
  for (let i = 0; i < ws.length; i++) {
    assert.ok(ws[i].endMs >= ws[i].startMs, 'end >= start');
    assert.ok(ws[i].startMs >= line.timeMs, 'inside window start');
    if (i > 0) {
      assert.equal(ws[i].startMs, ws[i - 1].endMs, 'contiguous');
      assert.ok(ws[i].startMs >= ws[i - 1].startMs, 'monotonic');
      assert.equal(ws[i].startMs % 10, 0, '10 ms aligned');
    }
  }
}

function checkInvariants(result) {
  assert.ok(result.lines.length > 0);
  for (const line of result.lines) checkLineInvariants(line);
  for (let i = 0; i < result.lines.length - 1; i++) {
    assert.equal(result.lines[i].words.at(-1).endMs, result.lines[i + 1].timeMs, 'last end = next line start');
  }
}

test('formatTime / parseTime', () => {
  assert.equal(core.formatTime(12400), '00:12.40');
  assert.equal(core.formatTime(12437), '00:12.44');
  assert.equal(core.formatTime(0), '00:00.00');
  assert.equal(core.formatTime(-50), '00:00.00');
  assert.equal(core.formatTime(6000000), '100:00.00');
  assert.equal(core.formatTime(5999999), '100:00.00');
  assert.equal(core.formatTime(61010), '01:01.01');
  assert.equal(core.parseTime('00:12.40'), 12400);
  assert.equal(core.parseTime('12:03'), 723000);
  assert.equal(core.parseTime('00:12.437'), 12437);
  assert.equal(core.parseTime('01:02:03.50'), 3723500);
  assert.equal(core.parseTime('00:99.00'), null);
  assert.equal(core.parseTime('abc'), null);
  assert.equal(core.parseTime(''), null);
});

test('parse: meta, multi-timestamp, untimed, blank, CRLF', () => {
  const src = [
    '[ar:Test]',
    '[ti:Lied]',
    '[offset:+500]',
    '',
    '[00:01.00][00:10.00]Refrain Zeile',
    '[00:05.00]   Zweite   Zeile  ',
    'Ohne Zeit',
    '  ',
    '[00:07.00]'
  ].join('\r\n');
  const doc = core.parse(src);
  assert.deepEqual(doc.meta.map(m => m.raw), ['[ar:Test]', '[ti:Lied]', '[offset:+500]']);
  assert.equal(doc.meta[2].key, 'offset');
  const lyrics = doc.entries.filter(e => e.type === 'lyric');
  assert.equal(lyrics.length, 4);
  assert.deepEqual(lyrics.map(e => e.timeMs), [1000, 10000, 5000, 7000]);
  assert.equal(lyrics[0].text, 'Refrain Zeile');
  assert.equal(lyrics[1].text, 'Refrain Zeile');
  assert.equal(lyrics[2].text, 'Zweite Zeile');
  assert.equal(lyrics[3].text, '');
  const untimed = doc.entries.filter(e => e.type === 'untimed');
  assert.equal(untimed.length, 1);
  assert.equal(untimed[0].text, 'Ohne Zeit');
  // entries are NOT meta
  assert.ok(!doc.entries.some(e => e.type === 'meta'));
  // warnings for untimed and empty stamp
  assert.ok(doc.warnings.some(w => w.includes('ohne Zeitstempel')));
  assert.ok(doc.warnings.some(w => w.includes('ohne Text')));
  // ids unique
  const ids = doc.entries.map(e => e.id);
  assert.equal(new Set(ids).size, ids.length);
});

test('parse: empty input', () => {
  const doc = core.parse('   \n\n');
  assert.equal(doc.entries.length, 0);
  assert.ok(doc.warnings.length > 0);
  const r = core.interpolate(doc);
  assert.equal(r.ok, false);
  assert.deepEqual(r.errors, ['Keine Zeilen mit Zeitstempel gefunden.']);
  assert.equal(r.lines.length, 0);
});

test('applyPlainLyrics: replaces text, keeps times and meta, does not mutate', () => {
  const doc = core.parse('[ti:X]\n[00:01.00]LRC eins\n[00:05.00]LRC zwei\n[00:09.00]LRC drei\n');
  const plain = 'Neuer Text eins\n\nNeuer Text zwei\n';
  const out = core.applyPlainLyrics(doc, plain);
  const lyr = out.entries.filter(e => e.type === 'lyric');
  assert.deepEqual(lyr.map(e => e.text), ['Neuer Text eins', 'Neuer Text zwei', 'LRC drei']);
  assert.deepEqual(lyr.map(e => e.timeMs), [1000, 5000, 9000]);
  assert.ok(out.warnings.some(w => w.includes('Songtext hat 2 Zeilen')));
  // original untouched
  assert.equal(doc.entries.find(e => e.type === 'lyric').text, 'LRC eins');
  // identical counts, no mismatch warning
  const out2 = core.applyPlainLyrics(doc, 'A\nB\nC\n');
  assert.ok(!out2.warnings.some(w => w.includes('Songtext hat')));
  // empty plain text -> unchanged
  const out3 = core.applyPlainLyrics(doc, '   ');
  assert.deepEqual(out3.entries.map(e => e.text), doc.entries.map(e => e.text));
  // untimed entry is ignored in pairing and triggers warning
  const docU = core.parse('[00:01.00]LRC eins\nohne zeit\n[00:05.00]LRC zwei\n');
  const outU = core.applyPlainLyrics(docU, 'Neu eins\nNeu zwei\n');
  assert.deepEqual(outU.entries.filter(e => e.type === 'lyric').map(e => e.text), ['Neu eins', 'Neu zwei']);
  assert.ok(outU.warnings.some(w => w.includes('ohne Zeitstempel im Songtext-Abgleich ignoriert')));
});

test('splitWords: word and syllable mode reconstruct text exactly', () => {
  const samples = [
    'Hello world again',
    'Die Lichter ziehen vorbei im Dunkeln',
    'Halt mich fest, wir sind noch nicht am Ende',
    'Straßenbahnhaltestelle Häuser Bäume schön',
    'Computer Wissenschaft Fußball',
    'Supercalifragilisticexpialidocious',
    'a I ok',
    '„Zitat“, (Klammer) Ende!'
  ];
  for (const s of samples) {
    assert.equal(core.splitWords(s, 'word').map(t => t.text).join(' '), s);
    const syl = core.splitWords(s, 'syllable');
    assert.equal(syl.map(t => t.text).join(' ').replace(/ /g, ''), s.replace(/ /g, ''), 'syllables lose no chars: ' + s);
    const words = s.split(' ');
    let pos = 0;
    for (const w of words) {
      const parts = core.splitWords(w, 'syllable');
      assert.equal(parts.map(p => p.text).join(''), w, 'syllables of ' + w + ' join exactly');
      assert.ok(parts.length <= 4, 'max 4 syllables in ' + w);
      assert.ok(parts.length >= 1);
      // tokens appear in order: syllable group is a prefix of the token list at pos
      assert.deepEqual(syl.slice(pos, pos + parts.length).map(t => t.text), parts.map(p => p.text));
      pos += parts.length;
    }
    assert.equal(pos, syl.length);
  }
  assert.deepEqual(core.splitWords('  Hallo   Welt ', 'word').map(t => t.text), ['Hallo', 'Welt']);
  assert.deepEqual(core.splitWords('', 'word'), []);
  const h = core.splitWords('Hallo', 'syllable');
  assert.equal(h.length, 2);
  assert.ok(h.every(t => t.isSyllable));
});

test('interpolate word mode: invariants and proportional weights', () => {
  const doc = core.parse('[ar:A]\n[00:10.00]Die Lichter ziehen vorbei\n[00:14.50]Wir fahren ohne Ziel\n[00:18.00]Fertig');
  const r = core.interpolate(doc, { mode: 'word' });
  assert.equal(r.ok, true);
  assert.equal(r.lines.length, 3);
  assert.equal(r.lines[1].index, 2);
  checkInvariants(r);
  // first word original, others interpolated
  assert.equal(r.lines[0].words[0].source, 'original');
  assert.ok(r.lines[0].words.slice(1).every(w => w.source === 'interpolated'));
  // all words kept
  assert.equal(r.lines[0].words.map(w => w.text).join(' '), 'Die Lichter ziehen vorbei');
  // last line estimated: 18.00 + clamp(6*75=450 -> 2500) = 20.50
  assert.equal(r.lines[2].timeMs, 18000);
  assert.equal(r.lines[2].words.at(-1).endMs, 20500);
  assert.ok(r.warnings.some(w => w.lineId === r.lines[2].id && w.reason.includes('Letzte Zeile')));
  // stats
  assert.equal(r.stats.lines, 3);
  assert.equal(r.stats.words, r.lines.reduce((a, l) => a + l.words.length, 0));
  assert.equal(r.stats.original, 3);
  assert.equal(r.stats.interpolated, r.stats.words - 3);
  assert.ok(r.warnings.length <= 40);
  // longer words get more time than short ones in a fair comparison
  const doc2 = core.parse('[00:00.00]a bbbb\n[00:04.00]x');
  const r2 = core.interpolate(doc2, { mode: 'word' });
  assert.ok(r2.lines[0].words[1].endMs - r2.lines[0].words[1].startMs > 1000);
  // multiple timestamps on one line -> separate lines
  const doc3 = core.parse('[00:01.00][00:20.00]Refrain\n[00:05.00]Mitte');
  const r3 = core.interpolate(doc3);
  assert.deepEqual(r3.lines.map(l => l.timeMs), [1000, 20000, 5000]);
  assert.equal(r3.lines[0].words.at(-1).endMs, 20000);
  assert.equal(r3.lines[1].words.at(-1).endMs, 22000); // bad window fallback
  assert.equal(r3.lines[2].words.at(-1).endMs, 5000 + 2500);
  r3.lines.forEach(checkLineInvariants);
});

test('interpolate: bad order window fallback, untimed and meta ignored', () => {
  const doc = core.parse('[ti:T]\n[00:05.00]Erste\n[00:03.00]Zweite\n[00:06.00]Dritte');
  const r = core.interpolate(doc);
  assert.equal(r.lines.length, 3);
  assert.equal(r.lines[0].words.at(-1).endMs, 7000);
  assert.ok(r.warnings.some(w => w.reason.includes('Zeitfenster ungültig')));
  r.lines.forEach(checkLineInvariants);
  // 'Erste' 05.00 -> window 2 s fallback -> ends 07.00
  assert.equal(r.lines[1].words.at(-1).endMs, 6000);
  assert.equal(r.lines[2].words.at(-1).endMs, 8500);
});

test('syllable mode keeps text and distributes over syllables', () => {
  const doc = core.parse('[00:10.00]Hallo schöne Welt\n[00:13.00]Ende');
  const r = core.interpolate(doc, { mode: 'syllable' });
  checkInvariants(r);
  assert.equal(r.lines[0].words.map(w => w.text).join(' ').replace(/ /g, ''), 'HalloschöneWelt');
  assert.ok(r.lines[0].words.length > 3);
  assert.equal(r.lines[0].words.at(-1).endMs, 13000);
});

test('toElrc / renderLine: exact example format', () => {
  const result = {
    lines: [{
      timeMs: 12000,
      words: [
        { text: 'Hello', startMs: 12000, endMs: 12400, source: 'original' },
        { text: 'world', startMs: 12400, endMs: 13100, source: 'interpolated' },
        { text: 'again', startMs: 13100, endMs: 14200, source: 'interpolated' }
      ]
    }]
  };
  const expected = '[00:12.00]<00:12.00>Hello <00:12.40>world <00:13.10>again<00:14.20>';
  assert.equal(core.renderLine(result.lines[0]), expected);
  assert.equal(core.toElrc(result), expected);
  assert.equal(core.toElrc(result, ['[ar:Künstler]', '[ti:Titel]']), '[ar:Künstler]\n[ti:Titel]\n' + expected);
  const doc = core.parse('[ti:Titel]\n[ar:Künstler]');
  assert.equal(core.toElrc(result, doc), '[ti:Titel]\n[ar:Künstler]\n' + expected);
});

test('toElrc: no empty lines, meta first, round trip parses again', () => {
  const lrc = readFileSync(join(fixtures, 'sample.lrc'), 'utf8');
  const doc = core.parse(lrc);
  const r = core.interpolate(doc, { mode: 'word' });
  const elrc = core.toElrc(r, doc);
  assert.ok(!/\n\s*\n/.test(elrc), 'no blank lines');
  assert.ok(!elrc.endsWith('\n'));
  assert.ok(!/[ \t]+\n/.test(elrc), 'no trailing spaces');
  for (const line of elrc.split('\n')) assert.ok(line.length > 0);
  const lines = elrc.split('\n');
  assert.equal(lines[0], '[ar:Demo Band]');
  assert.equal(lines[2], '[al:ELRC Studio Demo]');
  const last = lines.at(-1);
  assert.match(last, /^\[00:50\.30\](<\d\d:\d\d\.\d\d>[^<]+ ?)+<\d\d:\d\d\.\d\d>$/);
  assert.ok(!last.endsWith(' <'), 'no trailing space');
  assert.ok(last.endsWith('>') && last[last.length - 6] !== ' ', 'last end tag directly attached');
  // every line text starts with timestamp then word tag directly
  for (const l of lines.slice(3)) assert.match(l, /^\[\d\d:\d\d\.\d\d\]<\d\d:\d\d\.\d\d>\S/);
  // separators between words are exactly one space
  for (const l of lines.slice(3)) assert.ok(!/ {2,}/.test(l));
  // re-parse the ELRC: times should equal the original line starts
  const doc2 = core.parse(elrc);
  const lyr = doc2.entries.filter(e => e.type === 'lyric');
  const origLyr = doc.entries.filter(e => e.type === 'lyric');
  assert.deepEqual(lyr.map(e => e.timeMs), origLyr.map(e => e.timeMs));
  assert.equal(lyr[0].timeMs, 8200);
});

test('interpolate sample with plain lyrics from fixture', () => {
  const lrc = readFileSync(join(fixtures, 'sample.lrc'), 'utf8');
  const lyrics = readFileSync(join(fixtures, 'sample-lyrics.txt'), 'utf8');
  const doc = core.applyPlainLyrics(core.parse(lrc), lyrics);
  const r = core.interpolate(doc, { mode: 'word' });
  checkInvariants(r);
  assert.equal(r.lines.length, 10);
  const elrc = core.toElrc(r, doc);
  assert.ok(elrc.includes('<00:08.20>Die '));
  // makeSample equals fixtures
  const s = core.makeSample();
  assert.equal(s.lrc + '\n', lrc);
  assert.equal(s.lyrics + '\n', lyrics);
});

test('setWordTime: rules and invariants', () => {
  const doc = core.parse('[00:10.00]Hello world again\n[00:14.00]Ende');
  const r = core.interpolate(doc, { mode: 'word' });
  const line = r.lines[0];
  const [w0, w1, w2] = line.words;

  // first word start not editable
  let res = core.setWordTime(r, 1, 0, 'start', '00:10.50');
  assert.equal(res.ok, false);
  assert.ok(res.error.includes('nicht editierbar'));

  // invalid format
  res = core.setWordTime(r, 1, 1, 'start', 'abc');
  assert.equal(res.ok, false);
  assert.ok(res.error.includes('Ungültiges Zeitformat'));

  // set word1 start -> prev end follows, rounded to 10ms
  res = core.setWordTime(r, 1, 1, 'start', '00:11.00');
  assert.equal(res.ok, true);
  assert.equal(w1.startMs, 11000);
  assert.equal(w1.source, 'original');
  assert.equal(w0.endMs, 11000);
  checkInvariants(r);

  // set word1 end -> word2 start follows
  const newEnd = core.formatTime(w2.endMs - 200);
  res = core.setWordTime(r, 1, 1, 'end', newEnd);
  assert.equal(res.ok, true);
  assert.equal(w1.endMs, w2.startMs);
  checkInvariants(r);

  // end before start -> error
  res = core.setWordTime(r, 1, 1, 'end', core.formatTime(w1.startMs - 100));
  assert.equal(res.ok, false);

  // end after next word end -> error
  res = core.setWordTime(r, 1, 1, 'end', '00:14.10');
  assert.equal(res.ok, false);

  // moving start beyond own end pushes own end and next start
  res = core.setWordTime(r, 1, 1, 'start', '00:12.50');
  assert.equal(res.ok, true);
  assert.equal(w1.startMs, 12500);
  assert.equal(w1.endMs, 13800);
  assert.equal(w2.startMs, 13800);
  checkInvariants(r);

  // last word start beyond line end -> error
  res = core.setWordTime(r, 1, 2, 'start', '00:14.00');
  assert.equal(res.ok, false);

  // last word end cannot pass the next line start (line 2 starts at 14.00)
  res = core.setWordTime(r, 1, 2, 'end', '00:15.20');
  assert.equal(res.ok, false);
  assert.ok(res.error.includes('nächsten Zeile'));

  // shrinking the last word end works
  res = core.setWordTime(r, 1, 2, 'end', '00:13.90');
  assert.equal(res.ok, true);
  assert.equal(w2.endMs, 13900);
  assert.equal(w2.source, 'original');
  checkLineInvariants(line);

  // rendered output reflects edits
  const out = core.renderLine(line);
  assert.ok(out.startsWith('[00:10.00]<00:10.00>Hello <00:12.50>world '));
  assert.ok(out.endsWith('<00:13.90>'));

  // final line: last word end is free
  res = core.setWordTime(r, 2, 0, 'end', '00:15.20');
  assert.equal(res.ok, true);
  assert.equal(r.lines[1].words.at(-1).endMs, 15200);

  // stats stay consistent
  assert.equal(r.stats.words, 4);
  assert.equal(r.stats.original + r.stats.interpolated, r.stats.words);

  // line index out of range
  res = core.setWordTime(r, 9, 0, 'end', '00:20.00');
  assert.equal(res.ok, false);
});

test('interpolate: warnings for pause, elongation, fast run, long words', () => {
  const doc = core.parse('[00:00.00]Oh\n[00:06.00]Ein sehr langes zusammengesetztes Wort yeah\n[00:07.00]schnell schnell schnell schnell');
  const r = core.interpolate(doc, { mode: 'word' });
  assert.ok(r.warnings.some(w => w.reason.includes('Pause oder Dehnung')));
  assert.ok(r.warnings.some(w => w.reason.includes('Letzte Zeile') === false && w.reason.includes('Schneller Lauf')));
  assert.ok(r.warnings.some(w => w.reason.includes('Dehnung bei')));
  assert.ok(r.warnings.some(w => w.reason.includes('Lange Wörter')));
  // deduped
  const keys = r.warnings.map(w => w.lineId + '|' + w.reason);
  assert.equal(new Set(keys).size, keys.length);
});
