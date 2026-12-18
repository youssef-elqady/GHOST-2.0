# GHOST frontend standard v2

The file that governs every screen in `frontend/`. Written to be committed as `docs/frontend/FRONTEND_STANDARD.md`.
Version 2, 17 December 2026. Supersedes the 70-rule v1 of the same day and every earlier UI note, prompt or chat instruction.

What v2 is: the same standard with his nine amendments of 17 Dec 06:43 applied in the text, not annotated beside it. Where a rule was reversed, the old rule is gone and the new one is written in its place. The change table is a separate file; this file stands on its own.

What v2 adds beyond the amendments, because two of them demanded real work: a complete colour system for light and dark with measured contrast (section 2), a column contract for every one of the 30 table components in the repo (Appendix A), and the measured state of the cashier hardware against the width floor (Appendix B).

A pull request that breaks a rule here is a defect, not a style preference.

---

## 0. Scope and precedence

- **R1.** This standard governs every screen in `frontend/`, staff and admin, light and dark, at every verified width.
- **R2.** Precedence when two things disagree: this file, then `tokens.css`, then the component, then the page. A page never overrides a token.
- **R3.** A rule may be broken only by a written decision recorded in this file, with the reason and the date. Not in a comment, not in a chat.

## 1. Non-negotiables

- **R4.** Colour comes from the token set in section 2 and nowhere else: no hex, `rgb()`, `hsl()` or Tailwind colour utility outside the `:root` and `.dark` blocks in `globals.css`. The identity is the warm charcoal and gold one he named on 17 Dec: gold is the brand mark and the accent, charcoal is the dark ground, and both themes are defined and contrast-checked rather than pinned to two values.
- **R5.** Fonts: Noto Sans Arabic for all text, Inter for all figures, both self-hosted in `/public/fonts`. No web font request at runtime.
- **R6.** Widths. Design at 1366×768. Verify at 1280×720, 1366×768, 1536×864, 1600×900 and 1920×1080. The floor is 1280 CSS px *until the cashier machine is measured*; it is a dated line in Appendix B, not a permanent decision, and it moves when the measurement arrives. Nothing is designed below the floor.
- **R7.** Arabic only in the interface. No English label reaches a user, including codes such as `OwnerCollection` or `StockPurchase`.
- **R8.** No horizontal scroll anywhere, at any width from the floor up.
- **R9.** No side drawers. Detail is a full page or a centred dialog.
- **R10.** Default theme is light. Dark is a choice through the toggle.

## 2. Colour

His ninth point: pinning a gold and a green is not a colour review. This section is the review, as tokens with measured ratios. Every ratio below was computed from the hex values with the WCAG relative-luminance formula, not estimated.

### 2.1 Roles

- **R71.** A colour exists only as one of these roles. A new need gets an existing role, not a new value: `canvas`, `surface`, `surface-raised`, `surface-sunken`, `surface-hover`, `hairline`, `border`, `border-strong`, `ink`, `ink-secondary`, `ink-muted`, `action`, `action-soft`, `brand-gold`, `green`, `green-soft`, `warning`, `warning-soft`, `danger`, `danger-soft`, `info`, `info-soft`, `focus-ring`, `chart-1` to `chart-4`, plus the sidebar trio.
- **R72.** Light values. The anchors are measured from his own decision file of 16 Dec (`DOC-20261216-WA0037`, pages 4-10): page `#F4F6F7`, card `#FFFFFF`, border `#D3DCE1`, ink `#17232D`, action amber `#8A5A00`, green `#147653`, amber-soft `#FDF3E0`, green-soft `#E6F2EC`. That file holds three layout directions (A Instrument, B Reading Room, C Single Question) which share one palette: the values below are the palette, and no direction's density is adopted from it (direction A sets 11-12px type, which R18 does not allow). The neutral ground stays the product's warm off-white `#F5F5F3` rather than his file's cool grey, because he named the warm identity as one of the things he is keeping; everything that carries meaning takes his measured value.

| Role | Light | Ratio it has to pass |
| --- | --- | --- |
| canvas | `#F5F5F3` | none |
| surface (card) | `#FFFFFF` | 1.09 step from canvas |
| surface-sunken (table head, track) | `#EDEDE7` | decorative only |
| surface-hover | `#FAFAF7` | decorative only |
| hairline (divider inside a card) | `#E4E4DD` | 1.28 on card |
| border (container edge) | `#D5D5CC` | 1.35 on canvas, 1.48 on card |
| border-strong (table header rule, control outline) | `#C9C8BE` | 1.68 on card |
| ink | `#161616` | 16.58 on canvas, 18.10 on card |
| ink-secondary | `#4B4B45` | 8.04 / 8.78 |
| ink-muted | `#6A6A63` | 4.99 / 5.45 |
| action (links, text buttons, active accent) | `#8A5A00` | 5.43 / 5.93 |
| action-soft | `#FDF3E0` | ink on it 16.44 |
| brand-gold (mark, hero rule, large figures only) | `#B48A36` | 3.17, large text and marks only, never body text |
| green (primary fill, positive figures) | `#147653` | 5.61 on card, white on it 5.61 |
| green-soft | `#E6F2EC` | ink on it 15.75 |
| warning | `#8A5A00` | 5.93; warning-soft `#FDF3E0` |
| danger | `#C63C3C` | 5.11; danger-soft `#FBE9E9` (ink 15.45) |
| info | `#3477C8` | 4.55; info-soft `#E9F1FA` (ink 15.88) |
| focus-ring | `#8A5A00` | 5.93 |
| sidebar ground / text / muted | `#181817` / `#F6F4EE` (16.16) / `#A2A19B` | gold on sidebar 5.61 |

