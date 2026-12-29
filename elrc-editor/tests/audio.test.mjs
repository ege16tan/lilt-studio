import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const audio = require('../src/audio.js');

/* ---------- builders ---------- */

const enc8 = (s) => new TextEncoder().encode(s);
const enc16le = (s) => {
  const out = [0xff, 0xfe];
  for (let i = 0; i < s.length; i++) {
    const c = s.charCodeAt(i);
    out.push(c & 0xff, c >> 8);
  }
  return new Uint8Array(out);
};
const concat = (...parts) => {
  const total = parts.reduce((n, p) => n + p.length, 0);
  const out = new Uint8Array(total);
  let o = 0;
  for (const p of parts) { out.set(p, o); o += p.length; }
  return out;
};
const u32beBytes = (n) => new Uint8Array([(n >>> 24) & 0xff, (n >>> 16) & 0xff, (n >>> 8) & 0xff, n & 0xff]);
const u32leBytes = (n) => new Uint8Array([n & 0xff, (n >>> 8) & 0xff, (n >>> 16) & 0xff, (n >>> 24) & 0xff]);
const syncsafe = (n) => new Uint8Array([(n >>> 21) & 0x7f, (n >>> 14) & 0x7f, (n >>> 7) & 0x7f, n & 0x7f]);

function id3Frame(id, payload) {
  return concat(enc8(id), u32beBytes(payload.length), new Uint8Array([0, 0]), payload);
}
function id3v23(frames, opts = {}) {
  const body = concat(...frames);
  const header = concat(enc8('ID3'), new Uint8Array([3, 0, 0]), syncsafe(body.length));
  return concat(header, body, opts.padding ? new Uint8Array(opts.padding) : new Uint8Array(0));
}
function uslt(text, { lang = 'eng', desc = '', enc = 1 } = {}) {
  const encByte = new Uint8Array([enc]);
  const langB = enc8(lang);
  const d = enc === 1 ? enc16le(desc) : enc8(desc);
  const nul = enc === 1 ? new Uint8Array([0, 0]) : new Uint8Array([0]);
  const t = enc === 1 ? enc16le(text) : enc8(text);
  return concat(encByte, langB, d, nul, t);
}
function textFrame(id, text, enc = 3) {
  return id3Frame(id, concat(new Uint8Array([enc]), enc8(text)));
}
function txxxFrame(desc, value) {
  return id3Frame('TXXX', concat(new Uint8Array([3]), enc8(desc), new Uint8Array([0]), enc8(value)));
}

function atom(type, payload) {
  const typeBytes = typeof type === 'string' ? enc8(type) : type;
  return concat(u32beBytes(8 + payload.length), typeBytes, payload);
}
const COPY = new Uint8Array([0xa9]);

function mp4Data(typeFlag, text) {
  return atom('data', concat(u32beBytes(typeFlag), new Uint8Array([0, 0, 0, 0]), enc8(text)));
}
function mp4(buffer) {
  const nam = atom(concat(COPY, enc8('nam')), mp4Data(1, 'MP4 Titel'));
  const art = atom(concat(COPY, enc8('ART')), mp4Data(1, 'MP4 Artist'));
  const alb = atom(concat(COPY, enc8('alb')), mp4Data(1, 'MP4 Album'));
  const lyr = atom(concat(COPY, enc8('lyr')), mp4Data(1, '[00:01.00]Erste Zeile\n[00:04.00]Zweite Zeile'));
  const free = atom('----', concat(
    atom('mean', concat(new Uint8Array([0, 0, 0, 0]), enc8('com.apple.iTunes'))),
    atom('name', concat(new Uint8Array([0, 0, 0, 0]), enc8('LYRICS'))),
    mp4Data(1, 'Plain Lyrics aus freeform')
  ));
  const ilst = atom('ilst', concat(nam, art, alb, lyr, free));
  const meta = atom('meta', concat(new Uint8Array([0, 0, 0, 0]), ilst));
  const udta = atom('udta', meta);
  const moov = atom('moov', udta);
  return concat(atom('ftyp', enc8('M4A isom')), moov, new Uint8Array([0, 0, 0, 8, 0x6d, 0x64, 0x61, 0x74]));
}

function vorbisComment(fields) {
  const vendor = enc8('test vendor');
  const parts = [u32leBytes(vendor.length), vendor, u32leBytes(fields.length)];
  for (const f of fields) {
    const b = enc8(f);
    parts.push(u32leBytes(b.length), b);
  }
  return concat(...parts);
}
function flac(fields) {
  const vc = vorbisComment(fields);
  const blockHeader = new Uint8Array([0x84, (vc.length >> 16) & 0xff, (vc.length >> 8) & 0xff, vc.length & 0xff]);
  return concat(enc8('fLaC'), blockHeader, vc);
}
function ogg(fields) {
  return concat(enc8('OggS'), new Uint8Array([0, 2, 0, 0, 0, 0, 0, 0, 0, 0]), enc8('OpusHead'), new Uint8Array(11), enc8('OpusTags'), vorbisComment(fields));
}

/* ---------- tests ---------- */

