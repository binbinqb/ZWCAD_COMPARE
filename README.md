# ZWCAD .NET DXF Diff Plugin

ZWCAD 2024 `.NET API` plugin for comparing two already-open drawings.

Current commands:

- `DXFDIFF`
  Quick command-line compare. The active drawing is treated as `NEW`, and you choose another open drawing as `OLD`.
- `DXFDIFFUI`
  Opens a modeless WinForms browser. You can choose `OLD` and `NEW`, run compare, inspect all diffs in a table, and double-click a row to jump to that entity in the `NEW` drawing.
  For text entities, the UI shows dedicated `Old` and `Now` columns when content changed at the same location/style.
- `DXFDIFFEXPORT`
  Compares the active drawing as `NEW` against another open drawing as `OLD`, then exports the change record to a CSV/TXT file that can be opened in Excel.
- `DXFDIFFCLEAR`
  Clears temporary highlights in the active drawing.
- `CHECK` / `DXFCHECK`
  Single drawing validation on active drawing: in layer `USER`, there must be exactly two text entities and their strings must be exactly identical (direction/rotation is ignored). Pass prints `OK`; fail shows a popup.

Supported entity types:

- `LINE`
- `LWPOLYLINE`
- `DBTEXT`
- `MTEXT`

Behavior:

- Added and changed entities use ZWCAD's temporary highlight. The plugin does not write entity colors to the drawing.
- Movement summary rows can be located by double-clicking. AI suggestions and pending items are available in the list for review.
- Text changes are surfaced in the UI with separate `Old` and `Now` columns when an `OLD` text and `NEW` text match by type, layer, position, height, and rotation but differ in content.
- Use `DXFDIFFCLEAR` or the UI **清除结果** button to remove highlights. Closing the diff window also clears them.

## Build

The project defaults to this SDK directory:

- `C:\zwsdk\ZWCAD_2024_2.2_ZRXSDK_20250918\inc`

If your SDK is elsewhere, override `ZwcadSdkDir` when building.

Example:

```powershell
msbuild .\DxfDiffPlugin.csproj /p:Configuration=Release
```

Or:

```powershell
dotnet msbuild .\DxfDiffPlugin.csproj /p:Configuration=Release
```

## Load In ZWCAD

1. Build the project.
2. In ZWCAD, run `NETLOAD`.
3. Load `DxfDiffPlugin.dll`.
4. Open both drawings in ZWCAD.
5. Run `DXFDIFFUI`.
6. Select `OLD` and `NEW`.
7. Click **开始对比**.
8. Click **导出报告** to save a CSV change record, or double-click a diff row to locate it.

Quick mode:

1. Make the `NEW` drawing active.
2. Run `DXFDIFF`.
3. Choose the `OLD` drawing from the already-open documents.

Export-only command:

1. Make the `NEW` drawing active.
2. Run `DXFDIFFEXPORT`.
3. Choose the `OLD` drawing from the already-open documents.
4. Pick a `.csv` or `.txt` output path in the save dialog.

## AI Compare for DWG and DXF

1. Start local Ollama with the installed `qwen3.5:4b` model.
2. Open both drawings in ZWCAD and run `DXFDIFFUI`.
3. Select **旧图** and **新图**, then click **智能对比**.

C# compares original coordinates with candidate alignments from the outer
frame and corresponding model-space entities. When the title-block sheet size and outer frame dimensions match, automatic mode aligns the lower-left frame corners before comparing the contents. Without a confirmed matching frame, drawing-wide translation
requires corroboration from multiple areas. A moved frame with stationary
contents is reported as a frame move. The results show drawing-wide movement,
local group movement, and text changes to position, font/style, or height.
It can also detect drawing-wide 2D rotation and uniform scale, and reports
whether the factor agrees with the recorded drawing units. A detected scale
is explicitly reported for review. Offsets use NEW drawing units. Sparse or
repetitive geometry can leave unresolved matches. Block references participate
as single entities.

Base results appear first. The plugin sends ambiguous text candidates to
`http://127.0.0.1:11434/api/chat`. Model-assisted pairs are labeled
**AI Suggested**. Unresolved candidates remain **Pending**, including when
Ollama is unavailable or the review reaches its 24-case or 60-second limit.
Double-click a movement row to zoom to its bounds or export results to CSV.
**开始对比** and **智能对比** use the same alignment and matching. **智能对比**
adds the local model review. Display labels are Chinese. CSV field names and
stored status codes remain compatible with existing reports.

### Registration review

The **坐标基准** selector offers **自动对齐**, **原坐标**, and **确认视图比例**.
Original coordinates skip global and local alignment. Automatic alignment
requires distributed one-to-one matches. Near-tied transform candidates are
reported as pending and the individual comparison retains original coordinates.
Automatic drawing highlight is paused while the registration is pending.
Uniform scaling is applied when it agrees with known drawing-unit metadata
or the exact ratio entered by the user. An unsupported ratio is shown as a
candidate for review.

The status area and the CSV `Registration` record describe the selected
basis, sample support, occupied zones and P50/P95 anchor residuals.
Residuals are in drawing units. Registration evidence is also stored in
replay snapshots. CSV consumers should locate the `Index` header by name.

The old and new text columns show visible text. The change-fields column
distinguishes position-only changes, content, font, height, and line length.
Select a row to see exact offsets and full text, or filter for content changes
and position-only changes. CSV export includes the same change fields.

## Notes

### Geometry coverage and offline replay