- **R73.** Dark values. Charcoal ground, warm off-white text, muted gold accent. The identity he kept, re-measured rather than assumed.

| Role | Dark | Ratio |
| --- | --- | --- |
| canvas | `#0E0E0D` | none |
| surface (card) | `#171715` | 1.08 step from canvas |
| surface-raised (dialog, popover) | `#20201D` | decorative |
| surface-sunken | `#121211` | decorative |
| hairline | `#2C2C28` | 1.28 on card |
| border | `#38352E` | 1.58 on canvas, 1.47 on card |
| border-strong | `#4A463C` | 1.91 on card |
| ink | `#F7F5EF` | 17.72 on canvas, 16.47 on card |
| ink-secondary | `#C9C5BA` | 10.41 on card |
| ink-muted | `#A2A19B` | 6.93 on card, 7.46 on canvas |
| action | `#D2A858` | 8.11 |
| action-soft | `#302716` | ink on it 13.49 |
| brand-gold | `#D2A858` | 8.11 |
| green | `#36C36B` | 7.84; dark ink `#0B0B0A` on it 8.60 |
| green-soft | `#112D1B` | ink on it 13.61 |
| warning | `#E1A83A` | 8.43; warning-soft `#342A15` |
| danger | `#EF6969` | 5.89; danger-soft `#351818` (ink 14.87) |
| info | `#70A8EB` | 7.26; info-soft `#17273A` (ink 13.88) |
| focus-ring | `#D2A858` | 8.11 |

- **R74.** Text contrast: 4.5:1 for every text at 12-14px, 3:1 for text at 20px and above or at 600 weight and above. Measured against the surface the text actually sits on, not against white.
- **R75.** Non-text contrast, 3:1 minimum: form control outlines, focus rings, chart series, state dots, toggle tracks, selected-row indicator. A decorative hairline is exempt.
- **R76.** A container boundary (a card, a panel, a dialog) is identified by either a surface step of at least 1.05 plus a hairline of at least 1.20, or by a border of at least 3.0. Never by a shadow. This is the rule that answers the question he was asked on page 13 of his own file (3:1 border against a 1.28:1 colour difference): the answer is the surface step, and the hairline exists to make the edge crisp at 1x, not to carry the signal. If he prefers a 3:1 border on light cards, the border token changes to `#8C8B80` and every card edge in the product thickens visually; that is his call, recorded here when he makes it.
- **R77.** Gold has two jobs and they are different colours. `brand-gold` (`#B48A36` light, `#D2A858` dark) is the mark, the active nav indicator, the hero underline and figures at 20px and up. `action` (`#8A5A00` light, `#D2A858` dark) is every clickable word, link and text button. Body text is never brand gold: at 12-14px it measures 3.17 and fails.
- **R78.** States are four pairs, never a bare hex: `green/green-soft`, `warning/warning-soft`, `danger/danger-soft`, `info/info-soft`. A soft fill always carries ink text on it (never white, never the state colour as text on its own soft fill at 12px unless it clears 4.5).
- **R79.** Charts: at most four series, always in the order `chart-1 green`, `chart-2 danger`, `chart-3 info`, `chart-4 brand-gold`. Two adjacent series must differ by at least 40° of hue or 1.5:1 of luminance, so the chart survives greyscale and the common colour-vision deficiencies. Red and gold are 40° apart and must never be adjacent; the fixed order keeps them apart. Measured, light: green 5.61, red 5.11, blue 4.55, gold 3.17 against the card; dark: 7.84, 5.89, 7.26, 8.11.
- **R80.** Dark is not an inversion. Surfaces are charcoal steps (`#0E0E0D` → `#171715` → `#20201D`), text is warm off-white, gold is the accent, and every pair is re-measured in dark rather than inherited. A light-theme value used in dark is a defect even when it looks acceptable.

## 3. Tokens

- **R11.** Spacing is one of 2, 4, 8, 12, 16, 24, 32, 48. 2px exists only between an icon and its label.
- **R12.** Padding inside a card is 16, or 20 for a large card. Nothing else.
- **R13.** Radius is 8 (controls, chips), 12 (cards, dialogs) or 999 (pills). Table cells and rows have none.
- **R14.** Lines have three roles, all 1px: `hairline` for dividers inside a card and between table rows, `border` for a container edge, `border-strong` for the rule under a table header and the outline of a form control. No fourth line colour.
- **R15.** Shadows are for overlays only: dialogs, popovers, dropdowns, the command palette. Cards have a border and no shadow.
- **R16.** Focus is 2px `focus-ring` at 2px offset, on every focusable element, visible in both themes.
- **R17.** Controls are 40px, 36px in dense panels. Never a third height.

