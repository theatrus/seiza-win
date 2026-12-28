# Expanded mosaic stacking

Expanded stacking shipped in Windows 0.8.6. Windows 0.9.3 follows
[Mac #96's simplified setup](MAC-PR-96-PARITY.md), using published
Seiza/C ABI 0.49.0 and stacking 0.57.0 dependencies. The older screenshots below
record the 0.8.8 layout; see the UI guide for the current tab and action names.

## GPU preference

In **Settings → Stacking performance**, **Use GPU for stacking** defaults on
(automatic). Turn it off for CPU-only processing. This applies to new fixed and
expanded batch stacks and new live stacks, including defect learning and final
reintegration. Seiza uses Direct3D 12 or another available native backend and
falls back to CPU processing if a GPU operation is unavailable. Small frames may
remain on the CPU even when enabled. GPU rounding can differ from CPU results;
byte-identical outputs are not promised.

**GPU planning budget (MiB)** defaults to **0 / automatic**, which uses the
device's capacity. Set a smaller positive budget to leave room for other
programs: a large accumulator moves onto the CPU sooner, and reintegration uses
smaller bands. This is a planning budget, not a strict ceiling on allocations;
other frame kernels, staging buffers and the idle pool can use more memory.
Values above device capacity are clamped by the core. This is separate from the
maximum canvas limit below.

Active live stacks retain their settings. When reopening a saved stack, the app
uses the **current GPU mode and budget** through the published GPU-resume API.
An otherwise compatible checkpoint keeps its accumulator, frame counts and
configuration fingerprint; a notice explains a policy change. New checkpoints
record the new policy. Processing-option changes still require a compatible
session. Both preferences persist immediately and across app restarts.

![Native Windows GPU mode and planning-budget controls](images/stacking-gpu-budget-settings.png)

## Stack selected lights on an expanding canvas

1. Open images, a directory, or a TXT/CSV image list and choose **Stack…**
   in the toolbar. To start without open images, choose **Mosaic…** on the
   opening screen, then **Add frames**; **Expanded mosaic** is already selected.
2. On **Stack**, choose **Stacking mode → Expanded mosaic**. Automatic calibration
   matching starts for mixed collections. No sky-panel analysis or review approval
   is required when calibration is complete.
3. Choose **Stack…**, then an output file or folder. Seiza determines the canvas
   dimensions from the registered panels and sets a memory limit automatically.

Each output registers its selected lights onto one expanding canvas. Inputs can
come from different folders, and panels can connect through other panels. No
sky-panel analysis or pre-solving catalogs are required. Star registration
decides which lights join; disconnected images may be rejected. Filter splitting
creates one output for each filter; by default they are planned on
[one shared canvas](#one-canvas-for-every-filter). Canvas size and available
resources still bound processing; there is no 512-light selection cap.

![Stacking mode and expanded-canvas ceiling before light selection](images/mosaic-stacking/stacking-mode-first.png)

Windows 0.8.8 controls shown with a synthetic 513-light selection. This
checks selection admission and layout; it is not an integration benchmark.

## One canvas for every filter

On **Stack**, choose **Expanded mosaic**. **Put every filter on one canvas**
appears under **Stacking mode** and starts on. With two or more filter
outputs, Seiza plans one canvas from the lights of every filter and stacks
each filter onto it. The outputs then have the same dimensions and the same
pixel positions, so they can be combined into a color image without
registering them to each other.

- The lights of all filters are star-registered together. A panel that one
  filter covers thinly can connect through another filter's exposures. To be
  matched in brightness, a filter's lights must still overlap one another.
- Each filter still uses only its own lights, calibration masters and
  brightness reference. Nothing is blended between filters.
- The first filter's reference light anchors the geometry when it places the
  lights; see [the anchor check](#the-anchor-check) below. The filter whose
  light anchors the canvas is stacked first. Results stay in the listed order.
- Planning reads every light once more than separate canvases do, and the
  next filter is placed on the grid while the previous stack is still open.
  The automatic memory limit therefore budgets half a canvas more.
- A filter that covers only part of the mosaic gets the full canvas, blank
  where it has no exposures.
- A filter that does not reach the shared canvas is stacked on its own. If the
  combined canvas exceeds the memory limit, no candidate anchor connects to
  another light, or the selection mixes monochrome and color lights, every
  filter is. So is a filter when fewer than half of its lights fit the shared
  canvas. The completion dialog says so, because such an output has a
  different pixel grid.
- Planning a shared canvas reads the lights of all its filters before any of
  them is stacked. A damaged or unreadable light therefore normally stops the
  batch before that canvas's first output is written, and the message names
  the file. Other sky fields, and filters that could not share a canvas, are
  read when their turn comes; outputs already written stay saved.
- Stacks on a shared canvas accumulate in main memory. The GPU still detects
  stars, resamples and integrates.

With **Group by sky position**, outputs share a canvas when their lights
connect through the selected panels of any filter; separate fields and
islands do not. Without it, the selected lights are treated as one mosaic. Turn the switch off to plan each filter on its own canvas, as earlier
versions did. Graded per-light **Calibration files** always plan each filter
on its own canvas, because the core's shared planner takes one set of masters
per filter.

The core omits astrometry when a mosaic with several panel starts is rebuilt
with lens correction, so such outputs carry no WCS; plate-solve one of them.

### The anchor check

Every other light registers to the anchor, directly or through panels that
already joined. A newest light taken after the camera was refitted at a
different angle, or one pointed elsewhere, can match repeated exposures of its
own panel but fail across the narrow overlap with the next panel. That panel,
and every panel reachable only through it, is then left off the canvas.

Before stacking, Seiza plans the mosaic with the default or scored anchor and
counts the lights the planner could not place. When more than a tenth are left
out (and at least three, or over a third of a small set), it tries other
candidates. One replaces the default only when it places at least a tenth
more of the lights. The first of these that also places nearly all of them is
kept at once, otherwise the best of them is:

- for one output, lights from the middle and the quarters of the capture-time
  order;
- for a shared canvas, the first three filters' own references in turn, which
  changes no filter's brightness reference, and then a light from the middle
  of a filter.

Selections of more than 96 lights are first tried on an evenly spaced sample
of about 32 lights. A sample can miss the only light that bridges two panels,
so when no candidate places it, the default is planned in full, and if it
falls short there, so is the best of the others. A candidate that places the
sample, and at least a tenth more of it than the default, replaces the default
without a full plan of the default. The completion dialog says when an
anchor was replaced and why.

An anchor with too few stars is passed over in the same way. One that connects
more panels than the memory limit allows is not used: a single output keeps
its default anchor and says that a larger limit may help, and filters that
were to share a canvas are planned separately. An unreadable light is reported
at once.

On a shared canvas each filter's own first light sets its brightness. When it
leaves more than a tenth of that filter's lights off, another of the filter's
lights is tried in the same way.

A reference picked by hand in **Processing** is never replaced. On a shared
canvas the picked references are the only candidates for the geometry, in
filter order. Preintegrated panels keep their central panel and are never
sampled. The native planner makes every placement decision; the app only
chooses which light to offer it first.

When more than a tenth of an output's lights were not stacked (and at least
three, or over a third of a small set), the completion dialog says so above
the details, with the most common reason.

To replay this on a real project, write one text file of light paths per
filter into a folder, set `SEIZA_TEST_MOSAIC_FILTER_LISTS` to it, and run
`RealFiltersShareOneGridAndKeepNearlyEveryLight` and
`EachRealFilterAloneKeepsNearlyEveryLight`.

## Match panel backgrounds in overlaps

Two more switches appear under **Stacking mode**. Both start on in a new
window.

- **Match panel backgrounds in overlaps** reduces brightness steps between
  panels. Turning it off also disables gradient correction.
- **Correct broad edge gradients** checks for a consistent brightness slope
  along an edge. Turn it off to keep matching without this extra correction.

For both options, use **Global** or **Local background** normalization and
leave **Remove transients after stacking** on under **Processing**. Seiza
remembers your choices while you switch modes in the same window. Fixed
canvases and live stacks do not apply these corrections.

During final integration Core estimates differences between overlapping
panels. Use flat-calibrated lights with similar gains. Strong vignetting or
inconsistent gains can bias those differences.
Compare matching on and off with the same inputs and anchor, especially
across faint, extended emission. Registration errors and gaps in coverage
need separate checks.

Seiza keeps registered frames in temporary storage beside the output and
releases the live canvas before the final integration. Allow roughly four
bytes per registered pixel per channel per accepted frame, plus working
space and the final FITS. For 111 monochrome 26 MP exposures that is about
11 GiB for frame data alone. Seiza removes the temporary cache when the
stack closes. If the requested final integration fails, the error is
reported and the job does not write an unmatched substitute.

### Auriga comparison

![Boundary steps for four Auriga panels with matching off and on](images/mosaic-stacking/auriga-boundaries.png)

The Windows batch path used 12 monochrome lights, Global normalization,
the same anchor and frame order, and no calibration masters or learned
defects. For each horizontal and vertical run of four 32-pixel square
medians A, B, C, D, measure the absolute step
`|(C - B) - ((B - A) + (D - C)) / 2|`. Require positive median coverage
that is constant on either side and changes between B and C. Pair by
position, direction and the two coverage counts. Of 1,242 measurements
with matching off and 1,249 on, 1,239 qualified in both runs. The median
fell from 1.31 to 1.17 ADU. The 99th percentile increased from 5.84 to
6.17 ADU. This checks local transitions, not absolute photometry.

## Orion reference regression

The twelve Orion Ha master lights span multiple nights. Newest-first ordering
picked M42-1-1 at a corner, replacing the central reference selected during
import. With Global normalization and matching off, the Flame Nebula seam
nearly doubled relative to the earlier stack. Sorting solved panels by path
before choosing the center restores M42-2-2 even for reversed imports.

![Orion seam measurements](images/mosaic-stacking/orion-anchor.png)

To replay the local regression, set `SEIZA_TEST_ORION_PANELS` to the folder
of twelve M42 XISF masters and run `OrionKeepsAllPanelsAndTheFlameBoundarySmooth`
with the wide-field Core build. The test stacks in reverse import order,
checks all 12 panels and the reference geometry, then measures the strongest
step near the Flame over 992 rows. The earlier file measured 0.00001852 in
linear sample units and the restored default measured 0.00001850. The limit
of 0.000025 leaves room for numerical variation. This test uses the original
dataset's coordinates and signal scale.

For the chart, divide by each stack's 10th-to-90th percentile span of
16-pixel square medians. The field comparison uses the same 5,698 positions
on the centered canvas with matching off and on. Locate changes in live
coverage between adjacent 32-pixel squares with constant median counts on
either side. Estimate brightness from the median of the four 16-pixel
subtiles in each square and subtract the average slope on either side.
Matching reduced 3,406 steps and increased 2,292. This check cannot establish
preservation of faint emission.

## Inspect alignment after a stack

The expanded mosaic completion dialog shows how many accepted inputs
contributed to each pixel in the final integration. A master counts once,
regardless of the number of exposures in it. The legend gives percentages
of the entire canvas, including blank margins. The thumbnail shows the
most common depth category in each tile. Narrow features may disappear
at this scale. All percentages and depths use full-resolution counts.

Overlap is the percentage of **covered** pixels with at least two inputs.
Mean and peak depth also exclude blank pixels. For color data the app
uses the lowest channel count at each pixel. These are counts, independent
of blending weights. Registration RMS summarizes accepted non-anchor
inputs with matched stars and identifies the largest reported RMS.

Open **Details** below the summary to see the file with the highest RMS,
the estimated seam step, canvas dimensions and processing notes.

The estimated seam step measures changes in the final linear image at
boundaries between two positive depths. On sampled rows and columns,
four consecutive five-pixel medians use the slope correction described
in the Auriga comparison. Each side needs ten pixels of uniform depth.
Color samples use the channel mean. The result is the median absolute
step in image units across at least 16 qualifying positions. Sky structure,
noise and rejection boundaries can affect it. It does not isolate the
background solver's fit error or detect seams at constant depth.

When a panel starts with fewer than 30 matched star pairs, Seiza can retry
the shared lens fit once with another exposure of that pointing. The anchor
stays fixed. The replacement must have more detected stars and pass the
same fit checks. The planning notes name both exposures. If the fit still
fails, Seiza keeps the original plan without the shared correction.

Expand **Lens fit by sensor region** under **Details** when Core
supplies regional statistics. The nine cells follow detector storage order.
In each cell, a panel start needs 12 or more retained star pairs to qualify.
The app shows how many panel starts qualify, the highest RMS among them in
native anchor pixels, and the pair count for that measurement. A highlighted
cell reached 1 pixel RMS. This is a visual cue and does not reject a frame.

**No data** means no panel qualified in that cell. This often happens near
the center when only the edges overlap. The grid describes the fitted stars,
so it cannot establish alignment in unmeasured areas or identify missing
sky coverage. Older Core builds and reopened contexts omit the grid.

## Optional sky-panel analysis

1. Open a collection and choose **Stack**. Choose the stacking mode explicitly.
2. Expand **Sky panels** and enable **Group by sky position**. In **Light frames**,
   select the FITS/XISF lights to analyze, then choose **Analyze panels**. The standard blind-solving catalogs must already
   be installed through catalog setup. At least two lights are required.
3. Review **Select panels to include**. Confirmed sky coordinates group repeated
   pointings into panels and connect overlapping panels into sky fields. Check
   a panel to include all its exposures, or expand it to select individual lights.
   **Select all** includes only successfully solved lights in this mode; **Deselect all** clears
   the selection. Calibration, unsolved and unverified-header inputs are listed
   under **Excluded**, never silently included.
4. Review the selected-light/output summary. Unrelated sky fields produce separate
   outputs; header-first filter splitting remains available. Removing a connecting
   panel splits disconnected regions into separate outputs, including within
   each filter. Each output needs at least two selected lights (one exposure in
   each of two overlapping panels is sufficient).
5. Analysis keeps the chosen **Fixed reference** or **Expanded mosaic** mode and any custom overlap. Review the
   stacking/calibration options, then choose **Stack…**. For
   multiple outputs, choose a folder and base name; field/filter suffixes are
   appended. Registration still checks every selected light and reports failures.

Grouping uses approximate TAN/SIP sky footprints, not filenames or a close RA/Dec
center alone. At least 85% mutual coverage groups repeated pointings; 5% connects
panels. Repeat clustering checks every member, preventing a chain of dithers from
collapsing a whole mosaic into one panel. These are grouping heuristics, not a
guarantee that star registration will succeed. Solves require star confirmation;
an unchecked embedded WCS is insufficient. Native Seiza performs all WCS transforms.

Cancellation discards the incomplete analysis and retains any previous complete
selection. Sources are checked for replacement/modification during solving and
again before stacking. No WCS is written to the input images. Re-solving resets
the panel selection; switch back to manual mode to change the input list or
override automatic grouping.

Large selections use smaller native row batches (at most eight rows and about
4096 pair comparisons, or one row). Cancellation is checked during footprint
preparation, between batches and during grouping. The full footprint matrix
still uses time and memory proportional to the square of the solved-light
count; removing the selection cap does not make this analysis linear.

The released graded **Calibration files** workflow follows
[Mac #92](MAC-PR-92-PARITY.md). Calibration matches automatically; inspect per-light sessions in Review when
needed. No separate analysis or master-building step is required. The native session-aware opener calibrates each planning input
before detecting stars and planning its footprint, then retains those same
assignments for integration and replay. Several flat/bias/dark sessions can
contribute to one output. Windows 0.8.8's older one-set workflow remains the
behavior of the currently published application.

![Automatic coordinate-grouping setup in the native Windows dialog](images/mosaic-stacking/automatic-setup.png)

![Native panel selection with expandable individual exposures](images/mosaic-stacking/panel-selection.png)

The captures use diagnostic crops and repeated copies of an M31 image, plus an
unrelated M101 field and a calibration flat, passed through the real catalog
solver. They illustrate grouping/selection, not independently captured exposures.

## Choosing a canvas

Import prestacked **Master Light** panels together in a separate stack. If the
same folder contains raw lights or calibration files, Seiza sets the integrations
aside to avoid counting the same exposures twice. In fixed-reference mode,
Seiza suggests a central panel when all panels have sky coordinates. You can
choose another reference in Processing. Prestacked panels skip sensor defect learning.

Open **Stack** and choose **Stacking mode** at the top:

- **Fixed reference frame** keeps the existing reference-sized grid and 60%
  default minimum overlap.
- **Expanded mosaic / dithered edges** plans a canvas for connected overlapping
  panels or preserves a dithered stack's outer edges. Panels can connect through
  other panels and differ in rotation. For three or more prestacked panels
  with sky coordinates, Windows sorts full paths and moves a central panel
  to the front of each filter group. For raw lights, smaller groups or
  incomplete sky coordinates, the newest light anchors the geometry
  and photometric scale by default, unless [the anchor check](#the-anchor-check)
  finds that it cannot connect the panels. Choose a different reference or enable
  reference scoring in Processing to override it. With an override, remaining lights follow
  capture-time order, with undated images last. Each light is integrated once.
  The default minimum overlap becomes 5%. Custom overlap values are retained
  when switching modes.

Existing **Similarity**, **Affine**, **Quadratic**, weighting, calibration and
transient-removal controls remain available. Expanded canvases support **None**,
**Global**, and **Local background** normalization. **Local** requires a fixed
canvas; choosing it for a mosaic disables starting the run and explains the
alternative before any inputs are read. Quadratic follows field distortion.
Earlier published stacking 0.44.0 includes the expanded Local background
sky/color fix and improved mild-lens distortion fitting.
Planning/lens notes appear in the completion summary,
including lights that did not join the plan. Per-light rejections are still
reported. An output requires at least two accepted lights.

**Automatic canvas memory limit** checks available RAM and remaining commit
capacity before each mosaic. It budgets 75% of the smaller amount at an
estimated 40 bytes per sample, up to 1,024 million samples. Filters that
share a canvas budget 60 bytes per sample. A monochrome
pixel uses one sample and an RGB pixel uses three. The planner allocates
the canvas to fit the aligned panels. If memory is tight, close other apps
and retry. To specify a ceiling yourself, turn off the automatic limit under
**Processing → Registration and memory limits** and set **Maximum canvas**.
Planning can be
cancelled; the core checks cancellation between reading lights. An individual
read/registration is synchronous and cannot be interrupted mid-operation.

Expanded canvases cannot use Bayer drizzle or a shared fixed alignment image.
Filter mosaics share a grid for RGB/LRGB composition only through
[one shared canvas](#one-canvas-for-every-filter); with that switch off, or
with graded calibration, they plan independently. Live acquisition retains its fixed canvas: this API
plans from a complete input list rather than growing a future capture stream.
Binned/superpixel stacking and drizzled/full-resolution reintegration are not
new UI controls in this change.

![Native Windows expanded mosaic canvas controls, showing an example 32-million-sample ceiling](images/mosaic-stacking/canvas.png)

![Four-panel synthetic mosaic output rendered by Seiza](images/mosaic-stacking/example-result.png)

Synthetic demonstration: four overlapping 480 × 360 FITS panels containing
procedural stars and diffuse emission were integrated by the production batch
stacker into a 760 × 541 canvas (four accepted, zero rejected). This is generated
test data, not an observed sky image; the result uses Seiza's normal image renderer.

## Viewing large mosaics

The Windows viewer opens mosaics wider or taller than the graphics device's
single-bitmap limit (commonly 16,384 pixels). Large display images use Win2D
virtual bitmaps with on-demand GPU caching. Fit, zoom and pan retain the source
resolution; small images keep the normal resident-bitmap path. Full-size
pixel sampling uses the same display samples across cached regions.

Clipboard and 8-bit PNG/JPEG/TIFF exports encode those samples directly, without
an oversized GPU target. Overlays for both 8-bit and 16-bit exports render in
bounded tiles at the original image coordinates. Display colors and output
dimensions are preserved. Source rendering still needs enough CPU memory for
the complete image, and managed pixel-buffer and output-format limits still
apply; this does not add disk-backed scientific processing.

Regression checks cover 20,001-pixel-wide and 20,003-pixel-tall images, exact
pixels beyond 16,384, hardware-default/software rendering, filtered fractional
zoom, overlay continuity and lossless PNG/TIFF round trips. See the
[Windows validation notes](SEIZA-0442-VALIDATION.md) for the interactive scope.

## Faster solver: measured against 0.39.0

The existing bounded image-solve entry point now uses Seiza's shared image-file
solver, faster blind candidate selection and full-catalog refinement. Viewer
and parallax solving receive those improvements without a separate Windows
solver implementation. Existing cancellation, 120-second limit, scale range
0.1–20 arcsec/pixel and default SIP order 0 are retained.

Local measurements on an Intel Core i7-12700H use the exact old and new registry-built C ABI DLLs, the
same existing catalog/index and unmodified source images. Each row is the
median of three runs after warming the filesystem cache. No claim is made for
cold-start speed or all fields/hardware.

| Image | Solve route | 0.39.0 | 0.40.1 | Matched stars | RMS (arcsec) |
| --- | --- | ---: | ---: | ---: | ---: |
| Tulip JPEG | Blind | 2,024 ms | 350 ms | 88 → 495 | 0.819 → 0.475 |
| Big Q TIFF | Blind | 2,672 ms | 655 ms | 108 → 388 | 1.909 → 1.512 |
| M31 FITS | Checked header | 267 ms | 198 ms | 116 → 584 | 0.935 → 0.662 |

All three source hashes remained unchanged. These are end-to-end C ABI calls,
including result/overlay assembly, not only the inner solver's timer.

A follow-up with the published **0.41.0** DLL built using Rust **1.99.1** returned
medians of **319 ms** (Tulip), **720 ms** (Big Q) and **212 ms** (M31), again over
three calls per unmodified source. The historical table above was measured with
the earlier compiler; these follow-up figures are not a controlled compiler
comparison or a cold-start claim.

## Adoption and review notes

The 0.44.2 adoption includes the GPU memory planner, ahead-of-time frame
preparation, parallel blind-registration scoring, early expanded/Local
normalization rejection, and RC-Astro's Windows console-window fix. The app
uses the published GPU-resume export to apply current policy to existing
accumulators. A native 0.42.0 checkpoint reopened under 0.44.2 with unchanged
dimensions, counts, source ledger and configuration fingerprint after changing
to CPU-only with a 4096 MiB budget.

This update covers the existing raw-light stacking workflows and adds the
[narrowband, continuum and RGB star tools](COLOR-TOOLS.md). The newer
registered-panel background-matching API takes already aligned panel
integrations; it does not run implicitly on raw-light mosaic stacks.

The C ABI SNR result grew an appended `bin_factor` field in 0.40. The Windows
binding now reserves the full 80-byte x64 struct, with a regression test for
size and field offset. The old allocation could corrupt the managed stack.
State validation also accepts the planner's empty, unintegrated canvas without
mistaking it for a missing shared-reference image.

Upstream mosaic fixes [#338](https://github.com/theatrus/seiza/pull/338) and
[#339](https://github.com/theatrus/seiza/pull/339) are included in the published
stacking 0.44.0 adoption. Core/C ABI 0.41.0 also includes faster banded batch
loading and neutral clipped-color calibration. The earlier solver table is a
historical 0.40.1 comparison, not a new 0.41.0 benchmark or Rust-compiler comparison.
