/* ELRC Core – pure logic for the Enhanced-LRC editor.
 * No dependencies. Works in browser (window.ELRCCore) and Node (module.exports).
 */
(function (root, factory) {
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.ELRCCore = factory();
})(typeof self !== 'undefined' ? self : this, function () {
  'use strict';

  var VOWELS = { a: 1, e: 1, i: 1, o: 1, u: 1, 'ä': 1, 'ö': 1, 'ü': 1, y: 1 };

  var FUNCTION_WORDS = ('der die das ein eine einen einem einer und oder aber ich du er sie es wir ihr uns mich dich sich ' +
    'ist bin bist sind war hat habe haben mit von zu zum zur auf aus bei am im in an den dem des nicht kein keine so wie da ja nein ' +
    'to the a an and or but i you he she it we they me my your of in on at for do be is are was were').split(' ');

  var FUNCTION_SET = {};
  FUNCTION_WORDS.forEach(function (w) { FUNCTION_SET[w] = 1; });

  var ELONGATED = ('yeah oh ooh ah hey love baby du ich wir you me free stay away tonight now more no so doch schön oder').split(' ');

  var DIGRAPHS = { ch: 1, ck: 1, st: 1, sp: 1, tz: 1, pf: 1, ng: 1, th: 1, sh: 1, ph: 1, ss: 0 };

  function pad2(n) { return (n < 10 ? '0' : '') + n; }

  /* ---------- Time helpers ---------- */

  function formatTime(ms) {
    var v = Number(ms);
    if (!isFinite(v) || v < 0) v = 0;
    var cs = Math.round(v / 10);
    var totalSec = Math.floor(cs / 100);
    var frac = cs % 100;
    var min = Math.floor(totalSec / 60);
    var sec = totalSec % 60;
    return pad2(min) + ':' + pad2(sec) + '.' + pad2(frac);
  }

  function parseTime(str) {
    if (typeof str !== 'string') return null;
    var s = str.trim();
    if (!s) return null;
    var m;
    // hh:mm:ss(.xxx) or mm:ss(.xxx)
    m = /^(?:(\d+):)?(\d{1,2}):(\d{1,2})(?:[.,](\d{1,3}))?$/.exec(s);
    if (m) {
      var h = m[1] ? parseInt(m[1], 10) : 0;
      var min = parseInt(m[2], 10);
      var sec = parseInt(m[3], 10);
      if (sec > 59) return null;
      var frac = m[4] ? parseInt((m[4] + '000').slice(0, 3), 10) : 0;
      return ((h * 60 + min) * 60 + sec) * 1000 + frac;
    }
    return null;
  }

  function round10(ms) { return Math.round(ms / 10) * 10; }

  /* ---------- Parsing ---------- */

  function collapse(s) {
    return String(s).replace(/[ \t\u00a0]+/g, ' ').trim();
  }

  function parse(inputText) {
    var text = typeof inputText === 'string' ? inputText : '';
    var rawLines = text.split(/\r\n|\r|\n/);
    var meta = [];
    var entries = [];
    var warnings = [];
    var idc = 0;
    var tsRe = /^((?:\s*\[\d+:\d{1,2}(?:[.,]\d{1,3})?\])+)(.*)$/;
    var metaRe = /^\[([A-Za-z#][A-Za-z0-9#_-]*):(.*)\]\s*$/;

    for (var li = 0; li < rawLines.length; li++) {
      var line = rawLines[li].trim();
      if (!line) continue;

      var mm = metaRe.exec(line);
      if (mm) {
        meta.push({ raw: line, key: mm[1], value: mm[2] });
        continue;
      }

      var tm = tsRe.exec(line);
      if (tm) {
        var stamps = [];
        var one = /\[([^\]]+)\]/g;
        var x;
        while ((x = one.exec(tm[1])) !== null) {
          var t = parseTime(x[1]);
          if (t === null) { stamps = null; break; }
          stamps.push(t);
        }
        if (stamps && stamps.length) {
          var body = collapse(tm[2]);
          for (var k = 0; k < stamps.length; k++) {
            idc++;
            entries.push({ id: 'e' + idc, type: 'lyric', raw: line, timeMs: stamps[k], text: body });
            if (!body) warnings.push('Zeile ' + (li + 1) + ': Zeitstempel ohne Text (' + formatTime(stamps[k]) + ').');
          }
          continue;
        }
      }

      idc++;
      entries.push({ id: 'e' + idc, type: 'untimed', raw: line, timeMs: null, text: collapse(line) });
      warnings.push('Zeile ' + (li + 1) + ': Zeile ohne Zeitstempel – sie wird im ELRC nicht ausgegeben.');
    }

    if (!meta.length && !entries.length) {
      warnings.push('Keine verwertbaren Zeilen gefunden. Bitte eine LRC-Datei einfügen.');
    }

    return { meta: meta, entries: entries, warnings: warnings };
  }

  function cloneDoc(doc) {
    return {
      meta: (doc.meta || []).map(function (m) { return { raw: m.raw, key: m.key, value: m.value }; }),
      entries: (doc.entries || []).map(function (e) {
        return { id: e.id, type: e.type, raw: e.raw, timeMs: e.timeMs, text: e.text };
      }),
      warnings: (doc.warnings || []).slice()
    };
  }

  function applyPlainLyrics(doc, plainText) {
    var out = cloneDoc(doc);
    var plain = [];
    var pl = (typeof plainText === 'string' ? plainText : '').split(/\r\n|\r|\n/);
    for (var i = 0; i < pl.length; i++) {
      var s = collapse(pl[i]);
      if (s) plain.push(s);
    }
    if (!plain.length) return out;

    var untimed = out.entries.filter(function (e) { return e.type === 'untimed'; });
    if (untimed.length) {
      out.warnings.push(untimed.length + ' Zeile(n) ohne Zeitstempel im Songtext-Abgleich ignoriert.');
    }
    var timed = out.entries.filter(function (e) { return e.type === 'lyric'; });
    var n = Math.min(timed.length, plain.length);
    for (var j = 0; j < n; j++) timed[j].text = plain[j];
    if (timed.length !== plain.length) {
      out.warnings.push('Songtext hat ' + plain.length + ' Zeilen, LRC hat ' + timed.length +
        ' zeitgestempelte Zeilen – zugeordnet bis zur kürzeren Liste.');
    }
    return out;
  }

  /* ---------- Word / syllable splitting ---------- */

  function isLetter(ch) { return /\p{L}/u.test(ch); }

  function syllabifyWord(core) {
    var chars = Array.from(core);
    var lower = chars.map(function (c) { return c.toLowerCase(); });
    var groups = [];
    var i = 0;
    while (i < lower.length) {
      if (VOWELS[lower[i]]) {
        var st = i;
        while (i < lower.length && VOWELS[lower[i]]) i++;
        groups.push([st, i]);
      } else i++;
    }
    if (groups.length <= 1) return [core];

    var lowerStr = lower.join('');
    var bounds = [];
    for (var g = 0; g < groups.length - 1; g++) {
      var cStart = groups[g][1];
      var cEnd = groups[g + 1][0];
      var k = cEnd - cStart;
      var b;
      if (k === 0) b = cStart;
      else if (k === 1) b = cStart;
      else {
        var cl = lowerStr.slice(cStart, cEnd);
        if (k >= 3 && cl.slice(-3) === 'sch') b = cStart + k - 3;
        else if (DIGRAPHS[cl.slice(-2)]) b = cStart + k - 2;
        else b = cStart + k - 1;
      }
      if (b > 0 && b < chars.length && (!bounds.length || b > bounds[bounds.length - 1])) bounds.push(b);
    }
    while (bounds.length > 3) bounds.pop();
    if (!bounds.length) return [core];

    var out = [];
    var prev = 0;
    for (var bi = 0; bi < bounds.length; bi++) {
      out.push(chars.slice(prev, bounds[bi]).join(''));
      prev = bounds[bi];
    }
    out.push(chars.slice(prev).join(''));
    return out.filter(function (p) { return p.length > 0; });
  }

  function splitSyllables(word) {
    var chars = Array.from(word);
    var a = 0;
    while (a < chars.length && !isLetter(chars[a])) a++;
    var b = chars.length;
    while (b > a && !isLetter(chars[b - 1])) b--;
    if (b - a < 2) return [word];
    var prefix = chars.slice(0, a).join('');
    var core = chars.slice(a, b).join('');
    var suffix = chars.slice(b).join('');
    var parts = syllabifyWord(core);
    parts[0] = prefix + parts[0];
    parts[parts.length - 1] = parts[parts.length - 1] + suffix;
    return parts;
  }

  function splitWords(text, mode) {
    var s = collapse(text || '');
    if (!s) return [];
    var words = s.split(' ');
    if (mode !== 'syllable') {
      return words.map(function (w) { return { text: w, isSyllable: false }; });
    }
    var tokens = [];
    words.forEach(function (w) {
      var parts = splitSyllables(w);
      if (parts.length <= 1) tokens.push({ text: w, isSyllable: false });
      else parts.forEach(function (p) { tokens.push({ text: p, isSyllable: true }); });
    });
    return tokens;
  }

  /* ---------- Interpolation ---------- */

  function tokenWeight(text, mode) {
    var len = Array.from(text).length;
    var w = Math.max(1.5, len);
    if (mode !== 'syllable') {
      var core = text.toLowerCase().replace(/^[^\p{L}]+|[^\p{L}]+$/gu, '');
      if (FUNCTION_SET[core]) w *= 0.75;
    }
    return w;
  }

  function countVowelGroups(text) {
    var lower = text.toLowerCase();
    var n = 0;
    var inV = false;
    for (var i = 0; i < lower.length; i++) {
      var c = lower[i];
      var v = !!VOWELS[c];
      if (v && !inV) n++;
      inV = v;
    }
    return Math.max(1, n);
  }

  function stripEdges(s) {
    return s.toLowerCase().replace(/^[^\p{L}]+|[^\p{L}]+$/gu, '');
  }

  function endsWithVowelOrRepeat(word) {
    var w = stripEdges(word);
    var chars = Array.from(w);
    if (!chars.length) return false;
    var last = chars[chars.length - 1];
    var prev = chars.length > 1 ? chars[chars.length - 2] : '';
    if (last === prev && VOWELS[last]) return true;
    return !!VOWELS[last];
  }

  function hasRepeatedVowel(word) {
    var chars = Array.from(stripEdges(word));
    for (var i = 1; i < chars.length; i++) {
      if (chars[i] === chars[i - 1] && VOWELS[chars[i]]) return true;
    }
    return false;
  }

  function isElongated(word) {
    return ELONGATED.indexOf(stripEdges(word)) !== -1;
  }

  function interpolateLine(entry, lineStart, lineEnd, mode) {
    var tokens = splitWords(entry.text, mode);
    var words = [];
    if (!tokens.length) return { words: words, tokens: tokens };
    var weights = tokens.map(function (t) { return tokenWeight(t.text, mode); });
    var total = weights.reduce(function (a, b) { return a + b; }, 0);
    var span = lineEnd - lineStart;
    var starts = [];
    var cum = 0;
    for (var i = 0; i < tokens.length; i++) {
      if (i === 0) starts.push(lineStart);
      else {
        var raw = lineStart + (span * cum) / total;
        starts.push(round10(raw));
      }
      cum += weights[i];
    }
    // enforce monotonic + inside window
    starts[0] = lineStart;
    for (var j = 1; j < starts.length; j++) {
      if (starts[j] < starts[j - 1]) starts[j] = starts[j - 1];
      if (starts[j] > lineEnd) starts[j] = lineEnd;
    }
    for (var k = 0; k < tokens.length; k++) {
      var s = starts[k];
      var e = k < tokens.length - 1 ? starts[k + 1] : lineEnd;
      if (e < s) e = s;
      words.push({
        text: tokens[k].text,
        startMs: s,
        endMs: e,
        source: k === 0 ? 'original' : 'interpolated'
      });
    }
    return { words: words, tokens: tokens };
  }

  function recomputeStats(result) {
    var words = 0, orig = 0, interp = 0;
    (result.lines || []).forEach(function (l) {
      (l.words || []).forEach(function (w) {
        words++;
        if (w.source === 'original') orig++; else interp++;
      });
    });
    result.stats = { lines: (result.lines || []).length, words: words, original: orig, interpolated: interp };
    return result;
  }

  function interpolate(doc, opts) {
    opts = opts || {};
    var mode = opts.mode === 'syllable' ? 'syllable' : 'word';
    var timed = ((doc && doc.entries) || []).filter(function (e) { return e.type === 'lyric' && typeof e.timeMs === 'number'; });
    var result = { ok: true, errors: [], lines: [], warnings: [], stats: { lines: 0, words: 0, original: 0, interpolated: 0 } };
    if (!timed.length) {
      result.ok = false;
      result.errors.push('Keine Zeilen mit Zeitstempel gefunden.');
      return result;
    }

    var warnSeen = {};
    function addWarn(lineId, lineText, reason) {
      if (result.warnings.length >= 40) return;
      var key = lineId + '|' + reason;
      if (warnSeen[key]) return;
      warnSeen[key] = 1;
      result.warnings.push({ lineId: lineId, lineText: lineText, reason: reason });
    }

    var outIndex = 0;
    for (var i = 0; i < timed.length; i++) {
      var e = timed[i];
      var start = e.timeMs;
      var isLast = i === timed.length - 1;
      var end;
      var windowBad = false;
      if (isLast) {
        var est = start + Math.min(12000, Math.max(2500, e.text.length * 75));
        end = round10(est);
      } else {
        var nextStart = timed[i + 1].timeMs;
        if (nextStart <= start) {
          end = start + 2000;
          windowBad = true;
        } else end = nextStart;
      }

      var res = interpolateLine(e, start, end, mode);
      var words = res.words;
      var text = res.tokens.map(function (t) { return t.text; }).join(' ');

      if (!words.length) {
        addWarn(e.id, e.text, 'Leere Zeile ohne Text wird übersprungen.');
        continue;
      }
      outIndex++;
      result.lines.push({ id: e.id, index: outIndex, timeMs: start, text: text, words: words });

      // ---- warnings heuristics ----
      if (windowBad) addWarn(e.id, text, 'Zeitfenster ungültig (nächste Zeile startet nicht später) – 2 s angenommen.');
      if (isLast) addWarn(e.id, text, 'Letzte Zeile: Ende geschätzt (kein Folgestart vorhanden).');

      var span = end - start;
      if (span / Math.max(1, text.length) > 250) {
        addWarn(e.id, text, 'Mögliche Pause oder Dehnung in der Zeile (Zeitfenster sehr lang für den Text).');
      }

      var fastShort = false;
      for (var wi = 0; wi < words.length; wi++) {
        var wd = words[wi];
        var dur = wd.endMs - wd.startMs;
        if (dur < 120) fastShort = true;
      }
      var syl = countVowelGroups(text);
      var rate = span > 0 ? syl / (span / 1000) : 0;
      if (fastShort || rate > 7) {
        addWarn(e.id, text, 'Schneller Lauf / Rap: Wort-Timing hier besonders unsicher' +
          (rate > 7 ? ' (ca. ' + rate.toFixed(1).replace('.', ',') + ' Silben/Sek.)' : '') + '.');
      }

      var seenElong = {};
      for (var ei = 0; ei < words.length; ei++) {
        var ww = words[ei];
        var lastW = ei === words.length - 1;
        var hold = isElongated(ww.text) || hasRepeatedVowel(ww.text) || (lastW && endsWithVowelOrRepeat(ww.text));
        if (hold && !seenElong[stripEdges(ww.text)]) {
          seenElong[stripEdges(ww.text)] = 1;
          addWarn(e.id, text, 'Mögliche Dehnung bei „' + ww.text + '“ – Ende ggf. verlängern.');
        }
      }

      if (mode === 'word') {
        var hasLong = words.some(function (w) { return Array.from(w.text).length > 9; });
        if (hasLong) addWarn(e.id, text, 'Lange Wörter (> 9 Zeichen): Wort-Timing nur geschätzt.');
      }
    }

    recomputeStats(result);
    return result;
  }

  /* ---------- Output ---------- */

  function renderLine(lineOut) {
    var words = lineOut.words || [];
    if (!words.length) return '[' + formatTime(lineOut.timeMs) + ']';
    var s = '[' + formatTime(lineOut.timeMs) + ']';
    for (var i = 0; i < words.length; i++) {
      if (i > 0) s += ' ';
      s += '<' + formatTime(words[i].startMs) + '>' + words[i].text;
    }
    s += '<' + formatTime(words[words.length - 1].endMs) + '>';
    return s;
  }

  function toElrc(result, metaOrDoc) {
    var metaLines = [];
    if (Array.isArray(metaOrDoc)) {
      metaOrDoc.forEach(function (m) {
        if (typeof m === 'string') metaLines.push(m);
        else if (m && typeof m.raw === 'string') metaLines.push(m.raw);
      });
    } else if (metaOrDoc && Array.isArray(metaOrDoc.meta)) {
      metaOrDoc.meta.forEach(function (m) { if (m && typeof m.raw === 'string') metaLines.push(m.raw); });
    } else if (metaOrDoc && Array.isArray(metaOrDoc.entries)) {
      metaOrDoc.entries.forEach(function (m) { if (m && m.type === 'meta' && typeof m.raw === 'string') metaLines.push(m.raw); });
    }
    var out = [];
    metaLines.forEach(function (m) {
      var t = m.trim();
      if (t) out.push(t);
    });
    ((result && result.lines) || []).forEach(function (l) {
      if (!l.words || !l.words.length) return;
      out.push(renderLine(l));
    });
    return out.join('\n');
  }

  /* ---------- Manual edit ---------- */

  function setWordTime(result, lineIndex1, wordIndex0, field, valueStr) {
    if (!result || !result.lines) return { ok: false, error: 'Kein Ergebnis vorhanden.' };
    var line = result.lines[lineIndex1 - 1];
    if (!line) return { ok: false, error: 'Zeile nicht gefunden.' };
    var words = line.words;
    var idx = wordIndex0;
    if (!words[idx]) return { ok: false, error: 'Wort nicht gefunden.' };
    var ms = parseTime(valueStr);
    if (ms === null) return { ok: false, error: 'Ungültiges Zeitformat (mm:ss.xx)' };
    ms = round10(ms);
    if (ms < 0) return { ok: false, error: 'Zeit darf nicht negativ sein.' };
    var w = words[idx];
    var lineEnd = words[words.length - 1].endMs;

    if (field === 'start') {
      if (idx === 0) return { ok: false, error: 'Der Start des ersten Wortes ist der Zeilen-Timestamp und nicht editierbar.' };
      var prev = words[idx - 1];
      if (ms <= prev.startMs) return { ok: false, error: 'Start muss nach dem Start des vorherigen Wortes liegen.' };
      if (ms >= lineEnd) return { ok: false, error: 'Start muss vor dem Ende der Zeile liegen.' };
      w.startMs = ms;
      prev.endMs = ms;
      if (w.endMs < ms) {
        w.endMs = ms;
        if (idx < words.length - 1) {
          var nx = words[idx + 1];
          nx.startMs = ms;
          if (nx.endMs < ms) nx.endMs = ms;
          // cascade forward so that nothing has end < start
          for (var j = idx + 1; j < words.length; j++) {
            if (words[j].startMs < words[j - 1].startMs) words[j].startMs = words[j - 1].startMs;
            if (words[j].startMs > lineEnd) words[j].startMs = lineEnd;
            if (words[j].endMs < words[j].startMs) words[j].endMs = words[j].startMs;
          }
        }
      }
      w.source = 'original';
    } else if (field === 'end') {
      if (ms <= w.startMs) return { ok: false, error: 'Ende muss nach dem Start liegen.' };
      if (idx === words.length - 1) {
        var nextLine = result.lines[lineIndex1];
        if (nextLine && ms > nextLine.timeMs) {
          return { ok: false, error: 'Ende muss vor dem Start der nächsten Zeile liegen (max. ' + formatTime(nextLine.timeMs) + ').' };
        }
        w.endMs = ms;
      } else {
        var nw = words[idx + 1];
        if (ms > nw.endMs) return { ok: false, error: 'Ende muss vor dem Ende des nächsten Wortes liegen.' };
        w.endMs = ms;
        nw.startMs = ms;
      }
      w.source = 'original';
    } else {
      return { ok: false, error: 'Unbekanntes Feld.' };
    }

    recomputeStats(result);
    return { ok: true };
  }

  /* ---------- Sample ---------- */

  function makeSample() {
    var lrc = [
      '[ar:Demo Band]',
      '[ti:Nachtfahrt]',
      '[al:ELRC Studio Demo]',
      '[00:08.20]Die Lichter ziehen vorbei im Dunkeln',
      '[00:12.40]Wir fahren ohne Ziel durch diese Nacht',
      '[00:16.90]Dein Lachen hält die Sterne fest',
      '[00:21.30]Und jeder Kilometer wird zum Lied',
      '[00:26.10]Halt mich fest, wir sind noch nicht am Ende',
      '[00:31.40]Die Straßen sind ein Meer aus Licht',
      '[00:36.20]Ich hör dein Herz im Takt der Räder',
      '[00:40.80]Wir bleiben wach bis in den Morgen',
      '[00:45.50]Und wenn der Himmel heller wird',
      '[00:50.30]Dann sind wir schon zuhause angekommen'
    ].join('\n');
    var lyrics = [
      'Die Lichter ziehen vorbei im Dunkeln',
      'Wir fahren ohne Ziel durch diese Nacht',
      'Dein Lachen hält die Sterne fest',
      'Und jeder Kilometer wird zum Lied',
      'Halt mich fest, wir sind noch nicht am Ende',
      'Die Straßen sind ein Meer aus Licht',
      'Ich hör dein Herz im Takt der Räder',
      'Wir bleiben wach bis in den Morgen',
      'Und wenn der Himmel heller wird',
      'Dann sind wir schon zuhause angekommen'
    ].join('\n');
    return { lrc: lrc, lyrics: lyrics };
  }

  return {
    formatTime: formatTime,
    parseTime: parseTime,
    parse: parse,
    applyPlainLyrics: applyPlainLyrics,
    splitWords: splitWords,
    interpolate: interpolate,
    renderLine: renderLine,
    toElrc: toElrc,
    setWordTime: setWordTime,
    makeSample: makeSample
  };
});