## 4. Type and numerals

- **R18.** Font sizes: 12, 13, 14, 16, 20, 28. Nothing else. Nothing below 12.
- **R19.** Line height 1.7 for 12 to 14px, 1.35 for 16px and up, 1.5 for numeric-only cells.
- **R20.** Weights: 400 body, 500 labels and table headers, 600 titles and hero numbers, 700 only the brand mark.
- **R21.** `letter-spacing: 0` on Arabic. Only a Latin-only string may be spaced, at 1px maximum.
- **R22.** Every figure is Inter with `font-variant-numeric: tabular-nums`, `direction: ltr`, `unicode-bidi: isolate`.
- **R23.** Precision belongs to the column, not to a global rule. Money shows the value's own fraction: a whole amount prints with no decimals (`1,250`), a fractional one prints its decimals (`1,250.50`). The ceiling per kind of column is: money 2 decimals (the stored `decimal(18,2)`), unit cost 4 (stored `decimal(18,4)`), quantity 3 (stored `decimal(18,3)`), percentage 1. Rounding is display-only and never touches arithmetic, a total, or a stored value. Thousands separator `,`, minus `U+2212`, currency in the column header and never in the cell. This is what `lib/amount-shape.ts` already does for money; the standard now says it, and extends it to cost and quantity columns.
- **R24.** No abbreviated numbers: `1,250` not `1.2k`, `1,250,000` not `1.25M`.
- **R25.** A sign gutter of 14px sits before the digits, so digits do not move when a value goes negative.
- **R26.** Dates are written in Arabic with a Western-digit day and year, for example 17 ديسمبر 2026. Times are 24-hour, one format across the product.
- **R27.** Text that can overflow is truncated with `text-overflow: ellipsis` and `min-width: 0` on its grid or flex parent. Text never pushes a table wider than its container.

## 5. Layout and the height ladder

- **R28.** Shell: sidebar 252, topbar 72, page gutter 32, content max-width 1400.
- **R29.** Content width by verified width: 1280 → 964, 1366 → 1050, 1536 → 1220, 1600 → 1284, 1920 → 1400 (capped). Design tables and cards against 1050 and prove them at 964. Appendix A states, table by table, what fits 964 and what does not.
- **R30.** Page header: title 20/600, one line of context 12/`ink-muted`, 24 above, 16 below. No eyebrow, no greeting.
- **R31.** The vertical budget is a ladder, because the verified heights differ by up to 360px:

| Verified height | Topbar | Header | Filter | Gaps | KPI strip | Chart card | Bottom | Total | Slack |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 720 | 72 | 84 | 32 | 32 | 88 | 352 | 24 | 684 | 36 |
| 768 | 72 | 84 | 32 | 32 | 88 | 400 | 24 | 732 | 36 |
| 864 | 72 | 84 | 32 | 32 | 88 | 448 | 24 | 780 | 84 |
| 900 | 72 | 84 | 32 | 32 | 88 | 480 | 24 | 812 | 88 |
| 1080 | 72 | 84 | 32 | 32 | 88 | 600 | 24 | 932 | 148 |

- **R32.** The chart card takes its height from the ladder and its plot is card height minus 88 (title, legend, axis furniture). At 720 the plot is 264, at 768 it is 312. Axis labels and legend are visible without scrolling at every height in the ladder. Below 720 nothing is designed; that is the floor's job.
- **R33.** A screen that needs more than one screenful scrolls the page, never an inner box.
- **R34.** Cards in a row are equal height. Grid children get `min-width: 0`.

## 6. Tables

