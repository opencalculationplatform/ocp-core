# OCP worksheet file format (`.ocp`, formerly `.engcal`)

An OCP worksheet is a ZIP archive, saved with the extension `.ocp`. Files saved before the
product was named Open Calculation Platform have the extension `.engcal`; the format is the
same, OCP opens and saves both, and the format id in `manifest.json` is still
`engcal-worksheet` so that every earlier version recognises the files. It is an open format:
you can unzip it and read or generate it with any tool. The reference implementation is
`src/OCP.Core/Persistence/WorksheetFile.cs`.

## Contents

| Entry            | Required | Purpose |
|------------------|----------|---------|
| `manifest.json`  | yes      | Identifies the format and its version |
| `worksheet.json` | yes      | Settings, page setup and regions |
| `images/<region id>.png`, `.jpg` or `.gif` | per picture | Version 3: the picture of an `image` region, stored as is (not compressed again) |
| anything else    | no       | Ignored; reserved for later versions |

All JSON is UTF-8 without a byte-order mark. Unknown fields are ignored, so a later
release can add optional fields without breaking older readers of the same version.

### `manifest.json`

```json
{
  "format": "engcal-worksheet",
  "version": 23,
  "generator": "EngCal"
}
```

- `format` must be `engcal-worksheet`.
- `version` is the format version, currently **30**. A reader refuses files with a version
  higher than it knows, and upgrades older ones (see Versions below).

### `worksheet.json`

```json
{
  "settings": {
    "unitPreset": "SI",
    "unitChoices": { "length": "mm", "force": "kN", "moment": "kN*m", "stress": "MPa" },
    "significantDigits": 4
  },
  "page": {
    "widthMm": 210,
    "heightMm": 297,
    "margins": { "topMm": 20, "bottomMm": 20, "leftMm": 20, "rightMm": 20 }
  },
  "regions": [
    { "id": "6f1c0e5d9a3b4c2e8f7a1b2c3d4e5f60", "kind": "text", "x": 40, "y": 40,
      "width": 320, "format": { "fontSize": 14, "bold": true },
      "content": "Simply supported beam — bending check" },
    { "id": "0b9e2d4c6a8f4e1d9c3b5a7f2e4d6c81", "kind": "math", "x": 40, "y": 100,
      "content": "b\\coloneq300mm" }
  ]
}
```

**settings** (optional; missing values take the defaults shown)

| Field               | Type    | Meaning |
|---------------------|---------|---------|
| `unitPreset`        | string  | The unit system results are shown in: `"SI"`, `"USCS"` or `"CGS"` (version 15; earlier versions had `"SI"` and `"Structural"`) |
| `unitChoices`       | object  | Version 15: units chosen per quantity over the system's, as typed after a result's `=`, by quantity: `length`, `area`, `volume`, `inertia`, `mass`, `time`, `force`, `line` (force per length), `moment`, `stress`, `weight` (unit weight), `density`, `velocity`, `acceleration`, `power`. At most 64, each at most 64 characters. A unit that cannot be read or measures something else is ignored. Absent: mm, mm², mm³, mm⁴, kN, kN/m, kN·m and MPa; `{}` for none |
| `significantDigits` | integer | Digits shown in results, 1–15 |
| `decimalPlaces` | integer | Version 8, optional: show results with this many decimals (0–15, trailing zeros dropped) instead of significant digits |
| `arrayOrigin` | integer | Version 8, optional: the index of the first element of a vector or matrix, 0 (default) or 1 |
| `showValues` | boolean | Version 27, optional: results show their formula with the values put in (σ = 45 kN·m / 300 cm³ = 150 MPa); omitted: false |

An unknown preset or an out-of-range digit count is replaced by the default, with a
warning shown to the user.

**titleBlock** (optional, omitted when empty; added in milestone 7): the fields printed
at the top of PDF reports. All are strings of at most 200 characters:
`project`, `title`, `reference`, `engineer`, `checker`, `revision`, `date`.

```json
"titleBlock": { "project": "Bridge A12", "title": "Deck beam", "reference": "C-104",
                "engineer": "A. Engineer", "checker": "B. Checker", "revision": "B", "date": "" }
```

Readers that predate this field ignore it, as they do any unknown field. Re-saving a
file in such a reader drops the title block.

**page** (added in version 2; always written): the paper the worksheet is laid out on.

| Field                  | Type   | Meaning |
|------------------------|--------|---------|
| `widthMm`, `heightMm`  | number | Paper size, 50 to 2000 mm. Default A4: 210 × 297 |
| `margins.topMm`, `bottomMm`, `leftMm`, `rightMm` | number | Margins, 0 or more; default 20 each. At least 20 mm of content must remain in each direction |

