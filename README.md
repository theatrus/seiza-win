# Seiza Desktop for Windows

**A native Windows workspace for astronomy images, stacking, and parallax video.**

Open one image or a whole night of captures. Stretch FITS or XISF data, inspect
headers, plate-solve a frame, and see the stars and deep-sky objects in it. Turn
a finished image into a camera tour with depth, motion, and titles. Seiza pairs
a WinUI 3 interface and GPU-backed viewport with the shared
[Seiza](https://github.com/theatrus/seiza) Rust imaging core.

[Download Seiza Desktop for Windows 0.11.3 (x64)](https://github.com/theatrus/seiza-win/releases/download/v0.11.3/seiza-0.11.3-windows-x86_64.msi)
· [0.11.3 release notes](docs/releases/v0.11.3.md)
· [SHA-256 checksums](https://github.com/theatrus/seiza-win/releases/download/v0.11.3/SHA256SUMS.txt)
· [Previous versions](https://github.com/theatrus/seiza-win/releases)

[Seiza Desktop website](https://seiza.fyi/#desktop-downloads) · [Desktop release notes](https://seiza.fyi/releases) · [Core, CLI, and libraries](https://github.com/theatrus/seiza) ·
[Seiza Desktop for Mac](https://github.com/theatrus/seiza-mac) ·
[FITS and XISF for Photoshop](https://github.com/theatrus/xisf-photoshop)

Requires Windows 11 24H2 or newer on x64. See [installation and signed updates](#install).

## Features

- **[Image viewing and folder review](#image-viewing-and-folder-review)** — Browse FITS, XISF, and common raster images with cached thumbnails, live stretches, headers, and image statistics.
- **[Frame analysis](#star-and-sensor-tilt-analysis)** — Measure star quality and sensor tilt. Run an HTML analysis report on an open collection to compare frames, noise, and integration depth.
- **[Plate solving and sky overlays](#plate-solving-and-sky-overlays)** — Solve locally, draw WCS grids and catalog labels, and export WCS. Choose a Gaia DR4 solver catalog and download offline parallax distances in Settings.
- **[Calibrated stacking and mosaics](#directory-image-stacking)** — Build or reuse calibration masters, stack a folder or watch it live, and combine expanded mosaics. Match backgrounds across overlapping panels and optionally correct broad edge gradients.
- **[Linear image processing](#ai-models)** — Reduce fine grain and broad mottling, sharpen stars and detail with separate controls, and split a starless image, stars, diffraction spikes, and galaxies into aligned FITS files.
- **[Color Tools](#color-stacking-and-calibration)** — Compose HOO or SHO color, review continuum fits, and extract or restore RGB stars.
- **[Parallax videos and tours](#parallax-videos-and-tours)** — Build an editable camera tour from aligned starless and stars images. Use offline distances and export H.264 or HEVC video with a supported encoder.
- **[Image export and Explorer integration](#image-export-and-explorer-integration)** — Export full-size images and overlays. View FITS and XISF thumbnails and previews in File Explorer.

## Start a stack

1. Choose **Stack…** in the toolbar. Use **Add frames**
   to choose FITS/XISF images, a folder, or a TXT/CSV image list. An open collection
   prefills the inputs.
2. On **Stack**, keep **Fixed reference** for one field, or choose
   **Expanded mosaic** for overlapping fields. Lights are selected for you;
   calibration files in a mixed collection are matched automatically.
   In **Expanded mosaic**, both [background corrections](docs/MOSAIC-STACKING.md#match-panel-backgrounds-in-overlaps)
   start on. You can turn either off below the mode picker.
3. Choose **Stack…** and select an output. Seiza builds or reuses calibration
   masters, combines the lights, and opens the saved linear FITS result.

Wait for matching to finish. Complete calibration needs no review approval.
The default stops for incomplete lights; resolve them in Calibration or Review,
or explicitly choose a different incomplete-light policy. Frame selection,
references, matching and processing controls remain available on the other tabs
and in collapsed sections. These are settings, not required steps.

See the [stacking UI guide](docs/MAC-PR-96-PARITY.md) for the layout and
processing controls. Choose **Build masters** in the toolbar to prepare
calibration masters independently of a light stack.

![Stack summary with automatic calibration matching](docs/images/mac96-stack-summary.jpg)

## AI Models

Open a linear FITS or XISF stack and choose **Processing**. Seiza downloads the
recommended models on first use. Installed models process images locally.

### Sharpen and Star Removal

Open **Processing → AI Sharpen and Star Removal**. Use **Sharpen** to adjust
target star and detail widths from measured star profiles, preview the result, and
save a separate linear FITS. Use **Star Removal → Split Layers** to preview and
save a starless image, stars, diffraction spikes, and galaxies together as four
aligned linear FITS files.

**Keep halos** and **Keep galaxies** move signal back into the starless image
as you increase them. The controls start at zero for a full split. With an image
plate solution, select **Gaia DR4 Solver G≤20** in catalog settings for more
faint stars and use the installed object catalog for galaxy separation.

See the [model guide](https://seiza.fyi/models) for before-and-after examples.

### AI noise reduction

Turn on **AI noise reduction** in the processing steps. The desktop app includes
ONNX Runtime and uses the selected local device.

Adjust **Grain reduction** and **Mottle reduction** in the processing steps,
before background correction, deconvolution and stretch. The initial preview
uses the center 768 × 768 pixels. Choose **Select preview rectangle…** and drag
on the image to inspect another area, up to 2048 × 2048 pixels. Preview inference
is cached: changing strengths or downstream processing reuses the residuals.
The rectangle is preview-only; **Save changes** applies AI across the full image.
Choose **Preview area > Full image** to preview the entire frame, or uncheck
**Show rectangle outline** to hide the border without rerunning processing.
Switching back to **Selected rectangle** keeps the area you selected.
Undo, redo and copied adjustments retain the AI settings.

**Export** saves the full processed image, including AI and the remaining steps.
**Save linear AI FITS…** saves noise reduction alone in linear floating-point
samples, preserving source geometry and model provenance. Both use a separate
output and leave the source unchanged.

Expand **Model and device settings** to select, download, update, verify or import
models, or choose backend, precision, tile size and noise scale. The bundled
runtime supports DirectML; its device index selects the GPU. Advanced runtime
overrides still use `SEIZA_ONNXRUNTIME` before launch.

![AI noise reduction with preview area and rectangle outline controls](docs/images/ai-preview-controls.jpg)

## Parallax videos and tours

Turn a finished image into a fly-in or multi-stop video tour.
Star-catalog distances and adjustable scene depth make
nearby stars move against the nebula as the camera travels. Plan a route
yourself or generate one, then preview and export it in a native Windows editor.

![The native Windows parallax editor showing an Iris Nebula preview, editable tour stops, timeline and MP4 export controls](docs/images/parallax-tour-export.jpg)

### Watch the results

These published examples use Seiza's shared parallax renderer. Click a preview
to open its video player on theatr.us; the gallery includes both landscape and
portrait compositions.

| Iris Nebula · NGC 7023 | The Question Mark · Sh2-171 / Sh2-170 |
| --- | --- |
| <a href="https://theatr.us/gallery/detail/astrobin/iris-nebula/288w86"><img src="https://theatr.us/gallery/_image/astrobin/iris-nebula/288w86/medium" height="240" alt="Watch the Iris Nebula parallax tour" /></a> | <a href="https://theatr.us/gallery/detail/astrobin/big-q/29k8tr"><img src="https://theatr.us/gallery/_image/astrobin/big-q/29k8tr/medium" height="240" alt="Watch the portrait Question Mark Nebula parallax tour" /></a> |
| [Watch the landscape tour](https://theatr.us/gallery/detail/astrobin/iris-nebula/288w86) | [Watch the portrait tour](https://theatr.us/gallery/detail/astrobin/big-q/29k8tr) |

Images and videos by [Yann Ramin (theatrus)](https://theatr.us/), from the
[AstroBin gallery collection](https://theatr.us/gallery/astrobin). Also watch the
[hosted tour on seiza.fyi](https://seiza.fyi/)
([direct MP4](https://seiza.fyi/media/parallax-tour.mp4)). The gallery examples
are HEVC; playback depends on your browser's codec support.

### Make your own

Open an image and choose **Parallax video…** from the toolbar's More options
menu. Import aligned starless and unscreened-stars layers, or optionally use a
separately installed RC-Astro CLI (`rc-astro.exe`) licensed for StarXTerminator.
Choose that executable once under **Settings > External tools**; Parallax
reuses the saved path across windows and app restarts.
Manual-layer solving uses the selected stars even when the viewer contains
the starless image.

- Generate a multi-stop tour on the prepared scene or pick destinations directly
  on the image. Edit travel, holds, zoom, pan, roll and target depth; save and load
  portable tour itinerary JSON with artwork references.
- Choose **Fill frame** or **Show whole image**, match the frame to your image's
  shape, or draw a source crop. **Pull Back** widens a stop while retaining its
  target, depth and timing; requested/fitted values explain camera adjustments.
- Preview, play and scrub your camera move. Tune star and background depth,
  use offline distance catalogs, and add object labels, a credit logo and
  opening, closing or per-stop title-card images.
- Paint a dust-opacity map with soft paint/clear brushes, undo and redo, or
  choose an existing map. Export current or counted dust as 16-bit PNG/TIFF or
  float FITS/XISF. Camera edits are preserved when changing dust.
- Export silent MP4 in landscape or portrait, with presets up to 4K and native
  H.264/HEVC encoding; PNG sequences are lossless. Optional existing FFmpeg
  enables MOV/MKV export. Native HEVC requires an available Windows encoder.
- Keep your source images untouched. The independent workspace retains a
  private snapshot after the viewer closes, and a cancelled export preserves
  an existing movie.

![Native Windows camera controls with automatic tour generation, editable stops and a timeline preview](docs/images/parallax-tour-camera.jpg)

**Automatic depth planes** let catalogued nebulae
at different distances and foreground dust clouds move on planes of their own.
Inspect the detected planes, give any named object a distance of your own,
or add a custom image-mask plane with an explicit name and distance.

See the [Windows parallax guide](docs/PARALLAX-VIDEO.md) for layer requirements,
camera and tour controls, encoder availability and export limits.

The current build uses Seiza/C ABI 0.73.1, stacking 0.86.0, Parallax
0.44.0 and image-io 0.20.0 from published crates. Frame review uses
the shared quality checks in seiza-analysis 0.35.0.

## New in 0.11.3

Expanded mosaics can retry the lens fit with a stronger exposure of the same
panel. Open **Lens fit by sensor region** under **Details** to see where
overlapping stars constrain the fit. See the [0.11.3 release notes](docs/releases/v0.11.3.md).

## New in 0.11.2

Choose **Review frame quality** under **Stack → Light frames** to compare raw
exposures and decide which to leave out. See the [0.11.2 release notes](docs/releases/v0.11.2.md).

## New in 0.11.1

Expanded mosaics can match backgrounds across overlaps and correct broad edge
gradients. Both controls are on the **Stack** tab and start enabled for new
expanded mosaics. See the [0.11.1 release notes](docs/releases/v0.11.1.md).

## New in 0.11.0

Added full-image sharpening and star removal with aligned FITS layers. See the
[AI model workflows](#ai-models) and [0.11.0 release notes](docs/releases/v0.11.0.md).

## New in 0.10.6

Seiza 0.72.3 preserves the input frame dimensions in saved expanded mosaics.
Reopening a stack made with this version keeps the same panel grouping for
background matching. See the [0.10.6 release notes](docs/releases/v0.10.6.md).

## New in 0.10.5

The expanded mosaic completion dialog shows a coverage map, canvas fill,
overlap, integration depth, and registration RMS. Open **Details** to see the
input with the highest RMS and the estimated seam step when available.
See the [0.10.5 release notes](docs/releases/v0.10.5.md).

## New in 0.10.4

Run **Analysis report** on an open FITS/XISF collection to save measurements
and integration-depth charts. Expanded mosaics can match backgrounds across
overlaps during final integration. Solved prestacked panels get a stable
central reference. See the [0.10.4 release notes](docs/releases/v0.10.4.md).

## New in 0.10.3

Build wider mosaics with the updated Seiza 0.72.1 stacker, open full-resolution
results larger than 2 GiB, and select Gaia DR4 catalogs in Settings. The viewer
keeps labels readable as you zoom and gives your current image priority over
background browsing work. See the [0.10.3 release notes](docs/releases/v0.10.3.md).

## New in 0.10.2

Seiza Desktop updates its plate solver, image processing, stacker and Parallax
engine to Seiza 0.68.0. Plate-solve results have improved contrast, and Parallax
tour stop text edits are retained. See the [0.10.2 release notes](docs/releases/v0.10.2.md).

## New in 0.10.1

- Processing settings are remembered in a `.seiza.json` sidecar beside each image
  and restored when you reopen it. Save changes, paste, undo and redo update the
  recipe; previews and Cancel do not modify it. Keep the sidecar with the image
  when moving or renaming it (for example, `M31.xisf.seiza.json`).
- AI noise reduction settings fold away so the following steps stay visible.
  Switching noise reduction off and back on preserves its settings without crashing.
- Choose a selected rectangle or the full image for AI previews, and hide the
  rectangle outline without rerunning inference.

See the [0.10.1 release notes](docs/releases/v0.10.1.md).

## New in 0.10.0

- Make AI noise reduction part of the visible **Processing** steps, with grain
  and mottle strengths, automatic setup and expandable model/device settings.
- Drag a preview rectangle and reuse cached inference while adjusting the recipe.
- Apply the recipe to the full image, retain it in undo/redo and copied settings,
  and include it in image exports and parallax rendering.
- Save a separate linear AI FITS before background correction and stretch.

See the [0.10.0 release notes](docs/releases/v0.10.0.md).

## New in 0.9.7

- Open AI Models with the current browser image selected, including when an
  existing dialog is still preparing a model or processing another image.
- Clear the old preview and saved-image shortcut when switching source images.

See the [0.9.7 release notes](docs/releases/v0.9.7.md).

## New in 0.9.6

- Keep noise-model GPU processing on the bundled DirectML runtime, with
  automatic model downloads and center-tile previews.
- Install or repair the fallback CPU runtime through Seiza's shared API,
  with verified mirrors, app-local VC++ dependencies, and offline reuse.
- Update Seiza to 0.55.0, including mosaic panel-background fixes and reduced
  memory use for aperture photometry.
- Check real model inference, blending, export and cancellation against the
  packaged runtime before publishing an installer.

See the [0.9.6 release notes](docs/releases/v0.9.6.md).

## New in 0.9.4

- Build dark masters with more robust rejection across exposures. Calibration
  matching prefers usable raw flats when an external master exceeds the flat
  age limit.
- Improve photometric gain measurements with seeing-scaled apertures and reduce
  the influence of stars on local background estimates.
- Validate compressed FITS tiles and bound XISF header parsing. Protect stack
  inputs and calibration masters when an output path is a hard link to a source.

See the [0.9.4 release notes](docs/releases/v0.9.4.md).

## New in 0.9.3

- Start stacking or build calibration masters from an empty viewer. Add images,
  folders, or TXT/CSV lists directly in either workflow.
- Use a compact Stack summary with automatic calibration matching. Review matches
  when needed; reference settings and memory limits are in Processing.
- Build bias, dark/dark-flat, and flat masters in a separate window, with
  cancellation and source-file protection.
- Use the published Seiza 0.49 imaging core and updated FITS, XISF, image I/O,
  stacking and parallax libraries.

The self-contained installer retains the runtime and upgrade fixes from 0.9.2.
See the [0.9.3 release notes](docs/releases/v0.9.3.md).

## New in 0.9.2

The Windows installer and native DLLs now include their C runtime, so a separate
Visual C++ Redistributable is no longer required. This fixes installer error
1723 in the Shell-notification action on clean Windows installations. The
installer also recovers from the state left by a failed 0.9.1 setup. A checked
removal guard still stops upgrades if an older product cannot be removed.

[0.9.2 release notes](docs/releases/v0.9.2.md)

## New in 0.9.1

- Grade calibration files, review per-light matches and master plans, and apply
  each light's calibration on fixed or expanded stacking canvases.
- Browse mixed light/calibration collections and inspect linear flats with
  native grades, illumination and dust measurements.
- Group browser and batch images by header filter, with filename fallback,
  matching live stacking. Read shared FITS/XISF headers and commentary.
- Enable **Show source values under pointer** in Inspector to read bounded
  source-pixel windows, including large mosaics, before display processing.

This release uses published Seiza/C ABI 0.48.0 and image-io 0.12.0. See the
[release notes](docs/releases/v0.9.1.md),
[graded calibration guide](docs/MAC-PR-92-PARITY.md) and
[image I/O guide](docs/IMAGE-IO-048.md) for setup and supported inputs.

## Image viewing and folder review

Use **Open image list** (Ctrl+Alt+O), regular Open, or drag/drop to browse images
named in a `.txt` or `.csv` file as one collection, including images from
different folders. TXT files contain one path
per line (optional surrounding quotes). CSV files use a `path`, `filepath`,
`file_path`, `file`, or `filename` header (case-insensitive); without one, the first
column contains the paths. Leading settings rows before a recognized header,
such as those exported by PixInsight SubframeSelector, are ignored. All listed
images are loaded, regardless of SubframeSelector's Approved flag. Quote CSV
paths containing commas. Absolute paths are accepted, and relative paths resolve
from the directory containing the list file. Duplicate paths appear once; the
browser reports missing, invalid, or unsupported entries that were skipped.
Expand **Skipped entries** for each source line and reason. Imports start
grouped by source folder without changing your saved preference; **None**
restores the original list order. Windows shortcuts and file aliases are
deduplicated. UTF-8 and BOM-marked UTF-16 lists are supported; malformed quoting
or invalid encoding reports an error.
The sidebar identifies the source list by filename, with its full path in the
tooltip, instead of displaying the first image's directory as the collection root.

For example, a TXT list can contain:

```text
C:\Astro\night1\light001.fits
night2\light002.xisf
```

Or a CSV list can contain:

```csv
path,rating
C:\Astro\night1\light001.fits,5
"night2\light,002.fits",4
```

Open FITS, XISF, PNG, JPEG, and TIFF images, folders, or dropped files. Browse
naturally sorted image sets in a cached thumbnail rail without blocking the UI.
**Open folder** includes nested subfolders. Group the sidebar by **Folder Path**
(relative path), **Filter**, **File type**, or **None**, and turn **Include subfolders** off
to review only the selected folder. Changing grouping keeps the selected image
and its cached thumbnail. Group headers collapse and expand their thumbnails;
Previous/Next and keyboard navigation visit every image in grouped order,
automatically expanding a collapsed destination group and revealing its card.
Filter grouping prefers image headers, falling back to filename detection, with unrecognized files
under **Other**. Collapsing the current image's group does not close that image.
Unreadable subfolders and linked folders are skipped with a count in the sidebar.
Fit, pan, wheel-zoom, and pointer-anchored pinch-zoom a GPU-backed viewport;
overlay geometry and labels stay registered to image pixels. In solved fields,
the viewer gives prominent objects priority and keeps label text at a steady
screen size. Zoom in to reveal more labels, or hide a catalog under
**Overlays → Deep-sky catalogs** to make room for others. Full-resolution
exports use the enabled layers independently of viewer zoom.

Work in multiple independent document windows. Reopening an already-open file
focuses its window, while additional file activations stay in the same Seiza
process and open a new document window. Inspect image statistics, input/display
RGB histograms, searchable source headers, and processing provenance.

| Folder Path grouping | Filter grouping |
| --- | --- |
| ![Native sidebar with nested relative paths, collapsible groups and synthetic sample thumbnails](docs/images/nested-browser/folder-path.png) | ![Native sidebar grouping synthetic sample images by filename filter, with relative labels distinguishing same-named files](docs/images/nested-browser/filter.png) |

Native sidebar controls shown with synthetic sample images.

## Seiza for Windows 0.8.8: image-list and mosaic workflow parity

This release adds parity with
[Seiza for Mac PR #91](https://github.com/theatrus/seiza-mac/pull/91):

- Open TXT/CSV lists through the welcome button, regular Open, drag/drop or
  command-line activation, as well as **Open image list** (Ctrl+Alt+O).
- Start imported lists grouped by source directory without changing the saved
  preference. **None** preserves the list's original order. Expand **Skipped
  entries** for the source list, physical line and reason for each skipped image.
- Choose **Stacking mode** first. Expanded mosaics work directly from the
  selected lights; **Optional sky-panel analysis** is a separate selection aid
  and retains the chosen mode. Shared fixed alignment cannot be newly selected
  for expanded canvases, while an existing selection can be cleared.
- Analyze more than 512 lights with bounded comparison batches and cancellation.
  The full footprint matrix still grows quadratically with solved-light count.

See [the parity comparison](docs/MAC-PR-91-PARITY.md) and the updated
[mosaic guide](docs/MOSAIC-STACKING.md), or read the [0.8.8 release notes](docs/releases/v0.8.8.md).

## Graded per-light calibration

Windows 0.9.1 follows merged [Mac #92](https://github.com/theatrus/seiza-mac/pull/92)
with published Seiza/C ABI **0.48.0**, calibration **0.11.0** and stacking **0.55.0**.
The development branch simplifies setup into Stack, Calibration, Processing and
Review tabs. Supply calibration files, a recursive library folder, or both;
matching starts automatically. Inspect native grades, flat groups, per-light
matches and master recipes when needed; complete matches need no approval. Each light's
session applies during fixed/expanded planning, integration and replay. Mixed
folders route calibration automatically, and the Inspector can measure linear
flat sources with adjustable saturation and optics.

Settings remain local until stacking starts. See the
[Mac #92 comparison and workflow guide](docs/MAC-PR-92-PARITY.md).

## Seiza for Windows 0.8.7: TXT and CSV image collections

Open a saved TXT or CSV list as one collection across capture folders. Review
thumbnails, change grouping, navigate images and use the collection for stacking.
The sidebar shows the list filename and image count, reports skipped entries,
and hides the folder-only root label and subfolder control. PixInsight
SubframeSelector exports can include settings before their image table; all
listed images are included regardless of the Approved flag.

![Native image browser showing a CSV list source, skipped-entry count and images from two folders](docs/images/csv-image-list-sidebar.png)

Native sidebar captured with synthetic sample images. See the
[0.8.7 release notes](docs/releases/v0.8.7.md) for input formats and validation.

## Seiza for Windows 0.8.6: GPU stacking, mosaics and color tools

This release adopts published Seiza/C ABI **0.44.2**, stacking
**0.51.2**, parallax **0.19.2**, and image-io **0.11.0**. Blind solving now uses
Seiza's faster candidate search and full-catalog refinement. In an earlier local
0.40.1 warm-cache comparison against 0.39.0, Tulip solved in **0.35 s instead of
2.02 s**, and Big Q in **0.65 s instead of 2.67 s**, with lower RMS.
Timings depend on the image, hardware and catalog.

Batch stacking offers **automatic coordinate-based panel grouping**: select
lights, enable **Group mosaic panels by solved coordinates**, then **Solve and
group selected lights**. Review sky fields and check whole panels or individual
exposures before stacking; unrelated fields and unsolved files stay separate.
Manual selection offers **Fixed reference frame** or **Expanded mosaic /
dithered edges**, with a canvas memory limit, a 5% default overlap, existing
registration and normalization choices, and visible planning/lens notes. See the
[mosaic stacking guide and validation notes](docs/MOSAIC-STACKING.md) for limits,
measurements, and compatibility details.

The viewer also opens mosaics wider or taller than 16,384 pixels
using on-demand GPU tiles at full resolution. Clipboard and image exports avoid
an oversized GPU bitmap, including when exporting overlays. CPU memory and
output-format limits still apply.

**Settings → Stacking performance → Use GPU for stacking** controls acceleration
for new batch and live stacks, including defect learning and reintegration.
It defaults to automatic GPU use; turn it off for CPU-only processing. Small
frames and unavailable GPU operations fall back to the CPU. **GPU planning
budget** lets you reserve room for other programs; 0 uses the device capacity.
It controls accumulator placement and reintegration bands, rather than imposing
a hard allocation ceiling. Active stacks keep their settings; resumed stacks
use the current GPU mode and budget while preserving accumulated frames. Both
preferences survive app restarts. GPU and CPU floating-point results need not
be byte-identical.

Expanded canvases reject **Local** normalization before planning; use **Local
background**, **Global**, or **None**. The updated core also prepares planning
frames ahead, scores blind registration candidates in parallel, and runs
RC-Astro tools without opening console windows on Windows.

| Solve and group input lights | Review panels and individual exposures |
| --- | --- |
| ![Native Windows stacking dialog with automatic coordinate grouping enabled and the Solve and group selected lights button](docs/images/mosaic-stacking/readme-panel-setup.png) | ![Solved mosaic panels with whole-panel checkboxes, individual light selection and an output summary](docs/images/mosaic-stacking/readme-panel-selection.png) |

| Expanded canvas controls | Persistent GPU preference |
| --- | --- |
| ![Expanded mosaic canvas selection and memory ceiling in the native Windows stacking dialog](docs/images/mosaic-stacking/readme-canvas.png) | ![Native Windows Settings showing GPU acceleration and its planning budget](docs/images/stacking-gpu-budget-settings.png) |

These are native UI captures of the released controls. The panel examples use
crops and repeated copies of an M31 image to demonstrate selection, not
independently captured mosaic exposures. No original exposures were modified.

New [narrowband, continuum and RGB star tools](docs/COLOR-TOOLS.md) follow a
preview-first flow with optional settings collapsed. Build HOO/SHO palettes,
review stellar continuum fits before signed subtraction, and stretch or restore
RGB star layers. A borderless 20,480 × 11,520 M31 upscale loaded and solved in
the app in 1.17 s, with 456 matched stars and 0.468 arcsec RMS; it is resampled
validation data. Folder browsing also follows Windows image shortcuts and
deduplicates their targets. See the [0.8.6 release notes](docs/releases/v0.8.6.md).

![Native color tools showing required sources and collapsed optional processing](docs/images/color-tools-sources.jpg)

## Seiza for Windows 0.8.5: multi-filter sessions, flat review and color stacking

- Watch one parent **LIGHT** folder and run independent filter stacks as captures
  arrive. View all filters together or select one for detailed inspection.
- Change between Auto MTF, Median Anchor and Layered previews during a session,
  including while paused, while keeping the linear stack unchanged.
- Review flat illumination, clipping, dust and geometry before building masters;
  inspect warnings and explicitly continue or cancel each calibration review.
- Combine aligned saved channels into RGB or LRGB, with optional Gaia color
  calibration, and learn fixed sensor defects from compatible dithered lights.
- Choose RC-Astro once in Settings and reuse it across Parallax sessions. Changes
  wait for current rendering work to finish. Browser grouping is remembered too.
- Preserve completed-filter state durably and protect every filter's capture,
  calibration and checkpoint files when saving results.

See the [0.8.5 release notes](docs/releases/v0.8.5.md) for details.

## Seiza for Windows 0.8.4: framing, cropped dust and reliable pull-back

- Frame the whole image, fill the video, match its aspect ratio, or draw a
  non-destructive source crop. Dust editing and saved tours keep their alignment.
- Pull back an off-centre target without magnifying the opening. Dolly and Zoom
  have independent sliders and resets; stop selection seeks its arrival.
  **Transition zoom** explains temporary fitting between two-stop turns.
- Use original FITS/XISF astrometric headers, reuse viewer solutions, and solve
  aligned Stars directly for known starless sources. Unconfirmed headers are
  explicitly marked unverified, and solving supports cancellation/time limits.
- Check for updates through the signed feed at **seiza.fyi**.

![Source crop controls and the filmed rectangle in the native Windows parallax editor](docs/images/parallax-framing/source-crop.png)

![Native per-stop Dolly and Zoom controls with Pull Back](docs/images/parallax-framing/stop-camera.png)

See the [0.8.4 release notes](docs/releases/v0.8.4.md) for details.

## Seiza for Windows 0.8.3: nested folders and grouped browsing

- Open a capture tree at once, or turn **Include subfolders** off for just its
  root folder. Group by **Folder Path**, **Filter**, **File type**, or **None**.
- Collapse groups without losing the open image. Left/Right and Previous/Next
  visit every image in grouped order, expanding the destination group as needed.
  Regrouping or reopening the sidebar reveals the selected card without
  resetting the document, solve, overlays or viewport.
- Stack FITS/XISF frames from the entire opened tree, including collapsed
  groups. Choose frames explicitly in the stacking dialog; relative paths
  distinguish duplicate filenames in the frame and reference lists.
- Keep directory scans cancellable and report skipped linked or unreadable
  subfolders instead of recursing into descendant junctions.

Filter groups use filename detection, not image headers; grouping choices are
per-window. Native crate versions are unchanged from 0.8.2. See the
[0.8.3 release notes](docs/releases/v0.8.3.md).

## Seiza for Windows 0.8.2: depth-aware tours, painted dust and more exports

- Generate editable tours on the prepared scene, keeping the depth of each
  destination and the scene's distance reference. Set explicit stop depths,
  custom mask-defined planes and arbitrary named object distances.
- Paint or clear dust with soft brushes and undo/redo. Applied maps persist
  across preparation, while cancelled edits preserve the current map.
- Add a logo and opening, closing or stop title cards; move saved itineraries
  with portable artwork references. Plane metadata refreshes correctly.
- Export native MP4, lossless PNG sequences, or MOV/MKV through optional
  FFmpeg. Original and previously selected inputs stay protected from export
  overwrites; failed or cancelled jobs preserve existing files.
- Refresh the FITS/XISF shell-reader dependencies with bounded decoding and
  compatibility fixes for the updated XML parser.

This release retains shared-reference filter stacking and resumable live
stacking from 0.8.1. See the [0.8.2 release notes](docs/releases/v0.8.2.md),
[shared-reference guide](docs/STACKING-UPSTREAM.md) and
[parallax guide](docs/PARALLAX-VIDEO.md).

![Shared-reference controls in the native Windows stacking dialog](docs/images/stacking-shared-reference.jpg)

## Seiza for Windows 0.7.6

This point release fixes missing image thumbnails in the directory sidebar.
The existing Auto MTF PNG previews now decode and display correctly instead
of silently failing when their stream closes too early.

Existing cached thumbnails work after updating; you do not need to clear the
cache. Source images, thumbnail stretch settings, processing defaults, and
stacking behavior are unchanged. This release retains Seiza 0.19.0 and stacking
0.20.0.

## Stacking controls introduced in 0.7.5

Version 0.7.5 exposed the new stacking controls in the published Seiza
0.19.0 core and stacking 0.20.0, in both directory and live stacking.

- Choose similarity, affine, or quadratic registration. Polynomial models
  correct distortion after star matching and retain similarity when there are
  too few matched stars to fit the requested model.
- Choose the reference automatically from selected raw lights, independently
  for each directory filter group. Live stacking can score compatible existing
  lights at startup; empty folders start with the first stable light, and
  resumed sessions retain their saved reference.
- Match local backgrounds without applying independent tile gains, and weight
  frames by inverse noise variance with adjustable bounds.
- Choose bilinear or sharper Lanczos-3 resampling, VNG/MHC/bilinear Bayer
  demosaicing, or Bayer drizzle for sufficiently dithered capture sequences.
- Optionally suppress hot/dead pixels before demosaicing. Existing stacking
  defaults remain unchanged, and new nondefault choices are part of saved
  session identity.
- Transient removal now reports all three native passes. Local background
  normalization uses an integrated reference; source images remain untouched.

| Reference and registration | Resampling and sensor pixels |
| --- | --- |
| ![Automatic reference selection and the registration, normalization, and frame-weighting controls](docs/images/stacking-reference-options.png) | ![Lanczos-3 and Bayer drizzle selections with adjustable hot/dead-pixel suppression thresholds](docs/images/stacking-sensor-options.png) |

## XISF files

Seiza for Windows 0.7.3 moved to a core whose XISF reader follows the XISF 1.0
Revision 1 specification.

- Open XISF images whose pixels PixInsight stores inside the file header, as
  it does for small images, and images stored pixel by pixel.
- Open compressed XISF data split into subblocks, including subblocks
  PixInsight stores uncompressed.
- Show CIELab XISF images in color, converted to RGB.
- Open a file's main image even when another image in it uses a format Seiza
  cannot read.
- Explorer thumbnails and Preview Pane images use the same reader.

## Smoother image previews

Seiza for Windows 0.7.2 reduced graininess when you view images at a small size.

- Average source pixels when building smaller previews, including Explorer
  thumbnails and Preview Pane images, instead of picking isolated pixels.
- Filter scaled images in the viewer and live-stack window. The viewer accounts
  for display DPI and the preview bitmap's size, and keeps nearest-neighbor
  sampling for native-resolution pixels at 1:1 and above.

These changes affect display sampling, not the source image or stretch settings.

## Star and sensor-tilt analysis

- Use **Analyze stars** for FITS and XISF images. This is
  independent of plate solving and catalog downloads: the native core decodes
  the source file directly, measures HFR/FWHM, and returns a nine-cell sensor
  tilt summary. The Windows inspector and overlay menu keep these measured
  stars distinct from plate-solve detections. Interactive analysis first runs
  the bounded binning-2, sensitivity-30 pass; if it measures fewer than 200
  stars, the core retries with a relaxed SNR gate and, if still below target,
  native-resolution unblurred detection. It returns one complete pass rather
  than merging measurements from different scales.

During 0.7.1 validation, a registry-backed managed end-to-end test increased a
real C925 FITS image from 71 strict-pass stars to a 146-star
adaptive pass with all nine cells reliable. A dense real XISF image stayed
bit-for-bit identical at 468 stars because its first pass met the target;
both returned a ready native triangle. The test preserved the exact native
triangle data and formulas and confirmed that analysis did not modify either
source. Measured-star circles, the sensor-tilt grid, and the optional
**Parallelogram tilt diagram** and **Triangle tilt diagram** use the same
image-space overlay scene for the live viewport and full-resolution 8- or
16-bit composited export. The Triangle diagram consumes three native adjustment
regions and becomes available only when their native readiness verdict is
satisfied. Direction lines remain hidden unless the native response explicitly
guarantees normalized major-axis orientations; sparse regions are withheld,
and tilt should be confirmed across multiple frames rather than inferred from
one exposure.

| Measured stars and sensor grid | Parallelogram tilt diagram |
| --- | --- |
| ![A measured-star overlay and nine-region sensor-tilt grid beside the HFR, FWHM, noise, corner-tilt, and curvature inspector](docs/images/star-analysis-tilt.jpg) | ![A four-corner HFR parallelogram tilt diagram beside the sensor analysis inspector](docs/images/parallelogram-tilt-diagram.jpg) |

## Native Explorer previews and thumbnails

The all-users MSI registers Seiza's native thumbnail and Preview Pane providers
for `.fit`, `.fits`, `.fts`, and `.xisf`. Explorer hosts them in isolated shell
processes; neither component loads WinUI, .NET, catalogs, or solving code.
Thumbnail and preview rendering is bounded for large inputs, and install,
repair, and uninstall notify the shell immediately so associations refresh
without a Windows restart.

| FITS capture sequence | XISF processing folder |
| --- | --- |
| ![Autostretched FITS content thumbnails in Windows File Explorer](docs/images/explorer-fits-thumbnails.png) | ![Mono and color XISF content thumbnails in Windows File Explorer](docs/images/explorer-xisf-thumbnails.png) |

## Color stacking and calibration

Open **Color stacking** from the main toolbar to combine linear R, G and B
stacks, optionally with luminance, or calibrate an existing RGB/OSC stack.
Channel stacks must already share an alignment reference and pixel grid;
matching dimensions alone are not enough. Save stable snapshots from each
live filter stack first. Composition does not perform another registration.

Gaia calibration is intended for broadband color, not narrowband palettes.
The dialog can explicitly download the offline Gaia photometry catalog into
the configured catalog directory. The default workflow solves/verifies the
composed image using your solve catalogs, then performs native photometric
calibration before any display stretch. Turning verification off uses the
image's existing WCS. Missing catalogs, insufficient stars and other skipped
outcomes are reported without publishing a partial result.

Results are separate linear FITS or XISF files; source stacks are never
modified. Output is staged beside the destination and published only on
success. Calibrated files retain their WCS and a `SEIZAPCC=GAIA` marker.
Seiza uses linked RGB or luminance-preserving stretches for marked files on
reopen, preview and display export, keeping their calibrated color balance.
An already marked image cannot be calibrated again; use its original stack.

The **Narrowband, continuum and RGB stars…** button opens the new color tools:
HOO/SHO display balance with optional broadband structure and green reduction,
validated stellar continuum fitting and signed linear subtraction, independent
RGB star stretching, and restoration of either linear-extracted or already
prepared stars. Inputs must be registered FITS/XISF snapshots. Fits are reviewed
before subtraction and saved plans are bound to exact source hashes.
The dialog shows required sources first, with optional processing settings
collapsed. **Build preview**, review the image, then **Save image…**;
continuum analysis shows its fit before building the subtraction preview.
Display results reopen with No Stretch and an explicit 0–1 range; continuum residuals
remain linear, including negative values. See [Color tools](docs/COLOR-TOOLS.md)
for the required input scales, clipping information and fit reports.
Current adoption checks and smoke-test timings are recorded in
[Windows validation](docs/SEIZA-0442-VALIDATION.md).

Directory and live stacking also offer **Learn sensor defects from dithered
lights (no master dark)**. This opt-in native hot/dead-pixel map needs at least
three compatible lights and actual dithering or drift; stationary stars can
otherwise resemble persistent sensor defects. Do not enable it with a master
dark. Live stacks wait for three compatible frames per filter, learn once,
and retain that fixed map in their checkpoint, including after restart without
the original captures. Changing this policy or its calibration masters requires
a new stack, so a learned correction cannot be combined with a new dark.

Calibration-master caches use the native stacking-output version, so unrelated
core releases no longer force identical masters to be rebuilt.

## Flat quality review

Directory stacking's graded workflow now measures and grades candidates through
the shared coordinator; its Review tab shows exclusions, grouping, matching and
master recipes. For a single flat, use **Inspect Flat** in the Inspector. See
[the current calibration guide](docs/MAC-PR-92-PARITY.md).

In live stacking (and released Windows 0.8.8's directory stacking), choose automatic calibration and enable
**Review flat quality before stacking**. This follows the workflow in
[Mac #76](https://github.com/theatrus/seiza-mac/pull/76): native Seiza measures
the exact selected raw flats, even when the master is reused from cache.
The Calibration Review dialog shows reviewed/suspect/poor counts, individual
flagged frames, preparation warnings, and a separate combined-master prediction.
Continue keeps the same selection; Cancel stops before processing lights.
There is no automatic exclusion, reordering, or replacement of flats.

Set **Saturation level** to the file's raw units (commonly 65535 for 16-bit ADU
or 1 for normalized samples). Optional **Estimate dust distance** needs focal
ratio, pixel size after camera binning, and obstruction diameter as a percentage
of the aperture. For 3.76 µm pixels with 2×2 binning, enter 7.52 µm. Distances are
estimates, not identification of a dirty surface. Steady dust is what flats
correct; vignetting is reported separately, and detection counts across frames
are not counts of unique particles.

Expand **Dust and vignetting details** for more information. The first ten
flagged frames appear initially; **Show all** reveals the rest. **Copy Report**
always includes every finding, native value/limit, illumination grid and feature
geometry, including collapsed details. The combined-master verdict predicts the
selected set; it does not measure the built master or determine which flat
session best matches a light. Existing metadata and pedestal safety gates remain
in force.

Multi-filter live sessions review each new filter before it starts ingestion.
Cancelling one filter's review leaves other filters running; pause/resume the
session to retry. Restored checkpoints retain their existing calibration and do
not invoke a new raw-flat review. Reviews are not cached or persisted. Failed
reviews show an explicit incomplete-review warning, never a passing partial
result. Cancellation waits for the current native measurement to return and
discards the result; source identities are checked around the whole review.

## Directory image stacking

- Directory image stacking registers and combines selected FITS or XISF
  light frames into an unstretched 32-bit floating-point FITS image.
  When **Include subfolders** is on, **Stack** offers FITS/XISF frames from the
  entire opened tree, including collapsed groups. Turn it off to limit inputs
  to the opened folder. Choose light frames in the stacking dialog; relative
  paths distinguish same-named files in its frame and reference lists.
- Stacks can be split automatically by header filter, with filename fallback, with an independent
  reference frame for each filter group. Global or local normalization,
  delta-sigma rejection, registration limits, and calibration match the macOS
  workflow. Choose existing masters or **Calibration files**
  in the Calibration tab. The shared native coordinator grades and matches
  every light, prepares unique master dependencies, and applies complete
  per-light sessions on either canvas. Review quality choices, measured flat
  groups, matches and recipes in the same window. Flats and darks independently
  support automatic grouping or one compatible set across nights. Stop, Keep
  with available calibration and Exclude make incomplete coverage explicit.
  Settings become saved defaults only after choosing an output and starting.
  The existing live-acquisition calibration path is unchanged.
- Stacking runs off the UI thread with per-frame progress, accepted/rejected
  counts, cancellation between frames, and automatic opening of the result.
  Fixed-frame stacks show SNR and noise reduction at progressively deeper
  checkpoints. Expanded mosaics show a [coverage map, overlap, depth and
  alignment statistics](docs/MOSAIC-STACKING.md#inspect-alignment-after-a-stack).
- **Remove transients after stacking**, on by default, reads every accepted
  frame in three passes and rejects satellite and aircraft trails that rejection
  kept in the first frames. If the stack cannot be read again, Seiza saves
  the ordinary stack and says why, except when you explicitly request
  [mosaic background matching](docs/MOSAIC-STACKING.md#match-panel-backgrounds-in-overlaps).
  That option requires successful final integration.

The toolbar's **Stack…** and **Build masters** buttons open separate windows,
even with no images open. Both windows offer **Add frames → Choose
images… / Choose folder… / Choose file list…** (TXT/CSV). Folder imports use
files directly inside that folder. Imports add to the current inputs, ignore
duplicate paths, preserve selections, and report skipped entries. Existing
viewer files prefill the workflows; importing here does not open viewer windows.

In **Stack → Light frames**, Seestar exposures from a folder named `reject`
start deselected. **Include Seestar reject folders** restores those that pass
the enabled quality checks. For 16-bit single-plane Seestar lights, the
app checks for clusters of unusually dark patches before choosing a reference.
It uses the stars to align exposures from the same folder and filter, checking
up to 20 filenames on either side. Adding lights to the same folder
rechecks previously imported Seestar lights there. Automatic selections
can change as the comparison improves. Manual selections are preserved.
Seiza clears
the warning when every suspect patch repeats at the same sky position
in at least two other exposures and moves enough on the sensor to distinguish
it from a fixed obstruction. The check also requires nearby bright structure.
On dark exposures, Seiza also estimates noise from differences between
adjacent sky tiles. For shadows below the usual 64-count floor, at least
six tiles in a 3×3 patch must show a significant dip relative to both
nearby sky and the frame background.

If the local check finds no obstruction, Seiza also looks for a faint
shadow that extends across at least 16 connected tiles. It smooths the
image and checks for brighter sky on both sides of the shadow. These
frames are labeled **Possible obstruction · extended shadow** and use
the same obstruction checkbox.

The **branch** check follows aligned dips across small gaps, allowing
some curvature. The **moving shadow** check looks for fainter dips that
move together across three consecutive exposures, relative to the stars.
It needs timestamped Seestar filenames, matching capture settings and
successful star registration. The **broad shadow** check smooths the
image at two wider scales and looks for a long dip with brighter sky on
both sides. The **edge shadow** check can also catch branches along a
border where only the inner sky is visible. It compares that border
with the same side in at least six nearby exposures and requires a
similar dip within a minute. It needs timestamped Seestar filenames
and enough visible stars. For mosaics with partial overlap, Seiza checks
whether the border still looks darker after aligning the sky. If less
than half the border can be compared, the original edge check stands.

The **curved branch** check fits a longer curve across interrupted
shadows. It looks for dips along all three sections of the curve, a
similar pattern within a minute and at least three exposures within
ten minutes where the path is mostly clear. It uses timestamped
Seestar files with matching capture settings.

The **registered shadow** check aligns nearby exposures by their
stars and subtracts the shared sky background. On mosaics, it can
use a partially overlapping region where at least three references
cover each sampled tile. A candidate must also be visible in the
exposure itself and supported by three other frames within a minute.
All these warnings use the same obstruction checkbox. Short sequences,
isolated shadows and areas with little overlap can still pass.

**Exclude severe trails** looks for long, narrow bright streaks at any
angle, even when the exposure has no shadow warning. Seiza checks that
the line is continuous and brighter than the sky on both sides. Short,
faint or interrupted trails can still pass. For frames with a suspected
shadow and at least 32 star candidates, Seiza also checks for wider trails.
For weaker warnings (under 10% contrast), Seiza can also clear a warning
if every suspect tile is near or above the frame background and shows no
substantial dimming against at least five registered exposures. This helps
at mosaic edges where only part of the nearby sky overlaps. Neither check
overrides the separate `reject` folder choice.

**Persistent edge mark** identifies a small, shallow shadow confined to
three adjacent tiles on the outermost row or column. Seiza clears the
obstruction warning only if the mark stays fixed while the stars move by
at least two tiles. The mark must recur in at least six other exposures
within five minutes, including at least two on each side in time, and in
at least 75% of nearby exposures from the same session. A wider shadow or
another suspect area keeps the warning. Other selection rules still apply.
**Exclude possible foreground obstructions** is on by
default. A percentage beside a flagged file describes the local brightness
drop, not how much of the image is covered. Dark nebulae can also trigger
this check.

**Exclude frames where the star field was lost** also starts on.
Seiza groups timestamped Seestar lights by folder, filename
prefix (target, exposure and filter), header filter, grid size and night
(noon to noon). It looks for several nearby frames with a sharp drop in
star candidates compared with that night's median. A frame must have too
few stars to align or show a large background shift and fail alignment
with typical frames. Clouds, trees and tracking problems can all cause this
warning. The list shows the candidate count and median, both capped at 80.

**Exclude possible cloud or haze** starts on. Some frames can still align
even when clouds obscure most of the field. When a group of frames has
at most a quarter of the usual star count and the sky is at least twice
as bright as usual, Seiza compares the same stars in registered exposures.
It requires at least eight matched stars per comparison and at least two
comparisons showing a drop of 40% or more. The percentage in the list is
the remaining star signal relative to those reference frames. Other sources
of sky glow and dimming can also cause this warning.
Select individual frames to override any rule. **Select all** includes
flagged frames too. No source files are moved.

To build calibration masters without stacking lights, choose **Build masters**
in the toolbar. Choose **Bias**,
**Dark / dark-flat**, or **Flat**, select at least two compatible frames, then
choose **Build and save master…**. Use **Clear frames** to start a new set.
Build one compatible set at a
time; the result reports any frames skipped by the core. Darks can optionally
use a master bias. Flats require a master bias or an uncalibrated master
dark-flat matching their exposure. Masters are saved as FITS images without
star alignment, and no light stack is started.

Choose **Stack…** in the toolbar. Add frames or use the prefilled collection.
Start directly from Stack after automatic matching completes. Expand
**Light frames** to exclude exposures. Choose **Review frame quality** to
measure selected raw lights. If all untagged lights share a filter, enter it
in **Review filter for untagged lights**. This affects review only. Leave it
blank for mixed or unknown bands. When sky-panel grouping is active, review
uses verified panels to compare repeated exposures even when their headers
lack coordinates. Files changed since solving lose their panel association
until you solve them again.

Inspect flags for soft focus, trailing, low star counts, transparency,
obstructions and uneven backgrounds. A dark center can suggest a problem even
if every exposure is affected. Check the original frames before deciding.
**Select flagged** checks the suggested rows. **Exclude selected** deselects
the checked lights for this stack. **Close** and **Cancel** leave the
selection alone. No files are modified. **Select all** restores the full
light list.

**Processing → Registration reference**
lets you choose a reference. Fixed-frame stacks default to the first selected
light. Expanded mosaics of raw lights score up to 17 exposures spread across
each group by default. You can also score every exposure or pick one manually.
When headers or filenames identify multiple filters, separate outputs are enabled
by default. **Review matches** opens evidence and **Done** returns to Stack.

![Selecting light frames and a reference for directory image stacking](docs/images/directory-image-stacking.png)

Seiza reports per-frame progress without blocking the viewer, writes an
unstretched 32-bit floating-point FITS result, and opens the completed stack
automatically. Completed files are published atomically, so a failed or
cancelled write cannot replace an existing output with a partial file. Seiza
also validates every output in a multi-filter batch before stacking begins and
identifies any files that were already saved if a later stack is cancelled.

![A completed full-resolution FITS stack reopened automatically in Seiza for Windows](docs/images/directory-image-stacking-result.png)

## Live folder stacking

Choose **Live Stack** to watch a capture folder while an imaging session is in
progress. Point it at the parent **LIGHT** folder: **Include subfolders** and
**Separate stacks by filter** are on by default. L, R, G, B and other filters
get independent live accumulators, calibration, counts, previews and checkpoints
in one session. New filter groups appear automatically as captures arrive;
an idle L stack does not prevent R from updating. Filter identity comes from
the image header, falling back to recognized filename tokens, not arbitrary
folder names. Files with neither are grouped as **Unfiltered**.

The **All filters** overview shows every discovered filter's latest preview,
frame counts and status together, including waiting, paused and failed stacks.
Tiles reflow as the window resizes and scroll for larger sessions. Select a tile
or use the filter picker to open its detailed preview and SNR chart; switch back
with the **Preview view** toggle. Snapshot and Finish require an individual
filter view, while Pause and save always applies to the whole session.

Change **Preview stretch (display only)** while running or paused to compare Auto
MTF, Median Anchor and Layered across all filters. New filters inherit the current
choice. These redraws never change the integrated linear pixels or exported FITS;
Layered defaults to linked color so both mono and RGB stacks work.

Seiza waits until each FITS or XISF file has stopped changing, checks
that it is a raw, compatible light frame, revalidates it against the active
masters, and registers it into a filter-locked stack. File-system notifications
keep the display responsive, while periodic full reconciliation catches files
that arrived while the folder or watcher was unavailable.

The live window provides a bounded autostretched preview, accepted/rejected
counts, calibration epochs, checkpoint health, and an SNR chart with measured
noise, background, and cumulative exposure when the headers provide it. You
can select a filter to inspect, save a non-destructive FITS snapshot, or finish
that accumulator without stopping the others. Save outputs outside the watched
capture tree to prevent exported stacks being ingested by another group. Native
startup/ingestion is limited to two simultaneous operations; each filter still
retains its own accumulator in memory. Choose Auto MTF, Median Anchor, or Layered
for the session's preview stretch. Finishing publishes
the final 32-bit floating-point FITS stack. When **Remove transients
after stacking** is on, finishing first reads every accepted frame again to
reject trails, so it takes longer; snapshots skip this step.

Live sessions checkpoint the exact registration, normalization, rejection,
calibration, and source-ledger state. **Pause and save** makes the session
resumable; startup validates the newest native context and manifest together
and can fall back to the previous complete generation after an interrupted
write. Existing or automatically built masters can be applied atomically as a
new calibration epoch. **Pause and save all** checkpoints every filter; finished
filters remain finished when the session is reopened. Automatic calibration
prepares masters separately for each filter. Turn **Separate stacks by filter**
off to resume an older single-filter session. Selecting no new calibration while
resuming preserves the masters recorded in the checkpoint.

![A four-frame live stack with a bounded comet preview, accepted-frame status, checkpoint health, and measured-versus-ideal SNR depth chart](docs/images/live-folder-stacking.jpg)

## Signed updater and installer

Seiza 0.1.3 established the signed in-app updater and fixed the installer's
post-install launch behavior:

- Fixed the installer's selected-by-default **Launch Seiza** action so Finish
  opens the installed app in the signed-in user's desktop session.
- The launch now uses WiX's unelevated shell action with the app's full
  installed path instead of a directory-relative executable command.
- Installed copies can discover, verify, and install later releases from
  **More > Check for updates** or **Settings > Check now**.

Other preview highlights still apply:

- GPU-backed FITS and XISF viewing with a cached thumbnail browser and
  image-anchored pan, wheel zoom, and pinch zoom.
- Nine stretch models, ordered adjustment stages, RGB strategies, automatic
  and manual background correction, live histograms, and Richardson-Lucy
  deconvolution.
- Local plate solving with WCS grids, deep-sky contours, named and field stars,
  transients, solar-system objects, and motion vectors.
- Full-resolution clean or overlay-composited export, FITS WCS sidecars, and
  image or processing-adjustment copy/paste.
- Native catalog download, verification, repair, and relocation UI.
- A self-contained, all-users MSI with FITS and XISF Windows file associations.

## Stretch and image processing

- Stretch FITS and XISF data with Auto MTF, Median Anchor, Layered, GHS, Percentile Asinh, Linear, Asinh,
  explicit MTF, or no stretch; stack and reorder stages with live previews,
  undo, and redo.
- Correct additive gradients or multiplicative illumination with adjustable
  strength and automatic, polynomial, or radial-basis background models; the
  flexible radial-basis option includes an extended-detail warning and is
  opt-in during automatic selection.
- Process linear astronomy data with three color strategies and conservative
  Richardson-Lucy deconvolution.
- Copy and paste a versioned set of Seiza processing adjustments through the
  Windows clipboard.

![Modeless astronomy-image processing controls with background correction and deconvolution](docs/images/astronomy-processing.jpg)

## Plate solving and sky overlays

- Blind-solve locally using downloaded catalogs, then draw a WCS grid, field
  center, named and field stars, deep-sky catalog objects and contours,
  transients, and solar-system motion overlays when their catalogs are present.
- Start solving from either the toolbar or the inspector, and export a solved
  TAN/TAN-SIP header as a standards-compatible FITS `.wcs` file.
- Inspect plate-solution quality alongside the image statistics and histograms.

![A solved NGC 7000 FITS image with WCS grid, catalog overlays, solution summary, and histogram inspector](docs/images/solved-overlays.png)

## Catalogs and distance data

Download, verify, repair, and relocate Seiza catalogs from the native Settings
window. **Gaia DR4 (recommended)** covers G≤13 plate solving, color calibration,
offline stellar distances, and sky annotations. Deeper DR4 sets and the previous
DR3 sets are also available. Use the default location or a separate custom
folder for each set.

For parallax video, **Download Offline Distances** installs stellar distances,
object distances, and the object catalog. Solving catalogs are a separate
requirement; installing distances does not replace them. Online stellar-distance
lookup is optional. See the [offline distance guide](docs/PARALLAX-VIDEO.md#offline-distances).

![Catalog status, location, and installation controls](docs/images/catalog-settings.png)

## Image export and Explorer integration

- Export the full-resolution stretched image as PNG, JPEG, or TIFF, either
  clean or composited with the currently visible overlays. FITS and XISF can
  be written as true 16-bit-per-channel PNG or TIFF without passing through the
  8-bit display bitmap.
- Copy and paste rendered images through the Windows clipboard.
- See autostretched FITS and XISF content thumbnails directly in Windows File
  Explorer after installing Seiza, and select a file to inspect the stretched
  image in Explorer's Preview Pane without opening the app. Read about the
  [native Explorer providers](#native-explorer-previews-and-thumbnails).

The maintained [feature-parity matrix](docs/FEATURE_PARITY.md) records the
remaining macOS and Windows integration work.

## Install

Download the [Seiza Desktop for Windows (0.11.3 x64 MSI)](https://github.com/theatrus/seiza-win/releases/download/v0.11.3/seiza-0.11.3-windows-x86_64.msi).
Its [SHA-256 checksums](https://github.com/theatrus/seiza-win/releases/download/v0.11.3/SHA256SUMS.txt)
are published beside it. The installer places Seiza in
`Program Files\Seiza for Windows` for every user, adds a shared **Seiza** shortcut to the Start menu, and registers `.fit`, `.fits`, `.fts`, and `.xisf` with Windows
Default Apps. It also installs native Explorer thumbnail and Preview Pane
providers for those astronomy formats.

The MSI is fully self-contained. It includes .NET 10, the Windows App SDK/WinUI
runtime, Win2D, and the Cargo-locked Seiza Rust core, so installation and first
launch do not download or bootstrap a separate runtime. Windows will request
administrator approval because this is an all-users installation.

System requirements are Windows 11 24H2 or newer on an x64 computer. The MSI
and bundled first-party binaries are Authenticode signed by StackFoundry LLC.
The in-app updater also uses independent Ed25519 signatures to verify its feed
and MSI download.

Check for signed updates automatically or on demand from **More > Check for
updates** or **Settings > Check now**, then download, verify, and open an
in-place MSI update without visiting the Releases page.

## Open FITS and XISF in Photoshop

The separate [FITS and XISF Photoshop plugins](https://github.com/theatrus/xisf-photoshop)
let you open and save astronomy images directly in Photoshop using Seiza's codecs.
Import as Float32 or rescaled 16-bit integer, optionally debayer Bayer mosaics to
RGB, and save at the document's 16- or 32-bit depth by default.

Download the **Windows x64 installer** from the
[latest release](https://github.com/theatrus/xisf-photoshop/releases/latest).
Close Photoshop, run setup, approve the administrator prompt, and restart
Photoshop. Setup installs both formats in Adobe's shared plugin folder, handles
updates and detected older manual copies, and supports uninstall through Windows
Settings while preserving preferences. Starting with 0.5.0, the installer and
plugins are Authenticode signed by StackFoundry LLC. A plugin ZIP is also
available for manual installation.

Configure defaults under **Help → About Plug-In → FITS/XISF**. Starting with
plugin 0.5.0, same-format saves retain source headers and metadata; switching
formats copies compatible FITS keywords on a best-effort basis. Keep your original
FITS/XISF files: 16-bit import rescales the image and loses absolute scale and
precision. Re-solve astrometry after geometric edits, and use PSD/PSB to retain
Photoshop layers. See the
[metadata retention limits](https://github.com/theatrus/xisf-photoshop#metadata-retention).

## Build and test

Open a FITS/XISF folder or image list for one panel or pointing and choose
**Analysis report** in the toolbar. The dialog shows completed-frame counts,
current work, elapsed time, and estimated time remaining in the active phase.
Cancel stops at the next safe checkpoint before saving. Completed reports are
saved under `%LOCALAPPDATA%\Seiza\AnalysisReports` and can open in your browser.
See the [native ABI notes](docs/ABI.md) for the analysis version and callback.

To build a self-contained portable test ZIP, run `scripts\build-portable.ps1`.
Close the installed copy before launching the extracted `Seiza.App.exe`.
See [portable test instructions](docs/ANALYSIS-PORTABLE.txt).

Install:

- Visual Studio with the **WinUI application development** workload
- .NET 10 SDK
- Rust 1.99.1 with the `x86_64-pc-windows-msvc` target (pinned in
  `rust-toolchain.toml`, CI and release builds)

Then build the app and native core:

```powershell
.\scripts\build-rust.ps1 -Test
dotnet build Seiza.slnx
```

Build the self-contained all-users WiX MSI:

```powershell
dotnet build packaging\windows\Seiza.App.wixproj `
  -c Release `
  -p:SeizaVersion=0.11.3
```

The installer is written to `dist`. See the
[installer notes](packaging/windows/README.md) for its layout and smoke test.
The maintainer [release guide](docs/RELEASING.md) covers versioning, validation,
tagging, publication, and recovery. The [signed update guide](docs/AUTO_UPDATE.md)
documents the updater trust model and appcast generation.

## Architecture

WinUI 3 and C# own Windows lifecycle, controls, accessibility, and settings.
Win2D owns interactive image and vector-overlay presentation. The published
`seiza-cabi` Rust crate and its crates.io dependencies own decoding, FITS/XISF
processing, statistics, catalogs, WCS, and solving. `Cargo.lock` selects exact
versions, and the About dialog reports the C ABI version and packaged source
commit. A separate native Rust COM DLL renders FITS/XISF thumbnails and Preview
Pane images inside Windows' isolated shell-extension hosts; it does not load
WinUI, .NET, catalogs, or solving code.

See [Architecture](docs/ARCHITECTURE.md) for component boundaries and
performance rules.

### Testing a local Seiza Core

For a pre-release Core build, set `$env:SEIZA_CORE_SOURCE` to the absolute
path of the Seiza workspace before building the app. The Windows build compiles
its locked C ABI, records its Git revision and audits the native DLLs. Shell and
platform libraries keep using the application lockfile. Leave this variable
unset for the pinned registry version. The frame review button appears only
for raw exposures when the loaded C ABI provides both quality functions.