test('detectLyricsKind', () => {
  assert.equal(audio.detectLyricsKind(''), null);
  assert.equal(audio.detectLyricsKind('   \n '), null);
  assert.equal(audio.detectLyricsKind('Hallo Welt\nZweite Zeile'), 'plain');
  assert.equal(audio.detectLyricsKind('[00:12.00]Hallo Welt'), 'lrc');
  assert.equal(audio.detectLyricsKind('[ti:Titel]\n[00:01]Zeile'), 'lrc');
  assert.equal(audio.detectLyricsKind('[ar:Interpret]'), 'plain');
});

test('ID3v2.3: title, artist, album, USLT with LRC in UTF-16', () => {
  const lrc = '[00:10.00]Hallo schöne Welt\n[00:14.50]Zweite Zeile';
  const tag = id3v23([
    textFrame('TIT2', 'Mein Titel'),
    textFrame('TPE1', 'Meine Band'),
    textFrame('TALB', 'Mein Album'),
    id3Frame('USLT', uslt(lrc, { desc: 'desc' }))
  ], { padding: 16 });
  const meta = audio.readMetadata(tag);
  assert.equal(meta.format, 'id3v2');
  assert.equal(meta.title, 'Mein Titel');
  assert.equal(meta.artist, 'Meine Band');
  assert.equal(meta.album, 'Mein Album');
  assert.equal(meta.lyrics, lrc);
  assert.equal(meta.lyricsKind, 'lrc');
});

test('ID3v2.3: TXXX LYRICS plain text and synced winner', () => {
  const tag = id3v23([
    textFrame('TIT2', 'T'),
    txxxFrame('LYRICS', 'Nur ein Text\nzweite Zeile')
  ]);
  const m1 = audio.readMetadata(tag);
  assert.equal(m1.lyricsKind, 'plain');
  assert.equal(m1.lyrics, 'Nur ein Text\nzweite Zeile');

  const tag2 = id3v23([
    txxxFrame('UNSYNCEDLYRICS', 'Nur Text'),
    txxxFrame('SYNCEDLYRICS', '[00:02.00]Sync Text')
  ]);
  const m2 = audio.readMetadata(tag2);
  assert.equal(m2.lyricsKind, 'lrc');
  assert.equal(m2.lyrics, '[00:02.00]Sync Text');
  // ffmpeg writes `-metadata lyrics=...` as TXXX with description "USLT"
  const tag3 = id3v23([txxxFrame('USLT', '[00:00.10]Hallo Welt')]);
  const m3 = audio.readMetadata(tag3);
  assert.equal(m3.lyricsKind, 'lrc');
  assert.equal(m3.lyrics, '[00:00.10]Hallo Welt');
});

test('ID3v2.3: Latin-1 and UTF-8 text encodings', () => {
  const latin1 = (s) => new Uint8Array([...s].map((c) => c.charCodeAt(0)));
  const tag = id3v23([
    id3Frame('TIT2', concat(new Uint8Array([0]), latin1('Grüße'))),
    textFrame('TPE1', 'Bänd', 3),
    id3Frame('USLT', uslt('Zeile eins\r\nZeile zwei', { enc: 3 }))
  ]);
  const m = audio.readMetadata(tag);
  assert.equal(m.title, 'Grüße');
  assert.equal(m.artist, 'Bänd');
  assert.equal(m.lyrics, 'Zeile eins\nZeile zwei');
});

test('ID3v2.4: synchsafe frame sizes and per-frame unsync flag', () => {
  const payload = concat(new Uint8Array([3]), enc8('UTF8 Titel'));
  const frame = concat(enc8('TIT2'), syncsafe(payload.length), new Uint8Array([0, 0]), payload);
  const body = concat(frame, id3Frame('TPE1', concat(new Uint8Array([3]), enc8('Artist 24'))));
  const tag = concat(enc8('ID3'), new Uint8Array([4, 0, 0]), syncsafe(body.length), body);
  const m = audio.readMetadata(tag);
  assert.equal(m.format, 'id3v2');
  assert.equal(m.title, 'UTF8 Titel');
  assert.equal(m.artist, 'Artist 24');
});

test('ID3v2: SYLT only yields a warning, no crash', () => {
  const tag = id3v23([textFrame('TIT2', 'T'), id3Frame('SYLT', new Uint8Array([0, 0, 0, 101, 110, 103, 0, 0, 0, 0, 0]))]);
  const m = audio.readMetadata(tag);
  assert.equal(m.lyrics, '');
  assert.equal(m.lyricsKind, null);
  assert.ok(m.warnings.some((w) => /SYLT/.test(w)));
});

test('ID3v1 fallback', () => {
  const pad = (s, n) => {
    const b = new Uint8Array(n);
    for (let i = 0; i < Math.min(s.length, n); i++) b[i] = s.charCodeAt(i);
    return b;
  };
  const buf = concat(new Uint8Array(500), enc8('TAG'), pad('V1 Titel', 30), pad('V1 Artist', 30), pad('V1 Album', 30), new Uint8Array(4), new Uint8Array(30), new Uint8Array([1]));
  assert.equal(buf.length - 128, 500);
  const m = audio.readMetadata(buf);
  assert.equal(m.format, 'id3v1');
  assert.equal(m.title, 'V1 Titel');
  assert.equal(m.artist, 'V1 Artist');
  assert.equal(m.album, 'V1 Album');
  assert.equal(m.lyricsKind, null);
});

