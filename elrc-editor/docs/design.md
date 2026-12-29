# ELRC Studio — Design

## Intent
A warm "song-sheet on a desk" feel: cream paper background, ink typography, deep indigo as the action colour and coral as the timestamp highlight. The output pane is a dark ruled lyric sheet so the finished Enhanced-LRC file stands out and is easy to scan. Mobile-first; controls stack and become full-width buttons under 560px.

## Tokens (CSS custom properties on `:root`)
| Token | Light | Dark (`prefers-color-scheme: dark`) |
|---|---|---|
| `--bg` | `#f6f1e7` | `#15131d` |
| `--surface` | `#fffdf8` | `#1e1b2b` |
| `--surface-2` | `#f9f4ea` | `#262236` |
| `--ink` | `#1f1b2e` | `#f4f0e8` |
| `--muted` | `#6b6478` | `#a79fb8` |
| `--line` / `--line-strong` | `#e6dccb` / `#d3c6b0` | `#35304a` / `#4a4363` |
| `--accent` / `--accent-soft` | `#3b2fb3` / `#ece8ff` | `#8f82ff` / `#2d2752` |
| `--highlight` / `--highlight-soft` | `#e8603c` / `#fde8e0` | `#ff8a66` / `#3a2420` |
| `--ok` / `--ok-soft` (original) | `#1c7a52` / `#dff3e8` | `#5fd39c` / `#1b3329` |
| `--warn` / `--warn-soft` (interpoliert) | `#a35c00` / `#fdf0d5` | `#f2b24c` / `#3a2e17` |
| `--danger` / `--danger-soft` | `#b42318` / `#fde4e1` | `#ff8a7e` / `#3c1f1c` |
| `--code-bg` / `--code-ink` | `#211d33` / `#f3efe6` | `#100e18` / `#f3efe6` |
| `--focus` | `#e8603c` | `#ff8a66` |

Other tokens: `--radius` 16px, `--radius-sm` 10px, `--radius-pill` 999px, shadows `--shadow-sm` / `--shadow`, spacing `--space-1..6` (4/8/12/16/24/32px), fonts `--font-sans` / `--font-mono` (system stacks only), durations `--dur` 140ms, `--ease`.
No external fonts, no `@import`, no external URLs. The only inline URL is an SVG data URI for the select arrow.

## Layout
- `body > .app` (`.app`): max-width 1180px, flex column, gap `--space-5`.
- `header.top > .brand > .brand-mark + .brand-text (h1 + p.subtitle)`.
- `main.layout`: single column below 880px; two equal columns above. `.card-wide` spans both columns (`grid-column: 1 / -1`), so #warnings-card and #table-card are full width.
- `section.card`: surface, 1px `--line` border, radius, shadow, 24px padding, flex column with 16px gap. `h2` contains `span.step` (28px numbered circle, accent) + title text; `#warnings-card .step` is coral.
- Input card: `.field` (label `.field-label` + textarea, min-height 160px, mono), then `.controls` (dashed top divider): `.field.field-inline` with `select#timing-mode` (min 44px) + buttons `#btn-interpolate.btn.btn-primary`, `#btn-sample.btn.btn-ghost`, `#btn-clear.btn.btn-ghost`. On phones all buttons go full width.
- Output card: `.chips#stats` (`.chip`, accent variant `.chip-accent`), `pre.code-output` (dark ruled sheet, mono, `pre-wrap` + `overflow-wrap:anywhere`, min 240px / max 52vh, scrolls), `.actions` (`#btn-copy.btn.btn-primary`, `a#btn-download.btn.btn-ghost`).
- Warnings card (`#warnings-list > li.warn-item`): amber tinted card, coral step, each item has a round "!" badge.
- Table card: `.table-wrap` scrolls horizontally (table `min-width: 620px`); sticky `thead`; `tr.line-start` has a 2px top border. `.cell-line` holds line number and optional `.line-time` (coral). `.time-input` 108x38px mono centred; `.invalid` / `tr.row-error` show danger colours. `.badge.badge-original` green, `.badge.badge-interpolated` amber, `.badge.badge-line` indigo. `p.empty-state` is hidden by default and only shows with added class `.visible` (or `:not(.hidden)`); JS may toggle `hidden` on it.
- `footer.foot` centred small muted text; inline `code`/`kbd` styled.
- `#toast.toast` fixed bottom centre; add `.show` to display (opacity + 16px rise).

## Behaviour hooks the JS must use
- `.hidden` = `display:none !important`.
- Buttons: `disabled` attribute works; min-height 46px for touch.
- `tr.row-error` + `.time-input.invalid` mark bad timestamps.
- `.step` numbers are plain text inside `h2`; the warnings step is styled by card id (`#warnings-card`).
- `.code-output:empty::before` shows a placeholder; JS can just empty the `pre`.

## Accessibility & motion
- Global `:focus-visible` 3px `--focus` outline. Textareas/selects/inputs show an accent border + soft ring on `:focus`.
- Contrast: ink on surface > 12:1; muted on surface ≈ 5:1; white on accent ≈ 10:1; code ink on code bg > 12:1.
- `prefers-reduced-motion`: all transitions/animations reduced to ~0.
- `prefers-color-scheme: dark`: complete dark token set, same structure.
- Print: hides chrome, prints the lyric sheet on white.

## Responsive summary
| Width | Behaviour |
|---|---|
| < 560px | 1 column, 12px page padding, 16px card padding, full-width buttons, 44px brand mark, output max 40vh, toast becomes rounded box |
| 560–879px | 1 column, buttons auto width, select inline |
| ≥ 880px | 2 columns (input | output), wide cards span both, table fits without scroll |