Missing values take the defaults. A page setup that cannot be used is replaced by A4
with 20 mm margins, with a warning shown to the user.

**regions**: up to 5000, each with:

| Field     | Type   | Meaning |
|-----------|--------|---------|
| `id`      | string | A GUID (32 hex digits); unique within the file |
| `kind`    | string | `"math"`, `"text"`, (version 3) `"image"`, (version 4) `"table"` or `"pagebreak"`, (version 5) `"plot"`, (version 6) `"solver"`, (version 7) `"foreign"`, (version 9) `"program"`, (version 10) `"excel"`, (version 11) `"section"`, (version 13) `"component"` or (version 17) `"sketch"` |
| `x`, `y`  | number | Top-left position, 0 to 1,000,000, in device-independent pixels (1/96 inch at 100 % zoom). Measured from the top-left corner of the page **content area** (inside the margins) of the first page; pages follow one another, so `y` runs on through the worksheet: page *n* (from 0) holds `y` from *n* × content height, and a region is on the page its top is on. A region may lie partly beyond the right margin |
| `width`, `height` | number | Optional, added in version 2: a size set by the user, 1 to 1,000,000 DIP (e.g. the wrapping width of a text region). Omitted when the region fits its content |
| `format`  | object | Optional, added in version 2: `fontSize` in points (4 to 96), `bold`, `italic`; version 3 adds `underline`, `fontFamily` (one of Segoe UI, Calibri, Cambria, Arial, Times New Roman, Georgia, Consolas), `color` (`#RRGGBB`), `align` (`left`, `center`, `right`) and `style` (`normal`, `heading1`, `heading2`); `evaluationOff` keeps a formula on the page without calculating it; version 24 adds `background` (`#RRGGBB`, a highlight behind any region) and `direction` (`rtl` or `ltr` for text; omitted, each paragraph runs as its first letter does). Omitted when default; each setting is omitted when default. Math regions use only the font size and colour |
| `image`   | string | Version 3, `image` regions only: the entry holding the picture, which must be `images/<this region's id>` with the extension of its type. `width` and `height` are required for pictures: the size it is shown at |
| `table`   | object | Version 4, `table` regions only (required for them): `cells`, an array of rows, each an array of strings (1 to 200 rows, 1 to 50 columns, every row the same length, at most 200 characters a cell); optional `name`, a variable name (letters, digits and `_`, starting with a letter); optional `header` (true when the first row holds column titles). A named table defines a matrix variable from its value cells, each of which must then be a number with an optional unit |
| `plot`    | object | Version 5, `plot` regions only (required for them): `mode` (`function` or `data`); for function plots `variable` (a name), `from`, `to` (expressions) and `samples` (2 to 1000); for data plots `xData` (an expression giving a vector); `series`, 1 to 6 objects with `expression` and an optional `label`; optional `title`, `xLabel`, `yLabel`; (version 18) optional `style` (`chart`, the default, or `diagram`: an engineering diagram, the area to a baseline filled and its largest, smallest and end values written) and `positiveBelow` (diagrams: positive values drawn below the baseline). (version 19) mode `parametric`: each series a curve with `x` (a formula of the variable) and its `expression` as y; each series an optional `style` (`trace`: `line`, `points`, `linePoints`, `step`, `stem`; `dash`: `solid`, `dashed`, `dotted`; `color` `#RRGGBB`; `width` 0.5 to 8; `marker`: `circle`, `square`, `triangle`, `diamond`, `cross`; `rightAxis` and `markExtremes` booleans); optional `options`: axes `x`, `y` and `y2` (each `min`, `max`, `step` as formulas, `unit` as text such as `mm`, `log`), `y2Label`, `references` (at most 10: `vertical`, `value` a formula, `label`, `rightAxis`), `points` (at most 20: `x`, `y` formulas, `label`) and `legend` (`topLeft`, `topRight`, `bottomLeft`, `bottomRight`, `none`); (version 20) `style` may also be `bars` (a group of bars per x value, or per category) or `polar` (x the angle, y the radius); a series style may have `fill` (shaded to the axis); options may have `fills` (at most 6: `series`, optional `to`, both 0-based series indexes, and `label`), `envelope` (the band between the largest and smallest series shaded), `categories` (bar group names separated by commas), `horizontalBars` and `barLabels`; a data plot may leave `xData` empty, its values then numbered 1, 2, 3…; a marked point's `x` and `y` may be vectors for several points; (version 21) mode `surface`: the first series is z as a formula of `variable` (from `from` to `to`, `samples` values, at most 200) and `variable2` (from `from2` to `to2`, `samples2` values, 2 to 200), drawn with `style` `contour` (a colour map with contour lines) or `surface` (in 3D); options `z` (the colour scale, as an axis), `contourLevels` (0 to 40, 0 for about ten), `azimuth` and `elevation` (the 3D view, degrees); defaults are left out. Expressions are LaTeX or plain text, at most 500 characters, and are stored as written: they are checked when evaluated, like a formula's content. Points are never stored; they are recomputed |
| `foreign` | object | Version 7, `foreign` regions only (required for them): `format` (`"mcdx"`), `xml` (the region exactly as Mathcad Prime stored it, at most 2,000,000 characters; written back unchanged), `preview` (plain text shown in its place), and optional `name` and `value`: the variable it defines and the value Mathcad last calculated, a number with an optional unit (e.g. `"0.00762 m"`), which formulas below use. The value is read only as a number with a unit, never as an expression |
| `solver`  | object | Version 6, `solver` regions only (required for them): `equation` (LaTeX or plain text; without `=` it means expression = 0), `variable` (the unknown, a name; a system's unknowns separated by `,`, with its `equation`s and `guess`es separated by `;`), optional `resultName` (the name the solution is stored in; the unknown's name when absent), `mode` (`analytical`, `numerical` or `rootSearch`; default `numerical`), `method` (`automatic`, `newton`, `secant`, `bisection` or `brent`; default `automatic`), optional `guess`, `secondGuess`, `lower`, `upper` (expressions with units), `tolerance` (1e-15 to 1e-2, default 1e-10), `maxIterations` (1 to 10000, default 100) and optional `displayUnit` (the unit the answer is shown in, written as after `=` in a formula, e.g. `yr` or `kN*m`; absent for the default unit; readers that predate it ignore it). (Version 22) `mode` may also be `optimize`: `objective` (the formula made smallest, or largest with `maximize` true) over the unknowns, `constraints` (relations with ≤, ≥, <, > or =, separated by `;`), and per unknown, separated by `;` in the unknowns' order, `guess`, `lower`, `upper` and `choices` (empty for any value, `integer` for whole numbers between the bounds, or values separated by `,`); the unknowns and, with `resultName`, the objective are stored; or `leastSquares`: the unknowns making the squared residuals of the `equation`s (any number) least, from a `guess` per unknown, within optional bounds. (Version 23) Optional `sweepName` (an input defined above), `sweepFrom`, `sweepTo` (formulas) and `sweepSteps` (1 to 200, default 10): the solver is solved again at each step of that input, and the answers shown as a table and a chart; `sensitivity` true: solved again with each input 1 % larger, and the change of each answer shown. Expressions are at most 500 characters (constraints 2000 in all) and are checked when solved. Solutions are never stored; they are recomputed |
| `options` | array  | Version 16, `math` regions only: the values the formula offers in a drop-down list, each in the LaTeX written after `≔` (`\text{"S275"}`, `6\,\mathrm{m}`); 1 to 500 values of at most 500 characters. Picking one writes it as the formula's value; the value can still be typed. Plugin section inputs with choices have one |
| `sketch`  | object | Version 17, `sketch` regions only (required for them, with `width` and `height`, its size): `unit` (of plain numbers in its geometry, a length such as `"m"` or `"mm"`) and `shapes`, at most 200, optional `grid` (true to draw a grid and the axes through the origin), each shape with `kind` (`line`, `rectangle`, `circle`, `triangle`, `arrow`, `support`, `dimension`, `text`), `values` (its geometry by parameter: `x1`, `y1`, `x2`, `y2` for lines, arrows and dimensions, which also have `offset` in pixels; `x`, `y`, `w`, `h` for rectangles; `x`, `y`, `r` for circles; `x1` to `y3`, its corners, for triangles; `x`, `y` for supports and texts), each a formula of at most 500 characters evaluated with the definitions above the sketch (a number in `unit`, or a length); optional `text` (texts and dimensions; `{w}` shows w's value, `{L|m}` in m; a dimension without one shows its length), `accent`, `filled` (rectangles and circles), `support` (`pin`, `roller`, `fixed`) and `links`: values that follow a point of another shape, as snapped to, by parameter, each `{ "shape": index (0-based), "of": point }` with the point one of that shape's parameters, `x+w` or `y+h` (a rectangle's far sides) or `(x1+x2)/2` or `(y1+y2)/2` (the middle of a line); a linked value's formula is only what it was when linked, for readers without links. What is drawn is never stored |
| `content` | string | For `math`: the LaTeX formula as edited; for `text`: plain text; for `image`: the picture's original file name, for reference; empty for `table`, `pagebreak` and `plot`. At most 20,000 characters |

### Plugin sections (version 14)

A plugin calculation is written into the worksheet as ordinary regions: a `section` region
with the calculation's title as its `content`, and inside it (by position) math, text,
image and table regions, with nested `section` regions for its folding parts. Two optional
fields tie them to the plugin that wrote them:

| Field | On | Meaning |
|---|---|---|
| `generator` | the `section` region | `plugin` (its id), `type` (the calculation, e.g. `steel-beam`), `version` (the type's version, 1 to 10000), optional `pluginVersion`, and `signature`: a fingerprint of the input values it was last written from |
| `generated` | each region the plugin wrote | `section` (the id of the plugin `section` region) and, on an input formula, `input` (the input's key) |

Input formulas (`L\coloneq L_{beam}`) are ordinary formulas the user edits. When OCP
calculates and an input's value differs from the `signature`, the installed plugin rewrites
the regions tagged `generated` without `input`; everything else stays. Without the plugin
the regions are ordinary content: they calculate, print and save like any other, and are
simply not rewritten. Removing the two fields turns a section into plain content.

Plugins draw with SVG: an `image` region may hold `images/<id>.svg` (`image/svg+xml`,
UTF-8 text that starts with `<svg` or an XML declaration and ends with `</svg>`). It is
shown only as a picture, so nothing in it runs.

### Plugin components (version 13)

Version 13 components are still read and kept; the bundled plugins now write sections
(above) instead.

A region of kind `"component"` is a calculation block made by a plugin. Its `component`
object (required for it) holds:

| Field | Type | Meaning |
|---|---|---|
| `plugin` | string | The plugin's id, e.g. `ocp.structural-engineering` (3 to 64 lower-case letters and digits in words separated by `.` or `-`) |
| `type` | string | The component's type within the plugin, e.g. `steel-beam` |
| `version` | integer | The version of the component's parameters it was saved with (1 to 10000) |
| `values` | object | Each parameter's value by key, as text: an expression (`6 m`, `L/2`), an option's value, or `true`/`false`; at most 200 values of at most 2000 characters |
| `name` | string | Optional: the name the component's result defines for the formulas below |
| `pluginVersion` | string | Optional: the version of the plugin that saved it, for information |
| `collapsed` | boolean | Optional: `true` when its calculation is folded on the page |

Fields a reader does not know are **kept and written back unchanged**, so data a newer OCP
or plugin adds survives a round trip through an older one. Results are never stored.

A component is kept exactly as read whether or not its plugin is installed. Without its
plugin it is shown as a placeholder, its `name` is undefined for the formulas below (they
report it rather than use a stale value), and saving writes it back unchanged. Once the
plugin is installed and enabled it calculates again.

A `pagebreak` region ends the page it is on: what follows starts on the next page, on
screen and in reports. Inserting one moves every region at or below it down to the start
of the next page, so the stored positions already reflect the break.

Invalid region fields are rejected with a message rather than repaired, because guessing
a region's content or geometry could silently change a calculation.

Writers list regions in reading order (by `y`, then `x`). Readers must not rely on the
order: evaluation order always comes from the positions.

## What is not stored

Results, units resolved to SI, parsed formulas and anything executable. A worksheet
is recalculated from its formulas whenever it is opened, so a file cannot carry
results that disagree with its formulas.

## Limits when reading

Files may come from anyone, so readers must treat them as untrusted. EngCal:

- reads only `manifest.json`, `worksheet.json` and the picture entries the regions name,
  and never extracts anything to disk;
- rejects archives with more than 510 entries, or an entry that appears twice;
- accepts at most 500 pictures, each at most 10 MB and 200 MB in all, and only PNG, JPEG,
  GIF and (version 14) SVG drawings, judged by their content (a picture is never run or interpreted as markup);
- stops reading any entry past 32 MB, whatever size the archive claims;
- validates every region field before building the document, and reports the problem
  in a message instead of opening a partial worksheet.

## Writing

EngCal writes to a temporary file next to the target and then replaces the target, so a
failure part-way through never leaves a damaged worksheet. Entry timestamps are fixed,
so saving an unchanged worksheet produces identical bytes, which suits version control.

## Versions

| Version | Changes |
|---------|---------|
| 1       | Initial format: settings, optional title block, regions with position and content |
| 2       | Adds `page`, and optional `width`, `height` and `format` on regions |
| 3       | Adds `image` regions with `images/…` entries, and `underline`, `fontFamily`, `color`, `align` and `style` in `format` |
| 4       | Adds `table` regions (with `table`) and `pagebreak` regions |
| 5       | Adds `plot` regions (with `plot`) |
| 6       | Adds equation `solver` regions (with `solver`) |
| 7       | Adds `foreign` regions (with `foreign`): read-only regions from Mathcad Prime |
| 8       | Adds the optional settings `decimalPlaces` and `arrayOrigin` |
| 9       | Adds `program` regions: a Mathcad program as indented text in `content` |
| 10      | Adds `excel` regions (with `workbook`: `file`, `component`, `hash`) and their `excel/<id>.xlsx` entries |
| 11      | Adds `section` regions (with `height`, and `collapsed` when collapsed) |
| 12      | Adds input tables (`input` on `math` regions) |
| 13      | Adds plugin `component` regions (with `component`) |
| 14      | Adds `generator` and `generated` (plugin sections) and SVG pictures |
| 15      | Unit systems `"SI"`, `"USCS"`, `"CGS"` with `unitChoices`; `"Structural"` is no longer a unit system |
| 16      | Adds drop-down lists (`options`) on formulas |
| 17      | Adds `sketch` regions (with `sketch`) |
| 18      | Adds plot `style` (`diagram`) and `positiveBelow` |
| 19      | Adds plot mode `parametric`, series `x` and `style`, and plot `options` |
| 20      | Adds plot styles `bars` and `polar`, series style `fill`, and options `fills`, `envelope`, `categories`, `horizontalBars`, `barLabels` |
| 21      | Adds plot mode `surface` (`variable2`, `from2`, `to2`, `samples2`), styles `contour` and `surface`, and options `z`, `contourLevels`, `azimuth`, `elevation` |
| 22      | Adds solver modes `optimize` and `leastSquares`, with `objective`, `maximize`, `constraints` and `choices` |
| 23      | Adds solver `sweepName`, `sweepFrom`, `sweepTo`, `sweepSteps` and `sensitivity` |
| 24      | Adds format `background` (highlight) and `direction` (right-to-left text) |
| 26      | Adds `optionsStyle` (`radioButtons` or `listBox`; omitted: a drop-down list) beside a formula's `options` |
| 27      | Adds `settings.showValues` (results with the values put in their formula) |
| 28      | Adds a section's `locked` (protected: what it covers is not edited, moved or deleted; not security) |
| 29      | Adds a region's `link`: a web address, a file (relative to the worksheet) or `#Heading`; only web pages, worksheets and documents are followed |
| 30      | Adds `script` regions: `content` is Python code whose `# in:` and `# out:` lines name its inputs and outputs (run only when the user turns scripts on) |
| 25      | Adds a formula's `control`: `{ kind: "slider", min, max, step, unit }` or `{ kind: "checkBox" }` |

**Upgrading 14 → 15.** `"Structural"` (or no `unitPreset`) becomes `"SI"` with `unitChoices` mm, mm², mm³, mm⁴, kN, kN/m, kN·m and MPa, which is what it showed; `"SI"` gets no choices. Results show as they did.

**Upgrading 13 → 14.** Nothing changes: version 13 files have no plugin sections.

**Upgrading 1 → 2.** Version 1 positions were measured from the top-left of an
unbounded canvas. Version 2 measures them from the top-left of the page content area,
and the numbers are kept unchanged, so every region stays where it was relative to its
neighbours. A version 1 worksheet gets the default page (A4, 20 mm margins) and no sizes
or formats. Nothing else changes.

**Upgrading 7 → 8.** Nothing changes: without the new settings, results use significant digits and indices count from 0, as before.

**Upgrading 6 → 7.** Nothing changes: version 6 files have no foreign regions.

**Upgrading 5 → 6.** Nothing changes: version 5 files have no equation solvers.

**Upgrading 4 → 5.** Nothing changes: version 4 files have no plots.

**Upgrading 3 → 4.** Nothing changes: version 3 files have no tables or page breaks.

**Upgrading 2 → 3.** Nothing changes: version 2 regions have none of the new settings,
which is what their defaults mean.

When the format changes, the version number goes up by one and the reader gains a
migration step from the previous version (`WorksheetFile.Migrations`). Older files keep
opening, and the next save writes them in the current version.

## Autosave copies

Unsaved changes are autosaved every 30 seconds to
`%LOCALAPPDATA%\EngCal\Recovery\<session>.engcal`, with a small `<session>.json`
recording the original path and time. They never overwrite your own files. When EngCal
closes normally, its copy is deleted. After a crash, the next start offers to restore it.