- **R35.** One table component, `components/ui/data-table.tsx`, extended with sorting, pagination, a totals row, selection and the states in section 8. A page supplies column definitions and nothing else; a page never writes table markup of its own. The component's current `priority: 'low'` auto-hide below 1024px is removed: it is exactly the hidden-data behaviour R42 forbids.
- **R36.** Density is chosen once per page: 32 compact, 36 standard, 52 two-line. Never mixed on one page.
- **R37.** Header 40px, 12/600/`ink-muted`, `canvas` fill, `border-strong` bottom rule.
- **R38.** Cells 13px, `padding-block 8`, `padding-inline 12`, 16 on the outer edges.
- **R39.** Sticky header. Its border is drawn with `box-shadow: inset 0 -1px 0` so it does not scroll away.
- **R40.** Numeric columns: fixed width 120 (money) or 88 (quantity), `text-align: end`, tabular figures, sign gutter.
- **R41.** Column budget at 1050: ID 56, date 88, status 96, actions 72, money 120, quantity 88, the rest `1fr` with `min-width: 120`. At 964 the same budget holds; the difference comes out of the `1fr` columns, never out of a numeric column.
- **R42.** No table hides information to fit. Every table has a column contract with three lists: **essential** (always visible at 964 and up), **movable** (moves to the row's detail page, or to a second line inside the same row), and **second-line** (a value shown under the primary value in the same cell at 964 and moved to its own column at 1366 and up). A table that does not fit 964 loses only columns declared movable, and the acceptance test proves each movable value is still reachable in one click from its row. Appendix A holds the contract for all 30 table components. Adding a column without adding it to the contract fails review.
- **R43.** No zebra rows. Hover is `color-mix(in srgb, var(--green-soft) 60%, transparent)`.
- **R44.** Footer 44px: count on the start edge, pages on the end edge, 32px buttons.
- **R45.** Row click opens the full page. A row may expand in place only for read-only detail, with an arrow, per his 1 Dec preference.
- **R46.** Detail-heavy content goes behind an arrow or a tab, never stacked open in the list.
- **R81.** Every table in the repo has a row in Appendix A before it is migrated. A table without a row cannot ship, and a migration that changes a contract's essential list needs his approval on that row.

## 7. Forms, actions and confirmations

- **R47.** One field per row. Label 12/500, 6px gap, control 40, error 12/`danger` under the field with 4px gap.
- **R48.** Helper text is allowed, and in a confirmation dialog for a financial or sensitive action it is required (R82). Outside a dialog it is one line at most, 12/`ink-muted`, and only where it prevents a mistake. A placeholder is never a label.
- **R49.** Amount fields are 40px like every other field, tabular, no spinners.
- **R50.** Errors appear next to the field and the page scrolls to the first one.
- **R51.** Actions are ranked, not singular. On a screen with operational work, every core action the person needs is visible at once, in one fixed order: primary (the one action the screen exists for) → secondary (the other operations, all of them, same shape) → destructive (last, separated by a 16px gap, in `danger`). One primary per region, the screen or the footer of a dialog, never two primaries side by side. Gold is identity; it is never a second primary. On the cashier screen the primary is the pay action and the secondary row is the four operations (add products, pause, end, transfer), each with the same weight, so none of them can be mistaken for the pay button.
- **R82.** A confirmation for a financial or sensitive action states four things before the button: the action in a verb, the exact amount that will be committed at its column precision, the effect (what changes, and what cannot be undone), and the target (device, session, person, drawer). The buttons are named after the action (`تأكيد التحصيل`, `إلغاء الجلسة`), never `OK`/`موافق`. Explanatory text is expected here; a bare "are you sure" is a defect.
- **R83.** One number, one source. A hero figure, the sentence under it, the KPI card and the table footer on the same screen must all be the same number; a footer totals its own visible columns; a total that covers more than the visible page says so. This is the defect his own decision file records on page 11 (hero 1,607, sentence 1,594, footer a third figure, caused by a gross-versus-net revenue mismatch), turned into a rule.

## 8. States, per component type

- **R52.** Loading matches the component. Table: skeleton rows at the page's density, at most 8 and never more than the rows the page will show. KPI card: a skeleton block the size of the figure, no shimmer. Chart: the axes and the gridlines drawn, no fake bars. Form: controls disabled, the submit button carries the spinner. Whole page: the shell stays, the content area shows skeletons. A panel with under three rows shows nothing.
- **R53.** Empty matches the component. Table: one sentence and one action in the table body, 13/`ink-muted`, no illustration. KPI card: an em dash where the number goes and one line saying why. Chart: R55. Page: one sentence and one action.
- **R54.** Error matches the component. Field: at the field. Table: one row-spanning notice with a retry, the header stays. Card: the card keeps its box, one line and a retry. Page: one notice bar at the top of the content. One failed panel never becomes a full-page error.
- **R55.** A chart with no data keeps its ladder height, a dashed 1px `border`, and one centred sentence.
- **R84.** Each screen declares, in its row of the capture manifest, which data states it is captured in: short, long, empty, full. A screen that cannot be seeded in all four says which one it cannot and why.

## 9. Charts

- **R56.** Recharts only. One `ChartCard` component whose height comes from the R31 ladder and whose plot is height minus 88.
- **R57.** Series colours come from `chart-1` to `chart-4`, in that order. Four series maximum.
- **R58.** No gradients, no drop shadows, bar radius 2 maximum, horizontal gridlines only.
- **R59.** Axis ticks 12/`ink-muted`, y-axis 44 wide, x-axis 28 tall, tooltip 12 with tabular figures.
- **R60.** One hero number per dashboard, 28/600. Three secondary numbers, 20/600. Not four equal cards.

## 10. Direction and Arabic

- **R61.** `dir="rtl"` on `html`. All insets and rules use logical properties: `padding-inline`, `margin-inline`, `inset-inline`, `border-inline-start`, `text-align: start|end`.
- **R62.** `left`, `right`, `margin-left`, `margin-right`, `padding-left`, `padding-right` are not used in new CSS. Existing ones are converted as their file is touched.
- **R63.** Icons that imply direction (back, next, chevrons) are mirrored in RTL. Icons that do not (a printer, a bin) are not.
- **R64.** Numbers and codes stay left-to-right inside the right-to-left line, isolated with `unicode-bidi: isolate`.

## 11. Verification

- **R65.** A screen is done when it has the matrix, not one image: four widths (1280×720, 1366×768, 1600×900, 1920×1080) plus 1536×864, two themes, and the four data states declared in R84. That is 40 images per screen from `e2e/ui-capture/capture.spec.ts`, which already loops the widths; the states are the new work. The harness produces the matrix; nobody captures by hand. He reviews 1366 in both themes; the rest is the gate.
- **R66.** A screen is done when `document.scrollWidth === document.clientWidth` at every width in the matrix, in both themes, in all four data states.
- **R67.** A screen is done when the CSS audit passes: no off-scale font size, no colour literal outside the `:root`/`.dark` blocks, no `!important`, no `overflow-x: auto` in a table container, no fourth radius, no `priority: 'low'` auto-hide, no spacing value outside the scale.
- **R68.** A screen is done when its table row heights match its chosen density within 1px, its header is 40px, and its chart bottom is at or above the fold height for that width (720, 768, 864, 900, 1080).
- **R69.** A screen is done when every visible label is Arabic and every figure is tabular.
- **R70.** A screen is done when the computed `font-family` on `html` starts with `Noto Sans Arabic` and the computed `font-variant-numeric` on a money cell is `tabular-nums`.
- **R85.** The floor is a measured line, not a preference. Appendix B records the machine, the resolution, the Windows scaling and the resulting CSS width, with the date it was measured. Until it is measured the floor is 1280 and the 1280 tier is verified but not designed for. Re-measure when the venue machine or its monitor changes.

## Definition of done, in one list

1. Tokens only. No raw px for spacing, radius, type, height or colour.
2. One colour system, both themes, every pair measured and passing R74-R76.
3. One table component, one density per page, no sideways scroll, every column accounted for in its contract.
4. Noto Sans Arabic, Inter figures, tabular, sign gutter, precision per column.
5. The vertical budget holds on the ladder, chart included, at every verified height.
6. Arabic labels, no English; helper text only where R48 allows it.
7. Errors at the field, loading and empty matched to the component.
8. The full matrix captured and green, and the audit green.

## What caused the three rejections, so it does not happen again

| Rejection | Cause in the code | Rule that fixes it |
| --- | --- | --- |
| "Cluttered" | 124 of 141 font sizes are 12px, so there is no hierarchy | R18, R19, R20 |
| "Cluttered" | four table densities from four implementations | R35, R36, R37 |
| "Colours drifted" | a second green and gold in `--admin-*` used 89 times | R4, R71-R80 |
| "Colours drifted" | gold at 3.17 and green at 3.92 used as body text | R74, R77 |
| "Not the font in my reference" | IBM Plex Sans Arabic self-hosted, no Inter | R5, R18, R22 |
| "Unprofessional" | three `overflow-x: auto` containers | R8, R42 |
| "Crowded" | 42px gutters and 18px cell padding at 1366 | R28, R29, R38 |

---

## Appendix A. The 30 table components, measured

Read from `wip/v2-restyle` on 17 Dec 2026. Thirty components contain 61 `<table>` elements, plus the unused `components/ui/data-table.tsx` primitive. The four live implementations in `globals.css` are `.table-row` (two densities), `.ui-table__row`, `.admin-data-table td` and `.admin-analytics-table td`; they are what R35 replaces.

Classes used below: **A** = list table, becomes the one DataTable with sorting and pagination. **B** = summary or totals table, becomes the DataTable's summary variant: no sorting, no pagination, money right-aligned, one totals row. **C** = sheet or print table, stays a literal table for print fidelity, exempt from the density ladder and bound by the type and money rules only. **D** = wide matrix, needs the essential/movable split in R42 before it can migrate.

Fits means: with the R41 budget, at 964 CSS px, without hiding an essential column.

| # | Component (route) | Table | Columns as built | Class | Fits 964 | Contract: movable → detail |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | `admin-attendance-day` (attendance, day card) | t1 | الاسم · اليومية · الحالة · سجّله · إجراء | B | yes | none |
| 2 | `admin-attendance` (attendance) | t1 | الوقت · الموظف · الحدث · التفاصيل · إجراءات | A | yes | none |
| 3 | `admin-attendance` | t2 | الموظف · مرات الدخول · أول دخول/آخر خروج · أيام العمل · ساعات العمل · بشيفت ١٢ ساعة · شيفتات · فواتير · المبيعات · مرتجعات · فرق الخزينة | D | no | مرات الدخول، أول/آخر خروج، بشيفت ١٢، فواتير، مرتجعات |
| 4 | `admin-attendance` | t3 | الموظف · الفتح · الإغلاق · المدة · الحالة · نقدية الفتح · المعدود · الفرق · فواتير · إجمالي المبيعات · إجراءات | D | no | المدة، نقدية الفتح، المعدود، فواتير |
| 5 | `admin-audit` (audit-logs) | t1 | الوقت · المستخدم · الإجراء · الكيان · إجراءات | A | yes | none |
| 6 | `admin-collections` (collections) | t1 | البند · المبلغ | B | yes | none |
| 7 | `admin-collections` | t2 | الفترة · المحصّل · مصروفات · مسحوبات العاملين · دفعات موردين · مشتريات مخزون · مرتجعات · الصافي · عن الفترة اللي قبلها | D | no (nine numeric columns = 1080 alone) | مسحوبات، دفعات موردين، مشتريات، مرتجعات |
| 8 | `admin-customers` (inside debts) | t1 | الاسم · التليفون · إجراءات | A | yes | none |
| 9 | `admin-debt-detail` (debts/[id]) | t1 | المصدر · التاريخ · المبلغ · المسدد · المتبقي | B | yes | none |
| 10 | `admin-debt-detail` | t2 | المصدر · المدفوع · المتبقي | B | yes | none |
| 11 | `admin-debt-detail` | t3 | المبلغ · الوقت · ملاحظة | B | yes | none |
| 12 | `admin-expenses` (expenses) | t1 | التاريخ · البند · المبلغ · المصدر · الموظف · ملاحظة | A | yes (6 columns, two flexible) | الموظف، ملاحظة → second line |
| 13 | `admin-expenses` | t2 | البند · العدد · الإجمالي | B | yes | none |
| 14 | `admin-expenses` | t3 | التاريخ · الموظف · المنتج · الكمية · سعر الوحدة · المبلغ · التكلفة علينا | D | no | الموظف، سعر الوحدة |
| 15 | `admin-ingredients` (ingredients) | t1 | الخامة · الوحدة · العبوة · المخزون · تكلفة الوحدة · تكلفة العبوة · تستخدم في | D | no | الوحدة، العبوة، تكلفة العبوة |
| 16 | `admin-ingredients` | t2 | المشروب · الكمية في الكوب · تكلفتها في الكوب | B | yes | none |
| 17 | `admin-intake-report` (inventory) | t1 | الموظف · عدد العمليات · الكمية · التكلفة | B | yes | none |
| 18 | `admin-intake-report` | t2 | المنتج · النوع · الموظف · عدد العمليات · الكمية · التكلفة | A | yes | none |
| 19 | `admin-manual-debts` (inside debts) | t1 | الاسم · المتبقي · الإجمالي · الحالة · إجراءات | A | yes | none |
| 20 | `admin-payables` (payables) | t1 | الشخص · دفع · اترد له · فاضل له | B | yes | none |
| 21 | `admin-payables` | t2 | اليوم · السبب · المبلغ · اترد · فاضل · الردّ | A | yes | none |
| 22 | `admin-payables` | t3 | اليوم · المبلغ · خرج من | B | yes | none |
| 23 | `admin-person-takes` (inside debts) | t1 | اليوم · اللي اتاخد · المبلغ · اتحصل · الباقي · الحالة | A | yes | none |
| 24 | `admin-products` (products) | t1 | المكوّن · الكمية في الكوب · تكلفته | B | yes | none |
| 25 | `admin-products` | t2 | الوقت · النوع · التغير · الرصيد بعد · السبب | A | yes | none |
| 26 | `admin-products` | t3 | الصنف · الكمية · سعر الوحدة | B | yes | none |
| 27 | `admin-profit` (profit) | t1 | الموظف · الصنف · الكمية · بسعر الستاف · التكلفة | A | yes | none |
| 28 | `admin-profit` | t2 | البند · القيمة · من أين | B | yes | none |
| 29 | `admin-profit` | t3 | النشاط · الإيراد · التكلفة المباشرة · الربح · الهامش | B | yes | none |
| 30 | `admin-profit` | t4 | البند · عدد الحركات · المبلغ · النسبة من المصروفات | B | yes | none |
| 31 | `admin-profit` | t5 | البند · إجمالي الفواتير · الشهور · شهريًا تقريبي | B | yes | none |
| 32 | `admin-profit` | t6 | الفئة · الوحدات · الإيراد · التكلفة · الربح · الهامش | B | yes | none |
| 33 | `admin-profit` | t7 | المنتج · الفئة · الوحدات · الإيراد · التكلفة · الربح · الهامش | D | no | الفئة، التكلفة |
| 34 | `admin-reports` (reports) | t1 | اليوم · الفواتير · الإيراد · ألعاب · منتجات | B | yes | none |
| 35 | `admin-reports` | t2 | الموظف · الفتح · الإغلاق · مدفوعات الموردين · سداد الديون · المتوقع · المعدود · الفرق | D | no | الفتح، الإغلاق، مدفوعات الموردين، سداد الديون |
| 36 | `admin-reports` | t3 | الجهاز · الجلسات · الساعات · الإيراد | B | yes | none |
| 37 | `admin-reports` | t4 | الجهاز · الموظف · بدأت · أُلغيت · ألغاها · السبب · وقت اللعب · المبلغ | D | no | الموظف، أُلغيت، ألغاها، السبب |
| 38 | `admin-reports` | t5 | الموظف · الشيفتات · الفواتير · الإيراد · المصروفات · المسحوبات · فروق الخزينة | A | yes (six numeric = 720, plus one name column) | none |
| 39 | `admin-reports` | t6 | الجهاز · عدد الجلسات · وقت الاستخدام | B | yes | none |
| 40 | `admin-sales` (sales) | t1 | الصنف · الكمية · سعر الوحدة · الإجمالي | B | yes | none |
| 41 | `admin-sales` | t2 | البند · الكمية · سعر الوحدة · الإجمالي | B | yes | none |
| 42 | `admin-settings` (settings) | t1 | الإعداد · الوصف · القيمة · الحدود · إجراءات | A | yes | none |
| 43 | `admin-settings` | t2 | الوقت · النوع · الحالة · الحجم · استغرق النسخ · استغرق التحقق · تم التحقق · ملاحظة | D | no | استغرق النسخ، استغرق التحقق، ملاحظة |
| 44 | `admin-shifts` (shifts) | t1 | الموظف · عدد الشيفتات · إجمالي ساعات العمل | B | yes | none |
| 45 | `admin-shifts` | t2 | الموظف · الفتح · الإغلاق · الحالة · مدة العمل · نقدية الفتح · المتوقع · المعدود · الفرق · المطابقة · إجراءات | D | no | مدة العمل، نقدية الفتح، المعدود، المطابقة |
| 46 | `admin-shifts` | t3 | الوقت · النوع · الاتجاه · المبلغ · التصنيف · السبب | A | yes | none |
| 47 | `admin-supplier-payments` (inside suppliers) | t1 | المورد · آجل · مدفوع · المستحق · سدادات · آخر سداد | A | yes | none |
| 48 | `admin-supplier-payments` | t2 | التاريخ · المبلغ · المصدر · ملاحظة · سجّله | A | yes | none |
| 49 | `admin-suppliers` (suppliers) | t1 | المورد · التوريدات · الكمية · الإجمالي · معتمد · بانتظار المراجعة · مرفوض · آخر توريد | D | no | التوريدات، الكمية |
| 50 | `admin-suppliers` | t2 | المنتج · الكمية · متوسط سعر الوحدة · أقل سعر · أعلى سعر · آخر سعر · آخر توريد · الإجمالي | D | no | أقل سعر، أعلى سعر، آخر توريد |
| 51 | `admin-suppliers` | t3 | التاريخ · الفاتورة · الموظف · الحالة · الأصناف · الإجمالي | A | yes | none |
| 52 | `admin-tasks` (tasks) | t1 | المهمة · الموظف · اليوم المطلوب · الحالة · ملاحظة الموظف | A | yes | none |
| 53 | `admin-users` (users-roles) | t1 | اسم المستخدم · الاسم · اسم الترحيب · الدور · الحالة · تغيير كلمة المرور عند الدخول · أُنشئ · إجراءات | D | no | اسم الترحيب، تغيير كلمة المرور، أُنشئ |
| 54 | `admin-withdrawal-labels` (inside collections) | t1 | البند · عدد المرات · الإجمالي | B | yes | none |
| 55 | `admin-workers` (workers) | t1 | المبلغ · الوقت · الكاشير · ملاحظة · السبب | A | yes | none |
| n/a | `admin-attendance` (cash-reconciliation) | n/a | route note, not a table: the same components as rows 2-4 render on the reconciliation route | n/a | n/a | same contract |
| 57 | `invoice-sheet` (POS, sale detail, print) | t1 | الصنف · العدد · السعر · الإجمالي | C | yes (print) | none |
| 58 | `invoices-panel` (POS) | t1 | الصنف · الكمية | C | yes | none |
| 59 | `product-card-sheet` (POS) | t1 | المكوّن · الكمية · الوحدة | C | yes | none |
| 60 | `receipt-test-sheet` (settings, printer test) | t1 | الصنف · العدد · السعر · الإجمالي | C | yes (print) | none |
| 61 | `staff-drinks` (staff) | t1 | الصنف · الكمية · سعر الوحدة · الإجمالي · الوقت | A | yes | none |
| 62 | `staff-worker-withdrawals` (staff) | t1 | الشخص · المبلغ · الوقت · ملاحظة | A | yes | none |

Reading the table: 13 of the 61 tables are class D, and every one of them is wide because it is a report, the eight-to-eleven-column management view. Those are exactly the tables where "fit the width" was previously solved by scrolling or by dropping a column silently. Under R42 they keep every column, and the four to five that leave the row are one click away on the row's detail page. No table in the repo loses a value; the other 48 fit at 964 as they are.

Two facts that came out of walking the repo, both relevant to the migration:

- `components/ui/data-table.tsx` exists, is complete enough to render, and **no page imports it**. The primitive was built and never adopted. Its `priority: 'low'` prop hides columns below 1024px, which is the exact behaviour his fourth amendment forbids, so the primitive is the right base and needs that prop removed before use.
- The four densities are not four designs; they are four accidents. `.table-row` alone has two different paddings in two rules (lines 176 and 229 of `globals.css`), which is why two lists on the same page can have different row heights.

## Appendix B. The cashier machine and the width floor

His seventh point asked for the venue's real resolutions before the 1280 floor is treated as final. What the record actually holds, as of 17 Dec 2026:

- **The machine is specified, not yet measured.** The list he sent the owner on 11 Dec asked for a business desktop (i5 8th gen or newer, 16 GB, 256 GB SSD, Windows 11) with a **1920×1080** screen, 24" or 27", no 4K. The minimum written into the deployment note is 1366×768. The case was to arrive at his home with Windows 11 preinstalled; the release had not been installed on real Windows as of 12 Dec. No memory record, and no observation, holds a measured resolution from the venue.
- **What his own screen renders.** `e2e/ui-capture/capture.spec.ts` records, in a comment, that 1536×864 is what a 1920×1080 screen renders at 125% Windows scaling, and the harness captures it for that reason. That is the closest thing to a measurement in the repo, and it is an assumption in a test file, not a reading from the machine.
- **The arithmetic that matters.** CSS pixels are not screen pixels: 1920×1080 at 100% → 1920 CSS, at 125% → 1536, at 150% → 1280. 1366×768 at 100% → 1366. 1280×720 is reached by a 1080p screen at 150%, or by a 1280×720 monitor, which is not what was specified. So 1280 is a *floor for safety*, not the expected case; the expected case on the specified machine is 1536, and the design width stays 1366.
- **What that implies for the minimum.** Keep 1280 as the verified floor and keep designing at 1366. Do not design for 1280: at 964 content px, 12 of the 62 tables must move columns to their detail page, and the sidebar has to become a 72px icon rail below 1366 to give the content 1144 instead of 964. Both are real design decisions, both are listed in the phase map as decisions he approves, and neither is worth taking before the machine is measured.
- **The one scenario that would break the floor.** The deployment note justifies the 1920 screen by saying the staff and admin windows open side by side. Two windows on 1920 CSS px are about 960 each, which is below every width in this standard. Today the staff window is kiosk full-screen and the admin window is a normal window, so side-by-side only happens when the cashier window is minimised. If he wants true side-by-side, that is a fourth width tier at ~960 and a separate design, not a smaller font. It needs his decision, and it is the first item in Appendix B's measurement step.

The measurement step, to be done on the machine itself: record the monitor's native resolution, the Windows display scaling, the resulting CSS width and height (`window.innerWidth/Height` in the app), and the admin window's default size. Those four numbers replace the 1280 line in R6 with a dated fact.

## Appendix C. The snippets that carry most of the change

Figures only in Inter, Arabic untouched, no network at runtime:

```css
@font-face {
  font-family: 'Inter Numerals';
  src: url('/fonts/Inter-400.woff2') format('woff2');
  font-weight: 400;
  font-display: swap;
  unicode-range: U+0025-002B, U+002C-002E, U+0030-0039, U+2212;
}

.num {
  font-family: var(--num-font);
  font-variant-numeric: tabular-nums;
  font-feature-settings: 'tnum' 1;
  direction: ltr;
  unicode-bidi: isolate;
  display: inline-flex;
  justify-content: flex-end;
  gap: 2px;
  min-width: 0;
}

.num__sign { width: var(--num-sign-w); text-align: end; }
```

A table row that cannot drift, in logical properties only:

```css
[data-table] th,
[data-table] td {
  padding-block: 8px;
  padding-inline: 12px;
  text-align: start;
  border-block-end: 1px solid var(--hairline);
}
[data-table] th { height: var(--row-h-head); border-block-end-color: var(--border-strong); }
[data-table] tr { height: var(--row-h); }
[data-table][data-density='compact'] tr { height: var(--row-h-compact); }
[data-table][data-density='two-line'] tr { height: var(--row-h-two-line); }
[data-table] th[data-num],
[data-table] td[data-num] { text-align: end; width: 120px; }
[data-table] thead th { position: sticky; top: 0; box-shadow: inset 0 -1px 0 var(--border-strong); }
```

## Appendix D. The gates

Three checks, all cheap, all in CI:

1. `frontend/scripts/css-audit.mjs` already exists and already budgets the numbers. It gains four failures: a colour literal outside `:root`/`.dark`, a `priority: 'low'` column auto-hide, a `font-size` outside the six steps, and a spacing value outside the scale.
2. `e2e/ui-capture/capture.spec.ts` already loops five viewports and already prints `scrollWidth`, `clientWidth`, `scrollHeight` and the count of overflowing elements per capture. It gains the data-state dimension (R84) and turns its printed numbers into assertions (R66).
3. A contrast script, node and no dependencies: reads the two token blocks from `globals.css`, computes every pair in R72-R73 and fails on any pair under R74-R76. This is the gate that stops the light theme drifting warm and the dark theme drifting into a different family, which is what happened between 5 and 16 December.

The Playwright spec then checks the rendered result: row heights, header height, chart bottom against the ladder, `font-family` and `font-variant-numeric` on real elements, and the number-consistency check in R83.