The comparison groups collinear, overlapping LINE entities and straight,
zero-width polylines with like layer/style in model space after alignment.
It reports covered geometry kept with a different representation, missing or
added subranges, and changed overlap counts. A normal paired line-length edit
remains an ordinary change unless other unmatched geometry participates.
Use the **几何覆盖与结构** filter and double-click a coverage row to zoom to its
range. CSV appends OLD and NEW source handles.

Horizontal ARC and CIRCLE entities are compared by verified concentric
support and angular coverage. A circle split into arcs is a representation
change when the same angular range is covered. Missing ranges include the
radius, start angle, sweep and arc length. The comparison handles intervals
that cross 0° and counts overlapping coverage separately.

Use `DXFSNAPSHOT` with NEW active and select an open OLD drawing to write
a versioned JSON. It contains raw supported entity data, drawing units,
unsupported model-space type counts, and the registered line and arc segments.
The standalone reader replays the coverage stage from these segments. Existing
line-only snapshots remain readable.
It runs without a CAD host and uses .NET 10:

```powershell
dotnet run --project CoverageReplay/CoverageReplay.csproj -c Release -- --self-test
dotnet run --project CoverageReplay/CoverageReplay.csproj -c Release -- snapshot.json result.json
```

Coverage uses two-dimensional segments at a constant Z. Mixed straight/arc
polylines and block internals retain entity-level behavior. Local offsets are used when an entity already
has a local group match. The replay does not recompute drawing alignment.

### Existing engine limitations

- This is still a lightweight signature-based diff engine, not a full CAD semantic compare.

### Block definitions and instances

The **图块** filter shows block instance and definition changes. Instance rows
include position, rotation, scale, attribute values and readable dynamic
state. Each matched definition change lists affected instance handles in
both drawings. The row details include nested definition paths and available
source handles, and locating the row zooms to the affected instances.

The reader checks supported entities in nested definitions without modifying
the original blocks. Unreadable definitions, external references,
unsupported internal entity types, and recursion or budget limits are shown
for review.

An unmatched block can also be matched to standalone geometry in either
direction. The adapter projects temporary copies through the block's nested
transforms. A representation change requires unique counterparts for every
supported leaf under the selected drawing registration, with matching layer
and basic display properties. CSV contains handles for both sides, and the
details show the matched instance paths. Additional standalone objects keep
their own difference rows. This proof covers supported plane lines, arcs,
circles and zero-width straight polylines with one-to-one geometry; split
primitives, dynamic blocks, attributes and clipped blocks retain ordinary
difference handling in this path.

Snapshot block metadata records the definition fingerprint, instance
attributes, expansion counts and diagnostics. Offline replay currently
replays line and arc coverage.

### Dimension comparison

The **尺寸标注** filter shows model-space XY linear dimensions
(`RotatedDimension` and `AlignedDimension`). The CSV old and new value
columns keep the SDK measurement separate from the literal display override
or readable cached text. A changed measurement under a fixed text override
has an explicit warning. Override text, tolerance settings, selected style
settings and annotation placement have separate change labels. Missing
measurements and ambiguous matches can be reviewed without inferring the
measurement from text. Angular, radial and other dimension types remain
listed in snapshot coverage diagnostics.

### Native tables and BOM rows

Use **表格 / BOM** to review native model-space TABLE entities. Common BOM
part-number headings select the key column. Part numbers are compared as
literal text, including leading zeros. New and deleted rows, changed cell
text, and row/column order are separate results. Duplicate part numbers and
rows without a usable key are marked for review when their mapping is unclear.
Tables without recognized BOM headings use unique identical rows and
conservative same-position comparisons.

The CSV records both table handles and one-based row/column locations such as
`44:R5C3`. The active result zooms to a cell or row when ZWCAD provides
its bounds. Cached cell text and merge layout are compared. Formula
expressions and tables drawn from loose lines/text are outside this stage.

### Multi-frame comparison

Independent axis-aligned rectangle outlines in model space can be matched as
pages. A supported outline is a closed rectangular polyline or a border
formed from straight line segments. Matching uses page-local content and
explicit drawing numbers such as `图号：A-001`. An existing drawing number
conflicting with another remains visible for review. Equal candidates are
left pending. Each confirmed page is registered independently, so swapping
or adding pages does not generate differences across their contents.

The **图框** filter shows new, removed, moved and unresolved pages. Other
difference rows show their scope in the **图框** column and the CSV
`Drawing Scope` column. Double-click a removed page to locate its original
range in the OLD drawing. Objects outside the recognized borders are
compared in original coordinates. Page scope is carried into line and arc
coverage snapshots.

### Inspect an unregistered drawing pair

In ZWCAD, open both drawings, activate NEW and run DXFCOMPARESNAPSHOT. Select OLD and save the local JSON file. The raw pair includes original coordinates, units, model-space extraction diagnostics and available entity properties.

~~~powershell
dotnet run --project CoverageReplay/CoverageReplay.csproj -c Release -- --inspect-raw pair.json
~~~

This command validates the raw format and reports the captured scope, recognized frames, title-block sheet sizes, and entities outside or without a unique frame. For multi-frame drawings it also lists mutually accepted page matches and eligible frame-origin offset candidates. Raw pairs exported before embedded title text was captured may contain less evidence for sheet-size detection. Full registration and difference replay from the raw pair is pending. Use DXFSNAPSHOT and the existing CoverageReplay invocation to replay geometry coverage.

### Verify an explicit coordinate transform offline

~~~powershell
dotnet run --project CoverageReplay/CoverageReplay.csproj -c Release -- --project-old pair.json 90 2 10 20 30
~~~

The arguments are rotation in degrees, positive uniform scale, and X/Y/Z offsets in destination drawing units. The command displays projected OLD entity base points using the same coordinate formula as the plugin.