test('MP4/M4A: ilst atoms and freeform lyrics', () => {
  const m = audio.readMetadata(mp4());
  assert.equal(m.format, 'mp4');
  assert.equal(m.title, 'MP4 Titel');
  assert.equal(m.artist, 'MP4 Artist');
  assert.equal(m.album, 'MP4 Album');
  assert.equal(m.lyricsKind, 'lrc');
  assert.equal(m.lyrics, '[00:01.00]Erste Zeile\n[00:04.00]Zweite Zeile');
});

test('MP4: freeform lyrics when no ©lyr', () => {
  const free = atom('----', concat(
    atom('mean', concat(new Uint8Array([0, 0, 0, 0]), enc8('com.apple.iTunes'))),
    atom('name', concat(new Uint8Array([0, 0, 0, 0]), enc8('LYRICS'))),
    mp4Data(1, 'Freier Text')
  ));
  const moov = atom('moov', atom('udta', atom('meta', concat(new Uint8Array([0, 0, 0, 0]), atom('ilst', free)))));
  const buf = concat(atom('ftyp', enc8('M4A isom')), moov);
  const m = audio.readMetadata(buf);
  assert.equal(m.lyricsKind, 'plain');
  assert.equal(m.lyrics, 'Freier Text');
});

test('FLAC: Vorbis comment with synced lyrics', () => {
  const buf = flac([
    'TITLE=Flac Titel',
    'ARTIST=Flac Artist',
    'ALBUM=Flac Album',
    'LYRICS=[00:03.00]Flac Zeile'
  ]);
  const m = audio.readMetadata(buf);
  assert.equal(m.format, 'vorbis');
  assert.equal(m.title, 'Flac Titel');
  assert.equal(m.artist, 'Flac Artist');
  assert.equal(m.album, 'Flac Album');
  assert.equal(m.lyricsKind, 'lrc');
  assert.equal(m.lyrics, '[00:03.00]Flac Zeile');
});

test('OGG Opus: OpusTags with LYRICS', () => {
  const buf = ogg(['TITLE=Opus Titel', 'LYRICS=[00:05.00]Opus Zeile']);
  const m = audio.readMetadata(buf);
  assert.equal(m.format, 'vorbis');
  assert.equal(m.title, 'Opus Titel');
  assert.equal(m.lyricsKind, 'lrc');
  assert.equal(m.lyrics, '[00:05.00]Opus Zeile');
});

test('WAV with embedded id3 chunk', () => {
  const tag = id3v23([textFrame('TIT2', 'Wav Titel'), id3Frame('USLT', uslt('[00:01.00]Wav Zeile', { enc: 3 }))]);
  const chunk = concat(enc8('id3 '), u32leBytes(tag.length), tag);
  const riffSize = u32leBytes(4 + chunk.length);
  const buf = concat(enc8('RIFF'), riffSize, enc8('WAVE'), chunk);
  const m = audio.readMetadata(buf);
  assert.equal(m.title, 'Wav Titel');
  assert.equal(m.lyricsKind, 'lrc');
  assert.equal(m.lyrics, '[00:01.00]Wav Zeile');
});

test('edge cases: empty and garbage input never throw', () => {
  const e = audio.readMetadata(new ArrayBuffer(0));
  assert.equal(e.format, 'none');
  assert.equal(e.title, '');
  assert.equal(e.lyricsKind, null);
  const g = audio.readMetadata(new Uint8Array(4096).map((_, i) => (i * 37) & 0xff));
  assert.equal(g.format, 'none');
  assert.equal(g.lyrics, '');
  assert.equal(audio.readMetadata(null).format, 'none');
  assert.equal(audio.readMetadata(undefined).format, 'none');
  const f = audio.readMetadata(new Uint8Array([0x49, 0x44, 0x33, 3, 0, 0, 0x7f, 0x7f, 0x7f, 0x7f]));
  assert.equal(f.format, 'id3v2');
  assert.equal(f.title, '');
});

test('lyrics cleanup: CRLF, leading/trailing blank lines, NULs', () => {
  const tag = id3v23([id3Frame('USLT', uslt('\r\n\r\n[00:01.00]A\r\n[00:02.00]B\r\n\r\n', { enc: 3 }))]);
  const m = audio.readMetadata(tag);
  assert.equal(m.lyrics, '[00:01.00]A\n[00:02.00]B');
  assert.equal(m.lyricsKind, 'lrc');
});

test('accepts ArrayBuffer and Uint8Array input', () => {
  const tag = id3v23([textFrame('TIT2', 'AB')]);
  assert.equal(audio.readMetadata(tag).title, 'AB');
  const ab = tag.buffer.slice(tag.byteOffset, tag.byteOffset + tag.byteLength);
  assert.equal(audio.readMetadata(ab).title, 'AB');
});
