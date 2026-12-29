// Build script: inlines CSS, body markup and scripts into one self-contained HTML file.
// Usage: node elrc-editor/build.mjs
import { readFileSync, writeFileSync, copyFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const read = (name) => readFileSync(join(here, 'src', name), 'utf8');

const css = [read('style.css'), read('song.css')].join('\n');
const body = read('body.html');
const scripts = ['core.js', 'audio.js', 'app.js'].map(read);

// Guard against sequences that would close the inline blocks early.
const safe = (text, tag) => text.replace(new RegExp(`</${tag}`, 'gi'), `<\\/${tag}`);

const html = `<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="color-scheme" content="light dark">
<meta name="description" content="ELRC Studio: Enhanced-LRC-Editor mit Song-Ausschnitt, Wort-Timing, Interpolation und Export. Läuft offline im Browser.">
<title>ELRC Studio – Wort-Timing für LRC</title>
<style>
${safe(css, 'style')}
</style>
</head>
<body>
${body}
${scripts.map((s) => `<script>\n${safe(s, 'script')}\n</script>`).join('\n')}
</body>
</html>
`;

const out = join(here, '..', 'elrc-editor.html');
writeFileSync(out, html, 'utf8');
copyFileSync(out, join(here, '..', 'index.html'));
console.log(`Built ${out} (${Buffer.byteLength(html)} bytes)`);
