/* ELRC Studio – browser UI logic. Depends on globals ELRCCore and ELRCAudio (loaded before this file). */
(function () {
  'use strict';

  var C = window.ELRCCore;
  var A = window.ELRCAudio || null;

  function byId(id) { return document.getElementById(id); }

  var els = {
    lrcInput: byId('lrc-input'),
    manualLrc: byId('manual-lrc'),
    timingMode: byId('timing-mode'),
    btnInterpolate: byId('btn-interpolate'),
    btnSample: byId('btn-sample'),
    btnClear: byId('btn-clear'),
    songInput: byId('song-input'),
    songInfo: byId('song-info'),
    songTitle: byId('song-title'),
    songMeta: byId('song-meta'),
    songLyricsBadge: byId('song-lyrics-badge'),
    stats: byId('stats'),
    output: byId('elrc-output'),
    btnCopy: byId('btn-copy'),
    btnDownload: byId('btn-download'),
    linesEmpty: byId('lines-empty'),
    lineList: byId('line-list'),
    lineEditor: byId('line-editor'),
    btnCloseEditor: byId('btn-close-editor'),
    lineEditorRange: byId('line-editor-range'),
    lineEditorText: byId('line-editor-text'),
    audio: byId('line-audio'),
    btnPlaySpan: byId('btn-play-span'),
    btnLoopToggle: byId('btn-loop-toggle'),
    playbackRate: byId('playback-rate'),
    spanProgress: byId('span-progress'),
    spanTime: byId('span-time'),
    lineWords: byId('line-words'),
    btnTap: byId('btn-tap'),
    btnRedistribute: byId('btn-redistribute'),
    btnResetAll: byId('btn-reset-all'),
    lineEditorHint: byId('line-editor-hint'),
    warningsCard: byId('warnings-card'),
    warningsList: byId('warnings-list'),
    timingTable: byId('timing-table'),
    timingBody: byId('timing-body'),
    tableEmpty: byId('table-empty'),
    tableWrap: document.querySelector('#table-card .table-wrap'),
    toast: byId('toast')
  };

  var EMPTY_OUTPUT = '– noch keine Ausgabe –';

  var state = {
    doc: null,
    result: null,
    mode: 'word',
    output: '',
    downloadUrl: null,
    // song / audio
    audioUrl: null,
    songName: '',
    songMeta: null,
    songFormat: '',
    songToken: 0,
    lrcAutoFilled: false,
    pendingSeekMs: null,
    pendingPlay: false,
    // notices shown in the warnings card (metadata messages etc.)
    notices: [],
    // line editor
    activeLineIndex: null,
    span: null,
    tapCursor: 1,
    loop: false,
    rate: 1,
    rafId: null
  };

  var toastTimer = null;

  /* ---------- small helpers ---------- */

  function showToast(message, isError) {
    if (!els.toast) { return; }
    els.toast.textContent = String(message || '');
    els.toast.classList.toggle('toast-error', !!isError);
    els.toast.classList.add('show');
    if (toastTimer) { window.clearTimeout(toastTimer); }
    toastTimer = window.setTimeout(function () {
      els.toast.classList.remove('show');
      toastTimer = null;
    }, isError ? 3600 : 2400);
  }

  function clearNode(node) {
    while (node && node.firstChild) { node.removeChild(node.firstChild); }
  }

  function findLine(lineIndex) {
    var lines = (state.result && state.result.lines) || [];
    var i;
    for (i = 0; i < lines.length; i++) {
      if (lines[i].index === lineIndex) { return lines[i]; }
    }
    // Fallback: position in list (1-based display index)
    return lines[lineIndex - 1] || null;
  }

  function safeFormat(ms) {
    if (typeof ms !== 'number' || !isFinite(ms)) { return ''; }
    try {
      return C.formatTime(ms);
    } catch (e) {
      return '';
    }
  }

  function roundTo10(ms) {
    return Math.round(ms / 10) * 10;
  }

  function clamp(value, min, max) {
    if (max < min) { max = min; }
    return Math.min(Math.max(value, min), max);
  }

  function baseName(name) {
    return String(name || '').replace(/\.[^.\/\\]+$/, '');
  }

  /* ---------- filename + download ---------- */

  function sanitizeNamePart(value) {
    return String(value || '')
      .replace(/[\\/:*?"<>|\u0000-\u001f]+/g, ' ')
      .replace(/\s+/g, ' ')
      .trim();
  }

  function buildFileName() {
    var ti = '';
    var ar = '';
    var meta = (state.doc && state.doc.meta) || [];
    meta.forEach(function (m) {
      if (!m) { return; }
      var key = String(m.key || '').toLowerCase();
      if (key === 'ti' && m.value) { ti = m.value; }
      if (key === 'ar' && m.value) { ar = m.value; }
    });
    ti = sanitizeNamePart(ti);
    ar = sanitizeNamePart(ar);
    var base = '';
    if (ti && ar) { base = ti + ' - ' + ar; }
    else if (ti) { base = ti; }
    else if (ar) { base = ar; }
    if (!base) { base = 'song'; }
    return base + '.elrc.lrc';
  }

  function revokeDownloadUrl() {
    if (state.downloadUrl) {
      try { URL.revokeObjectURL(state.downloadUrl); } catch (e) { /* ignore */ }
      state.downloadUrl = null;
    }
  }

  function updateDownload() {
    var link = els.btnDownload;
    if (!link) { return; }
    revokeDownloadUrl();
    if (!state.output) {
      link.removeAttribute('href');
      link.classList.add('is-disabled');
      link.setAttribute('aria-disabled', 'true');
      link.setAttribute('tabindex', '-1');
      link.setAttribute('download', 'song.elrc.lrc');
      return;
    }
    var blob;
    try {
      blob = new Blob([state.output], { type: 'text/plain;charset=utf-8' });
      state.downloadUrl = URL.createObjectURL(blob);
    } catch (e) {
      link.removeAttribute('href');
      link.classList.add('is-disabled');
      link.setAttribute('aria-disabled', 'true');
      showToast('Download konnte nicht vorbereitet werden.', true);
      return;
    }
    link.href = state.downloadUrl;
    link.setAttribute('download', buildFileName());
    link.classList.remove('is-disabled');
    link.removeAttribute('aria-disabled');
    link.removeAttribute('tabindex');
  }

  /* ---------- stats ---------- */

  function recountStats(result) {
    var lines = 0;
    var words = 0;
    var original = 0;
    var interpolated = 0;
    ((result && result.lines) || []).forEach(function (line) {
      lines += 1;
      (line.words || []).forEach(function (w) {
        words += 1;
        if (w && w.source === 'original') { original += 1; }
        else { interpolated += 1; }
      });
    });
    result.stats = { lines: lines, words: words, original: original, interpolated: interpolated };
    return result.stats;
  }

  /* ---------- rendering: output / stats / warnings ---------- */

  function renderOutput() {
    var pre = els.output;
    var result = state.result;
    var text = '';
    if (result && result.ok && result.lines && result.lines.length) {
      try {
        text = C.toElrc(result, state.doc);
      } catch (err) {
        text = '';
        showToast('Ausgabe konnte nicht erzeugt werden: ' + (err && err.message ? err.message : String(err)), true);
      }
    }
    state.output = text;
    if (pre) {
      pre.textContent = text || EMPTY_OUTPUT;
      pre.classList.toggle('is-empty', !text);
    }
    if (els.btnCopy) { els.btnCopy.disabled = !text; }
    updateDownload();
  }

  function renderStats() {
    var box = els.stats;
    if (!box) { return; }
    clearNode(box);
    var result = state.result;
    if (!result || !result.ok || !result.lines || !result.lines.length) { return; }

    var units = 0;
    var original = 0;
    var interpolated = 0;
    result.lines.forEach(function (line) {
      (line.words || []).forEach(function (w) {
        units += 1;
        if (w && w.source === 'original') { original += 1; }
        else { interpolated += 1; }
      });
    });

    function addChip(label, cls) {
      var span = document.createElement('span');
      span.className = 'chip' + (cls ? ' ' + cls : '');
      span.textContent = label;
      box.appendChild(span);
    }

    var lineCount = result.lines.length;
    var unitSingular = state.mode === 'syllable' ? 'Silbe' : 'Wort';
    var unitPlural = state.mode === 'syllable' ? 'Silben' : 'Wörter';
    addChip(lineCount + ' ' + (lineCount === 1 ? 'Zeile' : 'Zeilen'));
    addChip(units + ' ' + (units === 1 ? unitSingular : unitPlural));
    addChip(interpolated + ' interpoliert', 'chip-accent');
    addChip(original + ' original');
  }

  function renderWarnings() {
    var card = els.warningsCard;
    var list = els.warningsList;
    if (!card || !list) { return; }
    clearNode(list);

    var items = [];
    var result = state.result;

    if (result && result.errors && result.errors.length) {
      result.errors.forEach(function (msg) {
        items.push({ text: String(msg || 'Unbekannter Fehler.'), error: true });
      });
    }

    (state.notices || []).forEach(function (msg) {
      if (msg) { items.push({ text: String(msg), error: false }); }
    });

    var docWarnings = (state.doc && state.doc.warnings) || [];
    docWarnings.forEach(function (msg) {
      items.push({ text: String(msg || ''), error: false });
    });

    if (result && result.warnings && result.warnings.length) {
      result.warnings.forEach(function (w) {
        if (!w) { return; }
        var reason = String(w.reason || w.message || '');
        var line = null;
        if (w.lineId !== undefined && w.lineId !== null) {
          var lines = result.lines || [];
          for (var i = 0; i < lines.length; i++) {
            if (lines[i].id === w.lineId) { line = lines[i]; break; }
          }
        }
        var text = reason;
        if (line && line.index) {
          text = 'Zeile ' + line.index + ': ' + reason;
        } else if (w.lineText) {
          text = '„' + String(w.lineText) + '“: ' + reason;
        }
        if (text) { items.push({ text: text, error: false }); }
      });
    }

    if (!items.length) {
      card.classList.add('hidden');
      return;
    }

    items.forEach(function (item) {
      var li = document.createElement('li');
      li.className = 'warn-item' + (item.error ? ' warn-error' : '');
      li.textContent = item.text;
      list.appendChild(li);
    });
    card.classList.remove('hidden');
  }

  /* ---------- rendering: line list ---------- */

  function lineIsEdited(line) {
    return (line.words || []).some(function (w, i) {
      return i > 0 && w.source === 'original';
    });
  }

  function renderLineList() {
    var list = els.lineList;
    var empty = els.linesEmpty;
    if (!list) { return; }
    clearNode(list);

    var result = state.result;
    var lines = (result && result.ok && result.lines) || [];

    if (!lines.length) {
      if (empty) { empty.classList.remove('hidden'); empty.classList.add('visible'); }
      return;
    }
    if (empty) { empty.classList.add('hidden'); empty.classList.remove('visible'); }

    var frag = document.createDocumentFragment();
    lines.forEach(function (line) {
      var li = document.createElement('li');
      li.className = 'line-row';

      var btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'line-item';
      btn.dataset.lineIndex = String(line.index);
      if (state.activeLineIndex === line.index) { btn.classList.add('is-active'); }

      var no = document.createElement('span');
      no.className = 'line-no';
      no.textContent = safeFormat(line.timeMs);

      var txt = document.createElement('span');
      txt.className = 'line-text';
      txt.textContent = String(line.text || '');

      var edited = lineIsEdited(line);
      var st = document.createElement('span');
      st.className = 'line-state' + (edited ? ' is-edited' : '');
      st.textContent = edited ? 'angepasst' : 'auto';

      var arrow = document.createElement('span');
      arrow.className = 'line-arrow';
      arrow.setAttribute('aria-hidden', 'true');
      arrow.textContent = '›';

      btn.appendChild(no);
      btn.appendChild(txt);
      btn.appendChild(st);
      btn.appendChild(arrow);
      li.appendChild(btn);
      frag.appendChild(li);
    });
    list.appendChild(frag);
  }

  /* ---------- audio helpers ---------- */

  function audioReady() {
    return !!(els.audio && state.audioUrl);
  }

  function revokeAudioUrl() {
    if (state.audioUrl) {
      try { URL.revokeObjectURL(state.audioUrl); } catch (e) { /* ignore */ }
      state.audioUrl = null;
    }
  }

  function songDurationMs() {
    var a = els.audio;
    if (a && isFinite(a.duration) && a.duration > 0) { return a.duration * 1000; }
    return 0;
  }

  function setAudioSource(file) {
    var a = els.audio;
    if (a) {
      try { if (!a.paused) { a.pause(); } } catch (e) { /* ignore */ }
    }
    revokeAudioUrl();
    state.pendingSeekMs = null;
    state.pendingPlay = false;
    try {
      state.audioUrl = URL.createObjectURL(file);
    } catch (e) {
      state.audioUrl = null;
      showToast('Audiodatei konnte nicht geöffnet werden.', true);
      return;
    }
    state.songName = file.name || 'Song';
    if (a) {
      a.src = state.audioUrl;
      try { a.load(); } catch (e) { /* ignore */ }
      applyPlaybackRate();
    }
  }

  function removeAudio() {
    var a = els.audio;
    stopTicker();
    state.pendingSeekMs = null;
    state.pendingPlay = false;
    revokeAudioUrl();
    if (a) {
      try { if (!a.paused) { a.pause(); } } catch (e) { /* ignore */ }
      a.removeAttribute('src');
      try { a.load(); } catch (e) { /* ignore */ }
    }
    state.songName = '';
    state.songMeta = null;
    state.songFormat = '';
    if (els.songInput) { els.songInput.value = ''; }
    if (els.songInfo) { els.songInfo.classList.add('hidden'); }
    updatePlayState();
  }

  function updatePlayState() {
    var a = els.audio;
    var playing = !!(a && audioReady() && !a.paused && !a.ended);
    if (els.btnPlaySpan) { els.btnPlaySpan.textContent = playing ? 'Pause' : 'Ausschnitt abspielen'; }
    if (els.btnLoopToggle) { els.btnLoopToggle.setAttribute('aria-pressed', state.loop ? 'true' : 'false'); }
  }

  function applyPlaybackRate() {
    var a = els.audio;
    var rate = Number(state.rate);
    if (!isFinite(rate) || rate <= 0) { rate = 1; }
    if (a) {
      try { a.defaultPlaybackRate = rate; } catch (e) { /* ignore */ }
      try { a.playbackRate = rate; } catch (e) { /* ignore */ }
    }
  }

  function setPlaybackRateFromUi() {
    var v = els.playbackRate ? Number(els.playbackRate.value) : 1;
    state.rate = (isFinite(v) && v > 0) ? v : 1;
    applyPlaybackRate();
  }

  function currentPosMs() {
    var a = els.audio;
    if (!a || !audioReady() || a.readyState < 1) {
      return state.span ? state.span.startMs : 0;
    }
    return a.currentTime * 1000;
  }

  function applyPendingAudio() {
    var a = els.audio;
    if (!a || !audioReady() || a.readyState < 1) { return; }
    if (state.pendingSeekMs !== null && state.pendingSeekMs !== undefined) {
      var ms = state.pendingSeekMs;
      state.pendingSeekMs = null;
      try { a.currentTime = Math.max(0, ms / 1000); } catch (e) { /* ignore */ }
    }
    if (state.pendingPlay) {
      state.pendingPlay = false;
      playSpan();
    }
  }

  function pauseAudio() {
    var a = els.audio;
    if (!a) { return; }
    try { if (!a.paused) { a.pause(); } } catch (e) { /* ignore */ }
    updatePlayState();
  }

  /* ---------- song info / metadata ---------- */

  function setLyricsBadge(text, cls) {
    if (!els.songLyricsBadge) { return; }
    els.songLyricsBadge.className = 'badge ' + (cls || 'badge-neutral');
    els.songLyricsBadge.textContent = String(text || '');
  }

  function updateSongInfo() {
    if (!els.songInfo) { return; }
    var hasSong = !!state.audioUrl;
    els.songInfo.classList.toggle('hidden', !hasSong);
    if (!hasSong) { return; }
    var meta = state.songMeta || {};
    var title = meta.title ? String(meta.title) : baseName(state.songName);
    if (els.songTitle) { els.songTitle.textContent = title; }
    var parts = [];
    if (meta.artist) { parts.push(String(meta.artist)); }
    if (meta.album) { parts.push(String(meta.album)); }
    if (state.songFormat) { parts.push(String(state.songFormat).toUpperCase()); }
    var dur = songDurationMs();
    if (dur > 0) { parts.push(safeFormat(dur)); }
    if (els.songMeta) { els.songMeta.textContent = parts.join(' · '); }
  }

  function readFileBuffer(file, done) {
    var settled = false;
    function finish(buf) {
      if (settled) { return; }
      settled = true;
      done(buf);
    }
    try {
      if (file && typeof file.arrayBuffer === 'function') {
        file.arrayBuffer().then(function (buf) { finish(buf); }, function () { finish(null); });
        return;
      }
    } catch (e) { /* fall through to FileReader */ }
    try {
      var fr = new FileReader();
      fr.onload = function () { finish(fr.result); };
      fr.onerror = function () { finish(null); };
      fr.readAsArrayBuffer(file);
    } catch (e2) {
      finish(null);
    }
  }

  function lrcWithMeta(lrcText, meta) {
    var out = String(lrcText || '').replace(/^\uFEFF/, '').trim();
    var prefix = [];
    if (meta && meta.title && !/^\[ti:.*\]\s*$/mi.test(out)) {
      prefix.push('[ti:' + String(meta.title).replace(/[\r\n]+/g, ' ') + ']');
    }
    if (meta && meta.artist && !/^\[ar:.*\]\s*$/mi.test(out)) {
      prefix.push('[ar:' + String(meta.artist).replace(/[\r\n]+/g, ' ') + ']');
    }
    return prefix.length ? prefix.join('\n') + '\n' + out : out;
  }

  function onSongPicked() {
    var file = els.songInput && els.songInput.files && els.songInput.files[0];
    if (!file) { return; }
    var token = ++state.songToken;

    closeEditorInternal();
    state.notices = [];

    // A new song invalidates lines that were auto-imported from the previous song.
    if (state.lrcAutoFilled) {
      if (els.lrcInput) { els.lrcInput.value = ''; }
      state.doc = null;
      state.result = null;
      state.lrcAutoFilled = false;
      if (els.manualLrc) { els.manualLrc.open = false; }
    }

    state.songMeta = null;
    state.songFormat = '';
    setAudioSource(file);

    if (els.songInfo) { els.songInfo.classList.remove('hidden'); }
    setLyricsBadge('Lese Metadaten …', 'badge-neutral');
    updateSongInfo();
    renderAll();

    readFileBuffer(file, function (buffer) {
      if (token !== state.songToken) { return; }
      var meta = null;
      var failed = false;
      try {
        if (A && typeof A.readMetadata === 'function') {
          if (buffer) { meta = A.readMetadata(buffer); } else { failed = true; }
        } else {
          failed = true;
        }
      } catch (e) {
        meta = null;
        failed = true;
      }
      applySongMeta(token, meta, failed);
    });
  }

  function applySongMeta(token, meta, failed) {
    if (token !== state.songToken) { return; }
    state.songMeta = meta || null;
    state.songFormat = (meta && meta.format) ? meta.format : '';
    updateSongInfo();

    var extra = (meta && meta.warnings && meta.warnings.length) ? meta.warnings.slice() : [];
    var kind = meta && meta.lyricsKind;
    var lyrics = (meta && meta.lyrics) ? String(meta.lyrics).trim() : '';

    if (failed) {
      setLyricsBadge('Metadaten nicht lesbar', 'badge-neutral');
      state.notices = ['Metadaten konnten nicht gelesen werden. Der Song lässt sich trotzdem abspielen.'];
      renderWarnings();
      return;
    }

    if (kind === 'lrc' && lyrics) {
      setLyricsBadge('Synced Lyrics übernommen', 'badge-original');
      if (els.lrcInput) { els.lrcInput.value = lrcWithMeta(lyrics, meta); }
      state.lrcAutoFilled = true;
      if (els.manualLrc) { els.manualLrc.open = false; }
      runInterpolate({ silent: true, keepNotices: false });
      state.notices = extra.slice();
      renderWarnings();
      if (state.result && state.result.ok) {
        var n = state.result.lines.length;
        showToast(n + (n === 1 ? ' Zeile' : ' Zeilen') + ' aus den Metadaten übernommen.');
      }
      return;
    }

    if (kind === 'plain' && lyrics) {
      setLyricsBadge('Songtext ohne Zeitstempel', 'badge-interpolated');
      if (els.lrcInput) { els.lrcInput.value = lyrics; }
      state.lrcAutoFilled = true;
      if (els.manualLrc) { els.manualLrc.open = true; }
      closeEditorInternal();
      state.doc = null;
      state.result = null;
      state.notices = ['Songtext aus den Metadaten hat keine Zeitstempel. Ergänze [mm:ss.xx] vor jeder Zeile und interpoliere.'].concat(extra);
      renderAll();
      return;
    }

    setLyricsBadge('Keine Lyrics in den Metadaten', 'badge-neutral');
    state.notices = ['Keine Lyrics in den Metadaten gefunden. Du kannst eine LRC von Hand einfügen.'].concat(extra);
    renderWarnings();
  }

  /* ---------- rendering: line editor ---------- */

  function getActiveLine() {
    if (state.activeLineIndex === null) { return null; }
    return findLine(state.activeLineIndex);
  }

  function nextUnsetIndex(line) {
    var words = (line && line.words) || [];
    for (var i = 1; i < words.length; i++) {
      if (words[i].source !== 'original') { return i; }
    }
    return -1;
  }

  function updateSpanUi(posMs) {
    var s = state.span;
    if (!s) { return; }
    var dur = Math.max(1, s.endMs - s.startMs);
    var clamped = clamp(posMs, s.startMs, s.endMs);
    if (els.spanProgress) {
      els.spanProgress.value = String(Math.round(1000 * (clamped - s.startMs) / dur));
    }
    if (els.spanTime) {
      els.spanTime.textContent = safeFormat(clamped) + ' / ' + safeFormat(s.endMs);
    }
  }

  function updateCurrentChip(posMs) {
    if (!els.lineWords) { return; }
    var line = getActiveLine();
    if (!line) { return; }
    var chips = els.lineWords.querySelectorAll('.word-chip');
    var words = line.words || [];
    for (var i = 0; i < chips.length; i++) {
      var w = words[i];
      if (!w) { continue; }
      var cur = posMs >= w.startMs && posMs < w.endMs;
      if (cur) { chips[i].classList.add('is-current'); }
      else { chips[i].classList.remove('is-current'); }
    }
  }

  function tickPlayback() {
    var a = els.audio;
    var s = state.span;
    if (!a || !s) { return; }
    var pos = a.currentTime * 1000;
    if (pos >= s.endMs) {
      if (state.loop) {
        try { a.currentTime = s.startMs / 1000 + 0.001; } catch (e) { /* ignore */ }
        pos = s.startMs;
      } else {
        try {
          a.pause();
          a.currentTime = s.endMs / 1000;
        } catch (e) { /* ignore */ }
        pos = s.endMs;
      }
    }
    updateSpanUi(pos);
    updateCurrentChip(pos);
  }

  function stopTicker() {
    if (state.rafId !== null) {
      try { window.cancelAnimationFrame(state.rafId); } catch (e) { /* ignore */ }
      state.rafId = null;
    }
  }

  function startTicker() {
    stopTicker();
    function step() {
      state.rafId = null;
      if (state.activeLineIndex === null || !state.span) { return; }
      tickPlayback();
      var a = els.audio;
      if (a && !a.paused && !a.ended) {
        state.rafId = window.requestAnimationFrame(step);
      }
    }
    state.rafId = window.requestAnimationFrame(step);
  }

  function playSpan() {
    var line = getActiveLine();
    var s = state.span;
    if (!line || !s) { return; }
    var a = els.audio;
    if (!a || !audioReady()) {
      showToast('Kein Song geladen.', true);
      return;
    }
    if (a.readyState < 1) {
      state.pendingSeekMs = s.startMs + 1;
      state.pendingPlay = true;
      return;
    }
    if (a.currentTime < s.startMs / 1000 - 0.001 || a.currentTime >= s.endMs / 1000 - 0.02) {
      try { a.currentTime = s.startMs / 1000 + 0.001; } catch (e) { /* ignore */ }
    }
    try {
      var p = a.play();
      if (p && typeof p.then === 'function') { p.catch(function () { /* aborted or blocked */ }); }
    } catch (e) { /* ignore */ }
    updatePlayState();
    startTicker();
  }

  function renderLineEditor() {
    var line = getActiveLine();
    if (!line || !state.span) {
      if (els.lineEditor) { els.lineEditor.classList.add('hidden'); }
      return;
    }
    var s = state.span;
    var ready = audioReady();
    if (els.lineEditor) { els.lineEditor.classList.remove('hidden'); }
    if (els.lineEditorRange) {
      els.lineEditorRange.textContent = 'Ausschnitt ' + safeFormat(s.startMs) + ' – ' + safeFormat(s.endMs);
    }
    if (els.lineEditorText) { els.lineEditorText.textContent = String(line.text || ''); }

    state.tapCursor = nextUnsetIndex(line);
    var pos = ready ? currentPosMs() : s.startMs;

    var box = els.lineWords;
    if (box) {
      clearNode(box);
      var frag = document.createDocumentFragment();
      (line.words || []).forEach(function (w, i) {
        var b = document.createElement('button');
        b.type = 'button';
        b.className = 'word-chip';
        b.dataset.wordIndex = String(i);
        if (i === 0) { b.classList.add('is-fixed'); }
        else if (w.source === 'original') { b.classList.add('is-manual'); }
        if (i === state.tapCursor) { b.classList.add('is-next'); }
        if (pos >= w.startMs && pos < w.endMs) { b.classList.add('is-current'); }
        b.setAttribute('aria-label', 'Wort ' + (i + 1) + ': ' + String(w.text || '') + ', Start ' + safeFormat(w.startMs));

        var t = document.createElement('span');
        t.className = 'word-chip-text';
        t.textContent = String(w.text || '');
        var tm = document.createElement('span');
        tm.className = 'word-chip-time';
        tm.textContent = safeFormat(w.startMs);
        b.appendChild(t);
        b.appendChild(tm);
        frag.appendChild(b);
      });
      box.appendChild(frag);
    }

    if (els.btnPlaySpan) { els.btnPlaySpan.disabled = !ready; }
    if (els.btnLoopToggle) { els.btnLoopToggle.disabled = !ready; }
    if (els.btnTap) { els.btnTap.disabled = !ready; }
    if (els.spanProgress) { els.spanProgress.disabled = !ready; }

    if (els.lineEditorHint) {
      els.lineEditorHint.textContent = ready
        ? 'Starte den Ausschnitt und tippe auf „Wort setzen“, sobald das nächste Wort beginnt. Tippe ein Wort direkt an, um es neu zu setzen.'
        : 'Kein Song geladen: Der Ausschnitt kann nicht abgespielt werden. Nutze „Reset (diese Zeile)“ oder die Tabelle unten.';
    }

    updatePlayState();
    updateSpanUi(pos);
  }

  function openEditor(lineIndex) {
    var line = findLine(lineIndex);
    if (!line) { return; }
    var words = line.words || [];
    if (!words.length) {
      showToast('Diese Zeile hat keine Wörter.');
      return;
    }
    pauseAudio();
    stopTicker();
    state.activeLineIndex = line.index;
    state.span = { startMs: line.timeMs, endMs: words[words.length - 1].endMs };
    state.tapCursor = nextUnsetIndex(line);

    if (els.lineEditor) { els.lineEditor.classList.remove('hidden'); }
    renderLineEditor();
    renderLineList();

    if (els.lineEditor && els.lineEditor.scrollIntoView) {
      try { els.lineEditor.scrollIntoView({ behavior: 'smooth', block: 'nearest' }); }
      catch (e) { try { els.lineEditor.scrollIntoView(); } catch (e2) { /* ignore */ } }
    }

    if (audioReady()) {
      var a = els.audio;
      if (a && a.readyState >= 1) {
        try { a.currentTime = state.span.startMs / 1000 + 0.001; } catch (e) { /* ignore */ }
        renderLineEditor();
      }
      playSpan();
    } else {
      updatePlayState();
    }
  }

  function closeEditorInternal() {
    pauseAudio();
    stopTicker();
    state.activeLineIndex = null;
    state.span = null;
    state.tapCursor = 1;
    state.pendingPlay = false;
    state.pendingSeekMs = null;
    if (els.lineEditor) { els.lineEditor.classList.add('hidden'); }
    if (els.lineWords) { clearNode(els.lineWords); }
  }

  function closeEditor() {
    closeEditorInternal();
    renderAll();
  }

  /* ---------- line editor actions ---------- */

  function afterLineEdit() {
    renderLineEditor();
    renderLineList();
    renderOutput();
    renderStats();
    renderTable();
  }

  function setWordStartAtAudio(line, wordIndex) {
    var s = state.span;
    if (!s) { return { ok: false, error: 'Kein Ausschnitt aktiv.' }; }
    var a = els.audio;
    var raw = (a && a.readyState >= 1) ? a.currentTime * 1000 : s.startMs;
    var posMs = roundTo10(clamp(raw, s.startMs, s.endMs - 10));
    return C.setWordTime(state.result, line.index, wordIndex, 'start', C.formatTime(posMs));
  }

  function tapWord() {
    var line = getActiveLine();
    var s = state.span;
    if (!line || !s) { return; }
    if (!audioReady()) {
      showToast('Kein Song geladen.', true);
      return;
    }
    var idx = nextUnsetIndex(line);
    if (idx < 0) {
      showToast('Alle Wörter sind gesetzt. Tippe ein Wort direkt an, um es neu zu setzen.');
      return;
    }
    var res;
    try {
      res = setWordStartAtAudio(line, idx);
    } catch (err) {
      res = { ok: false, error: 'Zeit konnte nicht gesetzt werden: ' + (err && err.message ? err.message : String(err)) };
    }
    if (!res || !res.ok) {
      showToast((res && res.error) || 'Zeit konnte nicht gesetzt werden.', true);
      return;
    }
    afterLineEdit();
  }

  function handleChipClick(ev) {
    var target = ev.target;
    var chip = target && target.closest ? target.closest('.word-chip') : null;
    if (!chip) { return; }
    var line = getActiveLine();
    if (!line || !state.span) { return; }
    var idx = parseInt(chip.dataset.wordIndex, 10);
    if (!isFinite(idx)) { return; }
    if (idx === 0) {
      showToast('Das erste Wort beginnt mit dem Zeilen-Timestamp.');
      return;
    }
    if (!audioReady()) {
      showToast('Kein Song geladen.', true);
      return;
    }
    var res;
    try {
      res = setWordStartAtAudio(line, idx);
    } catch (err) {
      res = { ok: false, error: 'Zeit konnte nicht gesetzt werden: ' + (err && err.message ? err.message : String(err)) };
    }
    if (!res || !res.ok) {
      showToast((res && res.error) || 'Zeit konnte nicht gesetzt werden.', true);
      return;
    }
    afterLineEdit();
  }

  function mergeLineWarnings(oldWarnings, lineId, freshWarnings, freshLineId) {
    var out = (oldWarnings || []).filter(function (w) {
      return !w || w.lineId !== lineId;
    });
    (freshWarnings || []).forEach(function (w) {
      if (w && w.lineId === freshLineId) { out.push(w); }
    });
    return out;
  }

  function redistributeLine() {
    var line = getActiveLine();
    if (!line || !state.doc || !state.result || !state.result.ok) { return; }
    var fresh;
    try {
      fresh = C.interpolate(state.doc, { mode: state.mode });
    } catch (e) {
      fresh = null;
    }
    if (!fresh || !fresh.ok) {
      showToast('Verteilen nicht möglich.', true);
      return;
    }
    var freshLine = null;
    for (var i = 0; i < fresh.lines.length; i++) {
      if (fresh.lines[i].index === line.index) { freshLine = fresh.lines[i]; break; }
    }
    if (!freshLine) {
      showToast('Zeile nicht gefunden.', true);
      return;
    }
    var copy = {
      id: line.id,
      index: freshLine.index,
      timeMs: freshLine.timeMs,
      text: freshLine.text,
      words: freshLine.words.map(function (w) {
        return { text: w.text, startMs: w.startMs, endMs: w.endMs, source: w.source };
      })
    };
    var pos = state.result.lines.indexOf(line);
    if (pos < 0) { return; }
    state.result.lines[pos] = copy;
    state.result.warnings = mergeLineWarnings(state.result.warnings, line.id, fresh.warnings, freshLine.id);
    recountStats(state.result);

    state.span = { startMs: copy.timeMs, endMs: copy.words[copy.words.length - 1].endMs };
    state.tapCursor = nextUnsetIndex(copy);
    renderLineEditor();
    renderLineList();
    renderWarnings();
    renderOutput();
    renderStats();
    renderTable();
    showToast('Zeile zurückgesetzt – du kannst neu tippen.');
  }

  function resetAllTimings() {
    if (!state.doc || !state.result || !state.result.ok) {
      showToast('Noch keine Zeilen zum Zurücksetzen.', true);
      return;
    }
    var fresh;
    try {
      fresh = C.interpolate(state.doc, { mode: state.mode });
    } catch (e) {
      fresh = null;
    }
    if (!fresh || !fresh.ok) {
      showToast('Zurücksetzen nicht möglich.', true);
      return;
    }
    state.result = fresh;
    var line = getActiveLine();
    if (line) {
      var words = line.words || [];
      state.span = { startMs: line.timeMs, endMs: words.length ? words[words.length - 1].endMs : line.timeMs };
      state.tapCursor = nextUnsetIndex(line);
    }
    renderAll();
    showToast('Alle Zeiten zurückgesetzt – du kannst neu tippen.');
  }

  function togglePlaySpan() {
    var a = els.audio;
    if (!audioReady()) {
      showToast('Kein Song geladen.', true);
      return;
    }
    if (a && !a.paused && !a.ended) {
      pauseAudio();
    } else {
      playSpan();
    }
  }

  /* ---------- rendering: timestamp table ---------- */

  function makeTimeInput(field, lineIndex, wordIndex, valueMs, readOnly, wordLabel) {
    var input = document.createElement('input');
    input.type = 'text';
    input.className = 'time-input';
    input.setAttribute('inputmode', 'decimal');
    input.setAttribute('autocomplete', 'off');
    input.setAttribute('autocapitalize', 'off');
    input.setAttribute('spellcheck', 'false');
    input.value = safeFormat(valueMs);
    input.dataset.formatted = input.value;
    input.dataset.field = field;
    input.setAttribute('aria-label', (field === 'start' ? 'Start' : 'Ende') + ', Zeile ' + lineIndex + ', ' + wordLabel);
    if (readOnly) {
      input.readOnly = true;
      input.classList.add('time-fixed');
      input.title = 'Kommt aus dem Zeilen-Timestamp';
    }
    return input;
  }

  function renderTable() {
    var body = els.timingBody;
    var table = els.timingTable;
    var empty = els.tableEmpty;
    if (!body) { return; }

    var scrollTop = els.tableWrap ? els.tableWrap.scrollTop : 0;
    clearNode(body);

    var result = state.result;
    var lines = (result && result.ok && result.lines) || [];
    var unitWord = state.mode === 'syllable' ? 'Silbe' : 'Wort';

    if (!lines.length) {
      if (table) { table.classList.add('hidden'); }
      if (empty) { empty.classList.remove('hidden'); empty.classList.add('visible'); }
      return;
    }

    if (table) { table.classList.remove('hidden'); }
    if (empty) { empty.classList.add('hidden'); empty.classList.remove('visible'); }

    var frag = document.createDocumentFragment();
    lines.forEach(function (line, linePos) {
      var words = line.words || [];
      words.forEach(function (word, wordPos) {
        var tr = document.createElement('tr');
        if (wordPos === 0) {
          tr.classList.add('line-start');
          if (linePos > 0) { tr.classList.add('line-gap'); }
        }
        tr.dataset.lineIndex = String(line.index);
        tr.dataset.wordIndex = String(wordPos);

        var tdLine = document.createElement('td');
        tdLine.className = 'cell-line';
        tdLine.textContent = wordPos === 0 ? String(line.index) : '';
        tr.appendChild(tdLine);

        var tdWord = document.createElement('td');
        tdWord.className = 'cell-word';
        tdWord.textContent = String(word.text || '');
        tr.appendChild(tdWord);

        var tdStart = document.createElement('td');
        tdStart.className = 'cell-time';
        tdStart.appendChild(makeTimeInput('start', line.index, wordPos, word.startMs, wordPos === 0, unitWord + ' ' + (wordPos + 1)));
        tr.appendChild(tdStart);

        var tdEnd = document.createElement('td');
        tdEnd.className = 'cell-time';
        tdEnd.appendChild(makeTimeInput('end', line.index, wordPos, word.endMs, false, unitWord + ' ' + (wordPos + 1)));
        tr.appendChild(tdEnd);

        var tdSource = document.createElement('td');
        tdSource.className = 'cell-source';
        var badge = document.createElement('span');
        var isOriginal = word.source === 'original';
        badge.className = 'badge ' + (isOriginal ? 'badge-original' : 'badge-interpolated');
        badge.textContent = isOriginal ? 'original' : 'interpoliert';
        tdSource.appendChild(badge);
        tr.appendChild(tdSource);

        frag.appendChild(tr);
      });
    });

    body.appendChild(frag);
    if (els.tableWrap) { els.tableWrap.scrollTop = scrollTop; }
  }

  function renderAll() {
    renderOutput();
    renderStats();
    renderWarnings();
    renderLineList();
    renderTable();
    if (state.activeLineIndex !== null) { renderLineEditor(); }
    else if (els.lineEditor) { els.lineEditor.classList.add('hidden'); }
  }

  /* ---------- table editing ---------- */

  function refreshLineRows(lineIndex) {
    var body = els.timingBody;
    if (!body) { return; }
    var line = findLine(lineIndex);
    if (!line) { return; }
    var rows = body.querySelectorAll('tr[data-line-index="' + lineIndex + '"]');
    for (var i = 0; i < rows.length; i++) {
      var tr = rows[i];
      var wi = parseInt(tr.dataset.wordIndex, 10);
      var word = (line.words || [])[wi];
      if (!word) { continue; }
      var inputs = tr.querySelectorAll('.time-input');
      for (var j = 0; j < inputs.length; j++) {
        var input = inputs[j];
        if (input.readOnly) { continue; }
        var field = input.dataset.field;
        var val = safeFormat(field === 'start' ? word.startMs : word.endMs);
        input.value = val;
        input.dataset.formatted = val;
        input.classList.remove('invalid');
      }
      tr.classList.remove('row-error');
      var badge = tr.querySelector('.badge');
      if (badge) {
        var isOriginal = word.source === 'original';
        badge.className = 'badge ' + (isOriginal ? 'badge-original' : 'badge-interpolated');
        badge.textContent = isOriginal ? 'original' : 'interpoliert';
      }
    }
  }

  function handleTimeChange(input) {
    if (!input || !state.result || !state.result.ok) { return; }
    var tr = input.closest ? input.closest('tr') : null;
    if (!tr) { return; }
    var lineIndex = parseInt(tr.dataset.lineIndex, 10);
    var wordIndex = parseInt(tr.dataset.wordIndex, 10);
    var field = input.dataset.field === 'end' ? 'end' : 'start';
    if (!isFinite(lineIndex) || !isFinite(wordIndex)) { return; }
    if (field === 'start' && wordIndex === 0) {
      // fixed by the line timestamp
      input.value = input.dataset.formatted || input.value;
      return;
    }

    var res;
    try {
      res = C.setWordTime(state.result, lineIndex, wordIndex, field, String(input.value || '').trim());
    } catch (err) {
      res = { ok: false, error: 'Zeit konnte nicht gesetzt werden: ' + (err && err.message ? err.message : String(err)) };
    }

    if (!res || !res.ok) {
      input.classList.add('invalid');
      tr.classList.add('row-error');
      showToast((res && res.error) || 'Ungültige Zeit. Format: mm:ss.xx', true);
      if (input._revertTimer) { window.clearTimeout(input._revertTimer); }
      input._revertTimer = window.setTimeout(function () {
        input._revertTimer = null;
        if (!document.body.contains(input)) { return; }
        input.value = input.dataset.formatted || input.value;
        input.classList.remove('invalid');
        tr.classList.remove('row-error');
      }, 1600);
      return;
    }

    if (input._revertTimer) {
      window.clearTimeout(input._revertTimer);
      input._revertTimer = null;
    }

    // Edits can move neighbours: refresh the whole line's rows in place (keeps focus stable).
    refreshLineRows(lineIndex);
    renderOutput();
    renderStats();
    renderLineList();
    if (state.activeLineIndex === lineIndex) {
      var line = getActiveLine();
      if (line && line.words && line.words.length) {
        state.span = { startMs: line.timeMs, endMs: line.words[line.words.length - 1].endMs };
        renderLineEditor();
      }
    }
  }

  /* ---------- main actions ---------- */

  function runInterpolate(opts) {
    opts = opts || {};
    try {
      if (!C) {
        showToast('Der Rechenkern (ELRCCore) wurde nicht geladen.', true);
        return;
      }
      var lrcText = els.lrcInput ? els.lrcInput.value : '';
      if (!String(lrcText).trim()) {
        if (els.manualLrc) { els.manualLrc.open = true; }
        showToast('Bitte füge zuerst eine LRC mit Zeilen-Timestamps ein.', true);
        if (els.lrcInput) { try { els.lrcInput.focus(); } catch (e) { /* ignore */ } }
        return;
      }
      var mode = els.timingMode && els.timingMode.value === 'syllable' ? 'syllable' : 'word';
      state.mode = mode;

      var doc = C.parse(lrcText);
      var result = C.interpolate(doc, { mode: mode });

      state.doc = doc;
      state.result = result;
      if (!opts.keepNotices) { state.notices = []; }
      closeEditorInternal();
      renderAll();

      if (!result || !result.ok) {
        var msg = (result && result.errors && result.errors.length) ? result.errors[0] : 'Interpolation nicht möglich.';
        showToast(msg, true);
      }
    } catch (err) {
      showToast('Unerwarteter Fehler: ' + (err && err.message ? err.message : String(err)), true);
    }
  }

  function loadSample() {
    try {
      if (!C || typeof C.makeSample !== 'function') {
        showToast('Kein Beispiel verfügbar.', true);
        return;
      }
      var sample = C.makeSample() || {};
      if (els.lrcInput) { els.lrcInput.value = sample.lrc || ''; }
      state.lrcAutoFilled = false;
      if (els.manualLrc) { els.manualLrc.open = false; }
      if (els.timingMode) { els.timingMode.value = 'word'; }
      runInterpolate({ silent: true });
      if (!state.result || !state.result.ok) {
        showToast('Beispiel konnte nicht interpoliert werden.', true);
      } else {
        showToast('Demo geladen und interpoliert.');
      }
    } catch (err) {
      showToast('Beispiel konnte nicht geladen werden: ' + (err && err.message ? err.message : String(err)), true);
    }
  }

  function clearAll() {
    closeEditorInternal();
    if (els.lrcInput) { els.lrcInput.value = ''; }
    if (els.timingMode) { els.timingMode.value = 'word'; }
    if (els.manualLrc) { els.manualLrc.open = false; }
    state.doc = null;
    state.result = null;
    state.mode = 'word';
    state.output = '';
    state.notices = [];
    state.lrcAutoFilled = false;
    state.songToken += 1;
    removeAudio();
    setLyricsBadge('', 'badge-neutral');
    renderAll();
    showToast('Alles geleert.');
  }

  function legacyCopy(text) {
    var ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.position = 'fixed';
    ta.style.top = '-1000px';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.select();
    ta.setSelectionRange(0, text.length);
    var ok = false;
    try { ok = document.execCommand('copy'); } catch (e) { ok = false; }
    document.body.removeChild(ta);
    if (ok) { showToast('In die Zwischenablage kopiert.'); }
    else { showToast('Kopieren ging nicht. Markiere den Text und kopiere ihn von Hand.', true); }
  }

  function copyOutput() {
    if (!state.output) {
      showToast('Noch keine Ausgabe zum Kopieren.', true);
      return;
    }
    var text = state.output;
    if (navigator.clipboard && typeof navigator.clipboard.writeText === 'function') {
      try {
        navigator.clipboard.writeText(text).then(function () {
          showToast('In die Zwischenablage kopiert.');
        }, function () {
          legacyCopy(text);
        });
      } catch (e) {
        legacyCopy(text);
      }
    } else {
      legacyCopy(text);
    }
  }

  /* ---------- events ---------- */

  if (els.songInput) { els.songInput.addEventListener('change', onSongPicked); }
  if (els.btnInterpolate) { els.btnInterpolate.addEventListener('click', function () { runInterpolate(); }); }
  if (els.btnSample) { els.btnSample.addEventListener('click', loadSample); }
  if (els.btnClear) { els.btnClear.addEventListener('click', clearAll); }
  if (els.btnCopy) { els.btnCopy.addEventListener('click', copyOutput); }

  if (els.btnDownload) {
    els.btnDownload.addEventListener('click', function (ev) {
      if (!state.output) {
        ev.preventDefault();
        showToast('Noch keine Ausgabe zum Herunterladen.', true);
      }
    });
  }

  if (els.lineList) {
    els.lineList.addEventListener('click', function (ev) {
      var target = ev.target;
      var btn = target && target.closest ? target.closest('.line-item') : null;
      if (!btn) { return; }
      var idx = parseInt(btn.dataset.lineIndex, 10);
      if (!isFinite(idx)) { return; }
      openEditor(idx);
    });
  }

  if (els.btnCloseEditor) { els.btnCloseEditor.addEventListener('click', closeEditor); }
  if (els.btnPlaySpan) { els.btnPlaySpan.addEventListener('click', togglePlaySpan); }
  if (els.btnLoopToggle) {
    els.btnLoopToggle.addEventListener('click', function () {
      state.loop = !state.loop;
      updatePlayState();
    });
  }
  if (els.spanProgress) {
    els.spanProgress.addEventListener('input', function () {
      var s = state.span;
      var a = els.audio;
      if (!s || !a || !audioReady()) { return; }
      var v = Number(els.spanProgress.value);
      if (!isFinite(v)) { v = 0; }
      var targetMs = s.startMs + (clamp(v, 0, 1000) / 1000) * (s.endMs - s.startMs);
      try { a.currentTime = targetMs / 1000; } catch (e) { /* ignore */ }
      updateSpanUi(targetMs);
      updateCurrentChip(targetMs);
    });
  }
  if (els.btnTap) { els.btnTap.addEventListener('click', tapWord); }
  if (els.btnRedistribute) { els.btnRedistribute.addEventListener('click', redistributeLine); }
  if (els.btnResetAll) { els.btnResetAll.addEventListener('click', resetAllTimings); }
  if (els.playbackRate) { els.playbackRate.addEventListener('change', setPlaybackRateFromUi); }
  if (els.lineWords) { els.lineWords.addEventListener('click', handleChipClick); }

  if (els.audio) {
    els.audio.addEventListener('loadedmetadata', function () {
      applyPlaybackRate();
      applyPendingAudio();
      updateSongInfo();
      if (state.activeLineIndex !== null) { updateSpanUi(currentPosMs()); }
    });
    els.audio.addEventListener('durationchange', updateSongInfo);
    els.audio.addEventListener('play', function () {
      updatePlayState();
      startTicker();
    });
    els.audio.addEventListener('pause', function () {
      stopTicker();
      updatePlayState();
    });
    els.audio.addEventListener('ended', function () {
      stopTicker();
      updatePlayState();
    });
    els.audio.addEventListener('error', function () {
      if (!audioReady() || state.activeLineIndex === null) { return; }
      showToast('Die Audiodatei konnte nicht abgespielt werden.', true);
      stopTicker();
      updatePlayState();
    });
  }

  if (els.timingBody) {
    els.timingBody.addEventListener('change', function (ev) {
      var target = ev.target;
      if (target && target.classList && target.classList.contains('time-input')) {
        handleTimeChange(target);
      }
    });
    els.timingBody.addEventListener('keydown', function (ev) {
      var target = ev.target;
      if (!target || !target.classList || !target.classList.contains('time-input')) { return; }
      if (ev.key === 'Enter') {
        ev.preventDefault();
        target.blur();
      }
    });
  }

  function onTextareaKeydown(ev) {
    if ((ev.ctrlKey || ev.metaKey) && ev.key === 'Enter') {
      ev.preventDefault();
      runInterpolate();
    }
  }
  if (els.lrcInput) { els.lrcInput.addEventListener('keydown', onTextareaKeydown); }

  document.addEventListener('keydown', function (ev) {
    var editorOpen = !!(els.lineEditor && !els.lineEditor.classList.contains('hidden'));
    if (!editorOpen) { return; }
    if (ev.key === 'Escape' || ev.key === 'Esc') {
      closeEditor();
      return;
    }
    if (ev.key === ' ' || ev.key === 'Spacebar' || ev.code === 'Space') {
      var t = ev.target;
      var tag = (t && t.tagName) ? String(t.tagName).toUpperCase() : '';
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || tag === 'BUTTON' || tag === 'A') { return; }
      if (t && t.isContentEditable) { return; }
      ev.preventDefault();
      tapWord();
    }
  });

  window.addEventListener('pagehide', function () {
    revokeDownloadUrl();
    stopTicker();
    revokeAudioUrl();
  });

  // initial empty state
  renderAll();
})();
