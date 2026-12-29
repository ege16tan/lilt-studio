/* ELRC Studio – audio metadata reader (ID3v2 / ID3v1 / MP4 ilst / FLAC / OGG Vorbis / WAV ID3 chunk).
 * Pure browser/Node code, no dependencies, no DOM. Exposes global ELRCAudio. */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) { module.exports = factory(); }
  else { root.ELRCAudio = factory(); }
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  /* ---------- byte helpers ---------- */

  function toBytes(input) {
    if (!input) { return null; }
    if (input instanceof Uint8Array) { return input; }
    if (typeof ArrayBuffer !== 'undefined' && input instanceof ArrayBuffer) { return new Uint8Array(input); }
    if (input.buffer && typeof input.byteLength === 'number') {
      return new Uint8Array(input.buffer, input.byteOffset || 0, input.byteLength);
    }
    return null;
  }

  function u16be(b, o) { return (b[o] << 8) | b[o + 1]; }
  function u32be(b, o) { return ((b[o] << 24) >>> 0) + (b[o + 1] << 16) + (b[o + 2] << 8) + b[o + 3]; }
  function u32le(b, o) { return (b[o] + (b[o + 1] << 8) + (b[o + 2] << 16) + ((b[o + 3] << 24) >>> 0)) >>> 0; }

  function synchsafe(b, o) {
    return ((b[o] & 0x7f) << 21) | ((b[o + 1] & 0x7f) << 14) | ((b[o + 2] & 0x7f) << 7) | (b[o + 3] & 0x7f);
  }

  function ascii(b, o, len) {
    var s = '';
    for (var i = 0; i < len && o + i < b.length; i++) { s += String.fromCharCode(b[o + i]); }
    return s;
  }

  function startsWith(b, o, str) {
    if (o < 0 || o + str.length > b.length) { return false; }
    for (var i = 0; i < str.length; i++) {
      if (b[o + i] !== str.charCodeAt(i)) { return false; }
    }
    return true;
  }

  function indexOfBytes(b, str, from, to) {
    var end = Math.min(b.length, to === undefined ? b.length : to) - str.length;
    for (var i = Math.max(0, from || 0); i <= end; i++) {
      var hit = true;
      for (var j = 0; j < str.length; j++) {
        if (b[i + j] !== str.charCodeAt(j)) { hit = false; break; }
      }
      if (hit) { return i; }
    }
    return -1;
  }

  function stripBom(s) {
    return s && s.charCodeAt(0) === 0xfeff ? s.slice(1) : s;
  }

  function latin1(b) {
    var s = '';
    for (var i = 0; i < b.length; i++) { s += String.fromCharCode(b[i]); }
    return s;
  }

  function utf8(b) {
    try {
      if (typeof TextDecoder !== 'undefined') { return stripBom(new TextDecoder('utf-8').decode(b)); }
    } catch (e) { /* fall through */ }
    return latin1(b);
  }

  function utf16(b, little) {
    var s = '';
    for (var i = 0; i + 1 < b.length; i += 2) {
      var c = little ? (b[i] | (b[i + 1] << 8)) : ((b[i] << 8) | b[i + 1]);
      s += String.fromCharCode(c);
    }
    return s;
  }

  /* Decode a text encoded with an ID3 encoding byte (0 latin1, 1 utf16+BOM, 2 utf16be, 3 utf8). */
  function decodeText(bytes, enc) {
    if (!bytes || !bytes.length) { return ''; }
    if (enc === 0) { return stripBom(latin1(bytes)).replace(/\u0000+$/, ''); }
    if (enc === 3) { return utf8(bytes).replace(/\u0000+$/, ''); }
    if (enc === 2) { return utf16(bytes, false).replace(/\u0000+$/, ''); }
    if (enc === 1) {
      if (bytes.length >= 2 && bytes[0] === 0xfe && bytes[1] === 0xff) { return utf16(bytes.subarray(2), false).replace(/\u0000+$/, ''); }
      if (bytes.length >= 2 && bytes[0] === 0xff && bytes[1] === 0xfe) { return utf16(bytes.subarray(2), true).replace(/\u0000+$/, ''); }
      return utf16(bytes, true).replace(/\u0000+$/, '');
    }
    return utf8(bytes).replace(/\u0000+$/, '');
  }

  /* Read a NUL-terminated string starting at start (width 1 or 2 bytes at the given offset). Returns {text,next}. */
  function readTerminated(bytes, start, enc) {
    var wide = (enc === 1 || enc === 2);
    var i = start;
    if (wide) {
      while (i + 1 < bytes.length) {
        if (bytes[i] === 0 && bytes[i + 1] === 0) {
          return { text: decodeText(bytes.subarray(start, i), enc), next: i + 2 };
        }
        i += 2;
      }
      return { text: decodeText(bytes.subarray(start, bytes.length), enc), next: bytes.length };
    }
    while (i < bytes.length) {
      if (bytes[i] === 0) {
        return { text: decodeText(bytes.subarray(start, i), enc), next: i + 1 };
      }
      i += 1;
    }
    return { text: decodeText(bytes.subarray(start, bytes.length), enc), next: bytes.length };
  }

  function deUnsync(bytes) {
    var out = [];
    for (var i = 0; i < bytes.length; i++) {
      out.push(bytes[i]);
      if (bytes[i] === 0xff && i + 1 < bytes.length && bytes[i + 1] === 0x00) { i += 1; }
    }
    return new Uint8Array(out);
  }

  /* ---------- ID3v2 ---------- */

  function parseId3v2FramePayload(id, data, out) {
    if (!data || data.length < 1) { return; }
    var enc = data[0];
    if (id === 'TIT2' || id === 'TT2') { out.title = decodeText(data.subarray(1), enc).trim(); return; }
    if (id === 'TPE1' || id === 'TP1') { out.artist = decodeText(data.subarray(1), enc).trim(); return; }
    if (id === 'TALB' || id === 'TAL') { out.album = decodeText(data.subarray(1), enc).trim(); return; }
    if (id === 'USLT' || id === 'ULT') {
      if (data.length < 4) { return; }
      var r = readTerminated(data, 4, enc);
      var text = decodeText(data.subarray(Math.min(r.next, data.length)), enc);
      if (text && text.trim()) { out.lyricsCandidates.push(text); }
      return;
    }
    if (id === 'TXXX' || id === 'TXX') {
      var t = readTerminated(data, 1, enc);
      var value = decodeText(data.subarray(Math.min(t.next, data.length)), enc);
      var key = String(t.text || '').trim().toLowerCase();
      if (value && value.trim() && (key === 'lyrics' || key === 'unsyncedlyrics' || key === 'syncedlyrics' || key === 'lyric' || key === 'uslt' || key.indexOf('lyric') >= 0)) {
        out.lyricsCandidates.push(value);
      }
      return;
    }
    if (id === 'SYLT' || id === 'SLT') {
      out.hasSylt = true;
    }
  }

  var VALID_FRAME_ID = /^[A-Z0-9]{3,4}$/;

  function parseId3v2(b) {
    var res = { title: '', artist: '', album: '', lyricsCandidates: [], hasSylt: false, warnings: [] };
    if (!startsWith(b, 0, 'ID3') || b.length < 10) { return null; }
    var major = b[3];
    if (major < 2 || major > 4) { return null; }
    var flags = b[5];
    var size = synchsafe(b, 6);
    var tagEnd = Math.min(b.length, 10 + size);
    var bodyStart = 10;
    var tagUnsync = !!(flags & 0x80);

    // Extended header
    if (flags & 0x40) {
      if (major === 4) {
        if (bodyStart + 4 > tagEnd) { return res; }
        var extSize = synchsafe(b, bodyStart);
        bodyStart += Math.max(extSize, 4);
      } else if (major === 3) {
        if (bodyStart + 4 > tagEnd) { return res; }
        bodyStart += 4 + u32be(b, bodyStart);
      } else {
        // v2.2 has no extended header flag; ignore
      }
    }
    if (bodyStart >= tagEnd) { return res; }

    var pos = bodyStart;
    var guard = 0;
    while (pos < tagEnd && guard++ < 10000) {
      var idLen = (major === 2) ? 3 : 4;
      if (pos + idLen > tagEnd) { break; }
      var id = ascii(b, pos, idLen);
      if (id.charCodeAt(0) === 0) { break; } // padding
      if (!VALID_FRAME_ID.test(id)) {
        // v2.2 frame ids can contain only uppercase letters/digits too; stop on garbage
        break;
      }
      var frameSize;
      var headerLen;
      var frameFlags = 0;
      if (major === 2) {
        frameSize = (b[pos + 3] << 16) | (b[pos + 4] << 8) | b[pos + 5];
        headerLen = 6;
      } else {
        frameSize = (major === 4) ? synchsafe(b, pos + 4) : u32be(b, pos + 4);
        frameFlags = u16be(b, pos + 8);
        headerLen = 10;
      }
      if (frameSize <= 0 || pos + headerLen + frameSize > tagEnd + 1) {
        if (frameSize <= 0) { pos += headerLen; continue; }
        break;
      }
      var dataStart = pos + headerLen;
      var dataEnd = Math.min(tagEnd, dataStart + frameSize);
      var data = b.subarray(dataStart, dataEnd);
      if (major === 4) {
        var fmt = frameFlags & 0xff;
        if (fmt & 0x02) { data = deUnsync(data); } // per-frame unsynchronisation
        if (fmt & 0x01) { data = data.subarray(4); } // data length indicator
      } else if (tagUnsync) {
        data = deUnsync(data);
      }
      parseId3v2FramePayload(id, data, res);
      pos = dataStart + frameSize;
    }
    return res;
  }

  function parseId3v1(b) {
    var out = { title: '', artist: '', album: '' };
    if (b.length < 128) { return out; }
    var o = b.length - 128;
    if (!startsWith(b, o, 'TAG')) { return out; }
    function field(start, len) {
      var s = latin1(b.subarray(start, start + len));
      var z = s.indexOf('\u0000');
      if (z >= 0) { s = s.slice(0, z); }
      return s.trim();
    }
    out.title = field(o + 3, 30);
    out.artist = field(o + 33, 30);
    out.album = field(o + 63, 30);
    return out;
  }

  /* ---------- Vorbis comment (FLAC, OGG Vorbis, Opus, OggFLAC) ---------- */

  function parseVorbisComment(b, offset) {
    var map = {};
    var candidates = [];
    try {
      if (offset < 0 || offset + 8 > b.length) { return { map: map, candidates: candidates }; }
      var p = offset;
      var vendorLen = u32le(b, p); p += 4;
      if (p + vendorLen > b.length) { return { map: map, candidates: candidates }; }
      p += vendorLen;
      if (p + 4 > b.length) { return { map: map, candidates: candidates }; }
      var count = u32le(b, p); p += 4;
      if (count > 100000) { return { map: map, candidates: candidates }; }
      for (var i = 0; i < count && p + 4 <= b.length; i++) {
        var len = u32le(b, p); p += 4;
        if (len > b.length - p) { break; }
        var entry = utf8(b.subarray(p, p + len));
        p += len;
        var eq = entry.indexOf('=');
        if (eq <= 0) { continue; }
        var key = entry.slice(0, eq).trim().toLowerCase();
        var val = entry.slice(eq + 1);
        if (!(key in map)) { map[key] = val; }
        if (key === 'lyrics' || key === 'unsyncedlyrics' || key === 'syncedlyrics') { candidates.push(val); }
      }
    } catch (e) { /* best effort */ }
    return { map: map, candidates: candidates };
  }

  function readVorbisFields(vc, res) {
    var m = vc.map;
    if (m.title) { res.title = String(m.title).trim(); }
    if (m.artist) { res.artist = String(m.artist).trim(); }
    if (m.album) { res.album = String(m.album).trim(); }
    res.lyricsCandidates = res.lyricsCandidates.concat(vc.candidates || []);
  }

  function parseFlac(b) {
    if (!startsWith(b, 0, 'fLaC')) { return null; }
    var res = { title: '', artist: '', album: '', lyricsCandidates: [], warnings: [] };
    var p = 4;
    var guard = 0;
    while (p + 4 <= b.length && guard++ < 256) {
      var h = b[p];
      var last = !!(h & 0x80);
      var type = h & 0x7f;
      var len = (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3];
      p += 4;
      if (p + len > b.length) { break; }
      if (type === 4) {
        readVorbisFields(parseVorbisComment(b, p), res);
        break; // one comment block is enough
      }
      p += len;
      if (last) { break; }
    }
    // Some FLAC files carry an ID3v2 tag in front; handled by caller order (ID3 first).
    return res;
  }

  function parseOgg(b) {
    if (!startsWith(b, 0, 'OggS')) { return null; }
    var res = { title: '', artist: '', album: '', lyricsCandidates: [], warnings: [] };
    var scanEnd = Math.min(b.length, 262144);
    var opus = indexOfBytes(b, 'OpusTags', 0, scanEnd);
    if (opus >= 0) {
      readVorbisFields(parseVorbisComment(b, opus + 8), res);
      return res;
    }
    // Vorbis identification/comment headers start with packet type 0x03 followed by 'vorbis'
    var sig = '\u0003vorbis';
    var idx = indexOfBytes(b, sig, 0, scanEnd);
    if (idx >= 0) {
      readVorbisFields(parseVorbisComment(b, idx + 7), res);
      return res;
    }
    // Ogg FLAC: look for a mapping header with 'fLaC' inside (rare); ignore otherwise.
    return res;
  }

  /* ---------- MP4 / M4A ---------- */

  function findAtom(b, start, end, typeBytes) {
    var p = start;
    var guard = 0;
    while (p + 8 <= end && guard++ < 5000) {
      var size = u32be(b, p);
      var header = 8;
      if (size === 1) {
        if (p + 16 > end) { break; }
        // 64-bit size
        var hi = u32be(b, p + 8);
        var lo = u32be(b, p + 12);
        size = hi * 4294967296 + lo;
        header = 16;
      } else if (size === 0) {
        size = end - p;
      }
      if (size < header || p + size > end) { break; }
      if (startsWith(b, p + 4, typeBytes)) {
        return { start: p + header, end: p + size, headerStart: p };
      }
      p += size;
    }
    return null;
  }

  function readMp4Data(b, atomStart, atomEnd) {
    // iterate children, find 'data'
    var d = findAtom(b, atomStart, atomEnd, 'data');
    if (!d) { return ''; }
    var p = d.start;
    if (p + 8 > d.end) { return ''; }
    var typeFlag = u32be(b, p) & 0xffffff;
    var payload = b.subarray(p + 8, d.end);
    if (typeFlag === 2) { return utf16(payload, false).replace(/\u0000+$/, ''); }
    return utf8(payload).replace(/\u0000+$/, '');
  }

  function mp4KeyName(b, atomStart, atomEnd, childName) {
    var c = findAtom(b, atomStart, atomEnd, childName);
    if (!c) { return ''; }
    var p = c.start;
    if (p + 4 > c.end) { return ''; }
    return utf8(b.subarray(p + 4, c.end)).replace(/\u0000+$/, '').trim();
  }

  function parseMp4(b) {
    var res = { title: '', artist: '', album: '', lyricsCandidates: [], warnings: [] };
    var end = b.length;
    // top-level atoms
    var p = 0;
    var moov = null;
    var guard = 0;
    while (p + 8 <= end && guard++ < 1000) {
      var size = u32be(b, p);
      var header = 8;
      if (size === 1) {
        if (p + 16 > end) { break; }
        size = u32be(b, p + 8) * 4294967296 + u32be(b, p + 12);
        header = 16;
      } else if (size === 0) { size = end - p; }
      if (size < header || p + size > end) { break; }
      if (startsWith(b, p + 4, 'moov')) { moov = { start: p + header, end: p + size }; break; }
      p += size;
    }
    if (!moov) { return res; }
    var udta = findAtom(b, moov.start, moov.end, 'udta');
    if (!udta) { return res; }
    var meta = findAtom(b, udta.start, udta.end, 'meta');
    if (!meta) { return res; }
    var metaStart = meta.start;
    // 'meta' is a FullBox: 4 bytes version/flags before children
    if (metaStart + 4 > meta.end) { return res; }
    var metaEnd = meta.end;
    var ilst = findAtom(b, metaStart + 4, metaEnd, 'ilst');
    if (!ilst) { ilst = findAtom(b, metaStart, metaEnd, 'ilst'); }
    if (!ilst) { return res; }

    var q = ilst.start;
    var g2 = 0;
    while (q + 8 <= ilst.end && g2++ < 2000) {
      var asize = u32be(b, q);
      if (asize === 1) {
        if (q + 16 > ilst.end) { break; }
        asize = u32be(b, q + 8) * 4294967296 + u32be(b, q + 12);
        var ahdr = 16;
      } else if (asize === 0) { asize = ilst.end - q; }
      var ahdr = (u32be(b, q) === 1) ? 16 : 8;
      if (asize < ahdr || q + asize > ilst.end) { break; }
      var typeStr = ascii(b, q + 4, 4);
      var childStart = q + ahdr;
      var childEnd = q + asize;
      if (typeStr === '\u00a9nam' || typeStr === '\u00a9ART' || typeStr === '\u00a9alb' || typeStr === '\u00a9lyr') {
        var val = readMp4Data(b, childStart, childEnd).trim();
        if (typeStr === '\u00a9nam' && val) { res.title = val; }
        else if (typeStr === '\u00a9ART' && val) { res.artist = val; }
        else if (typeStr === '\u00a9alb' && val) { res.album = val; }
        else if (typeStr === '\u00a9lyr' && val) { res.lyricsCandidates.push(val); }
      } else if (typeStr === '----') {
        var name = mp4KeyName(b, childStart, childEnd, 'name').toLowerCase();
        var mean = mp4KeyName(b, childStart, childEnd, 'mean').toLowerCase();
        if (name.indexOf('lyric') >= 0 || mean.indexOf('lyric') >= 0) {
          var fval = readMp4Data(b, childStart, childEnd);
          if (fval && fval.trim()) { res.lyricsCandidates.push(fval); }
        }
      }
      q += asize;
    }
    return res;
  }

  /* ---------- WAV: RIFF chunks, look for an 'id3 ' / 'ID3 ' chunk ---------- */

  function findWavId3(b) {
    if (!startsWith(b, 0, 'RIFF') || !startsWith(b, 8, 'WAVE')) { return -1; }
    var p = 12;
    var guard = 0;
    while (p + 8 <= b.length && guard++ < 2000) {
      var id = ascii(b, p, 4);
      var size = u32le(b, p + 4);
      var dataStart = p + 8;
      if (dataStart + size > b.length) { break; }
      if ((id === 'id3 ' || id === 'ID3 ') && startsWith(b, dataStart, 'ID3')) { return dataStart; }
      p = dataStart + size + (size & 1);
    }
    return -1;
  }

  /* ---------- lyrics selection ---------- */

  var LRC_LINE = /^[ \t]*\[\d{1,3}:\d{2}(?:[.:]\d{1,3})?\][^\r\n]*$/m;

  function detectLyricsKind(text) {
    var s = text === undefined || text === null ? '' : String(text);
    if (!s.trim()) { return null; }
    if (LRC_LINE.test(s)) { return 'lrc'; }
    return 'plain';
  }

  function cleanLyrics(raw) {
    if (!raw) { return ''; }
    var s = String(raw).replace(/\r\n?/g, '\n').replace(/\u0000/g, '');
    s = s.replace(/^\s*\n+/, '').replace(/\s+$/, '');
    return s;
  }

  function pickLyrics(candidates) {
    var best = '';
    var bestKind = null;
    for (var i = 0; i < (candidates || []).length; i++) {
      var text = cleanLyrics(candidates[i]);
      if (!text) { continue; }
      var kind = detectLyricsKind(text);
      if (kind === 'lrc') { return { lyrics: text, lyricsKind: 'lrc' }; }
      if (!best) { best = text; bestKind = kind; }
    }
    return { lyrics: best, lyricsKind: best ? bestKind : null };
  }

  /* ---------- public API ---------- */

  function readMetadata(input) {
    var empty = { title: '', artist: '', album: '', lyrics: '', lyricsKind: null, format: 'none', warnings: [] };
    var b;
    try { b = toBytes(input); } catch (e) { b = null; }
    if (!b || !b.length) {
      empty.warnings.push('Keine Audiodaten erhalten.');
      return empty;
    }
    var detail = null;
    var format = 'none';
    var warnings = [];
    try {
      if (startsWith(b, 0, 'ID3')) {
        detail = parseId3v2(b);
        if (detail) { format = 'id3v2'; }
      }
      if (!detail && startsWith(b, 0, 'fLaC')) {
        detail = parseFlac(b);
        if (detail) { format = 'vorbis'; }
      }
      if (!detail && startsWith(b, 0, 'RIFF')) {
        var id3At = findWavId3(b);
        if (id3At >= 0) {
          var w = parseId3v2(b.subarray(id3At));
          if (w) { detail = w; format = 'id3v2'; }
        }
        if (!detail) {
          detail = { title: '', artist: '', album: '', lyricsCandidates: [], warnings: [] };
          format = 'vorbis';
        }
      }
      if (!detail && startsWith(b, 0, 'OggS')) {
        detail = parseOgg(b);
        if (detail) { format = 'vorbis'; }
      }
      if (!detail && (b.length > 8 && startsWith(b, 4, 'ftyp')) ) {
        detail = parseMp4(b);
        if (detail) { format = 'mp4'; }
      }
      // Fallbacks when nothing matched yet
      if (!detail) {
        var moov = indexOfBytes(b, 'moov', 0, Math.min(b.length, 65536));
        if (moov >= 4 && (b[moov - 4] || b[moov - 3] || b[moov - 2] || b[moov - 1])) {
          var m = parseMp4(b);
          if (m && (m.title || m.artist || m.album || m.lyricsCandidates.length)) {
            detail = m; format = 'mp4';
          }
        }
      }
      if (!detail) { detail = { title: '', artist: '', album: '', lyricsCandidates: [], warnings: [] }; }

      // ID3v1 / no-metadata fallback
      var v1 = parseId3v1(b);
      if (!detail.title && v1.title) { detail.title = v1.title; if (format === 'none') { format = 'id3v1'; } }
      if (!detail.artist && v1.artist) { detail.artist = v1.artist; if (format === 'none') { format = 'id3v1'; } }
      if (!detail.album && v1.album) { detail.album = v1.album; if (format === 'none') { format = 'id3v1'; } }
    } catch (e) {
      warnings.push('Metadaten konnten nicht gelesen werden.');
    }

    var picked = { lyrics: '', lyricsKind: null };
    try { picked = pickLyrics(detail && detail.lyricsCandidates); } catch (e) { /* ignore */ }
    if (!picked.lyrics && detail && detail.hasSylt) {
      warnings.push('SYLT (synchronisierte ID3-Lyrics) wird derzeit nicht gelesen.');
    }

    return {
      title: (detail && detail.title) ? String(detail.title).trim() : '',
      artist: (detail && detail.artist) ? String(detail.artist).trim() : '',
      album: (detail && detail.album) ? String(detail.album).trim() : '',
      lyrics: picked.lyrics || '',
      lyricsKind: picked.lyricsKind || null,
      format: format,
      warnings: warnings.concat((detail && detail.warnings) || [])
    };
  }

  return {
    readMetadata: readMetadata,
    detectLyricsKind: detectLyricsKind,
    // exposed for tests
    _internals: {
      parseId3v2: parseId3v2,
      parseId3v1: parseId3v1,
      parseFlac: parseFlac,
      parseOgg: parseOgg,
      parseMp4: parseMp4,
      parseVorbisComment: parseVorbisComment,
      cleanLyrics: cleanLyrics
    }
  };
});
