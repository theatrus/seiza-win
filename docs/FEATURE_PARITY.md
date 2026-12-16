# Feature parity

This is the maintained product-parity checklist between Seiza for macOS and
Seiza for Windows. It tracks user-visible behavior, shared-core readiness, and
Windows-specific integration separately so a feature is not marked complete
merely because its Rust implementation exists.

## Shipped desktop baseline

[Windows 0.11.1](https://github.com/theatrus/seiza-win/releases/tag/v0.11.1)
and [macOS 0.11.1](https://github.com/theatrus/seiza-mac/releases/tag/v0.11.1)
ship Seiza Core and C ABI 0.72.5 with stacking 0.84.0.

| Capability | Windows and macOS 0.11.1 |
| --- | --- |
| Analysis reports | HTML measurements and integration-depth charts for an open FITS/XISF collection. |
| Expanded mosaics | Overlap background matching and optional broad edge-gradient correction. Both require Global or Local background normalization and final transient removal. |
| Local AI | Denoise, measured-profile Sharpen, and Star Removal with four aligned FITS outputs. Windows runs on x64 and macOS AI runs on Apple silicon. |
| Catalogs | Gaia DR4 solver sets include G≤17 and G≤20. Selecting G≤20 supplies more faint-star positions when using Star Removal on solved images. |
| Native integration | File Explorer thumbnails and previews on Windows. Finder thumbnails and Quick Look on macOS. |

See the [desktop release notes](https://seiza.fyi/releases) for user-facing
changes. The earlier rows retain their validation baselines.

## Historical baseline

- macOS reference: `main` at
  [`c8e4f07`](https://github.com/theatrus/seiza-mac/commit/c8e4f07bd77963a92c39ac7e1bc65c87df93225a)
- Seiza core reference: crates.io `seiza-cabi 0.18.8` from
  [`cfd4293`](https://github.com/theatrus/seiza/commit/cfd4293c81c61e420b1b23bfaf8dc9b284918fda),
  resolving `seiza-stars 0.1.3` and
  [`seiza-stacking 0.11.4`](https://github.com/theatrus/seiza/commit/d17fad906d83f91920489e3af9e87f7f344a014e)
- Windows reference: `v0.7.0` at
  [`ccecf1e`](https://github.com/theatrus/seiza-win/commit/ccecf1e1c3e740855376cccb52934163f4b3afb7)
- Last audited: 2026-08-23

Update this baseline and the affected rows whenever the macOS app gains a
feature or changes an interaction. A Windows feature is **Complete** only after
the WinUI surface, accessibility behavior, error states, and a real runtime
test exist.

| Status | Meaning |
| --- | --- |
| **Complete** | Available and runtime-tested in the Windows app. |
| **Partial** | Some Windows behavior exists, but parity or validation is incomplete. |
| **Core ready** | Rust/C ABI data exists; C# models or WinUI presentation are missing. |
| **Planned** | No usable Windows implementation yet. |
| **Deferred** | Intentionally outside the first parity release. |

## Seiza 0.48 image I/O adoption

The image I/O adoption landed with published Seiza 0.48.0 crates; Windows 0.9.3
uses published 0.49.0 crates, with no temporary Git pin.
Shared header and bounded window reads, cache invalidation, header-first filter
identity and Windows junction handling have native-backed application tests.
Browser regrouping and Inspector source-pixel controls are implemented; their
interactive validation remains **Partial** from the earlier audit; this stacking
UI review does not re-audit those controls. See the
[adoption guide](IMAGE-IO-048.md) for behavior, dependency provenance and limits.

## Mac #96 stacking UI parity (Windows 0.9.3)

[Mac #96](https://github.com/theatrus/seiza-mac/pull/96) is followed by Windows'
File → Stack images command, compact Stack summary and calibration progress,
collapsed light selection, Processing-only references/memory limits, Review
matches/Done navigation, failure-only retry and Review → More → Refresh from files.
Native policies and processing defaults are unchanged. See the
[comparison and validation](MAC-PR-96-PARITY.md).

## Mac #92 calibration parity

Scoped against merged [Mac #92](https://github.com/theatrus/seiza-mac/pull/92)
head `3c09a71245505890352bd364597831c61d9fff62`, using published Seiza/C ABI
0.47.0 (calibration 0.11.0, stacking 0.54.0). This supersedes the older
single-set directory-calibration row below; the older global baseline has not
been re-audited. See [the detailed comparison and validation](MAC-PR-92-PARITY.md).

| Capability | Windows branch | Scope |
| --- | --- | --- |
| Native graded file/library coordinator | Implemented | Direct C analyze → reviewed execute → source verify; native caches, quality choices, families, cohorts, recipes, retries, pedestal and corrections. |
| Per-light fixed/expanded sessions | Implemented | A→B→A, session-aware raw planning, full gates and candidate-specific fixed references; transient replay, source/master protection. |
| Calibration controls and review | Implemented | Stack/Calibration/Processing/Review tabs; native global/per-rig settings, independent flat/dark modes, Stop/Keep/Exclude, quality/group/side choices and four evidence views. |
| Mixed folders and flat inspection | Implemented | Native role routing leaves calibration browsable; linear flat levels, clipping, grade, dust/optics, vignetting and illumination. |
| Full PSF Guard catalog UI and live acquisition migration | Outside Mac #92 | Existing Windows live workflow is retained; automatic cache eviction is absent on both hosts. |

## Viewer and navigation

| Capability | macOS current | Windows | Windows gap / acceptance criterion |
| --- | --- | --- | --- |
| FITS, XISF, JPEG, PNG, and TIFF opening | Available | **Complete** | XISF uses the Cargo-locked crates.io `seiza-xisf` decoder through `seiza-cabi`; keep the supported-extension lists synchronized. |
| File and folder picker | Available | **Complete** | — |
| Drop file/folder into the active viewer | Available | **Complete** | — |
| Mixed-format folder collection and natural ordering | Available | **Complete** | — |
| Previous/next and arrow-key navigation | Available | **Complete** | — |
| Replace the active viewer contents when opening another item | Available | **Complete** | — |
| Multiple document windows and file activation routing | Available | **Complete** | One process owns independent document sessions; Open, Ctrl+N, and redirected FITS/XISF file activations reuse an empty window, focus an already-open document, or create a new window. |
| Thumbnail drawer | Available | **Complete** | Runtime-tested virtualized WinUI rail on a mixed 26-image XISF/TIFF folder, with direct selection and accessible file names. |
| Memory/disk thumbnail cache and adjacent prefetch | Available | **Complete** | Bounded memory LRU plus `%LOCALAPPDATA%` PNG cache keys source path, size, timestamp, thumbnail version, and dimension; visible rows and adjacent items share in-flight work. |
| Cached preview while full resolution loads | Available | **Planned** | Never blank an already available preview during a full render. |
| Mono FITS/XISF autostretch | Available | **Complete** | Runtime-tested against telescope FITS and XISF data. |
| XISF linear processing | Available | **Complete** | Uses the same stretch stack, background correction, deconvolution, histograms, and source-header inspector as FITS; runtime-tested on telescope XISF data. |
| Planar RGB and Bayer/OSC rendering | Available | **Partial** | Core path exists; add representative RGB and Bayer fixtures and visual QA. |
| Seven astronomy-image stretch methods | Available | **Partial** | Auto MTF and GHS are runtime-tested through the Windows editor; complete a visual fixture matrix for Percentile Asinh, Linear, Asinh, explicit MTF, and No Stretch. |
| Ordered stretch stages | Available | **Complete** | Modeless editor adds, selects, removes, and reorders stages; a GHS plus identity stack is runtime-tested through the upstream C ABI. |
| Color strategies | Available | **Complete** | Linked Channels, Per Channel, and Preserve Luminance Color replace the old three-item RGB menu and share the macOS JSON contract. |
| Background correction models | Available | **Complete** | Seiza 0.14 subtract/divide correction exposes amount plus automatic, polynomial, and radial-basis models with safety warnings, validation, live preview, history, clipboard round-trip, folder-navigation persistence, legacy-recipe compatibility, and fitted-model/sample diagnostics. |
| Light Richardson-Lucy deconvolution | Available | **Complete** | Shared Rust runs background correction, deconvolution, then display stretch; the native controls, bounded live preview, full-resolution commit, validation, and inspector provenance are runtime-tested on a 261 MB planar-RGB FITS frame. |
| Debounced live stretch preview | Available | **Complete** | Latest valid draft renders at a bounded 2,048-pixel dimension without replacing the committed full-resolution bitmap. |
| Save/Cancel and stretch undo/redo | Available | **Complete** | Runtime-tested full-resolution commit, cancel restoration, and Ctrl+Z/Ctrl+Shift+Z history. |
| GHS symmetry-point image picker | Available | **Complete** | Runtime-tested end to end: the modeless panel hides, the viewer samples median 3 x 3 Rec.709 display luminance, protection bounds clamp, and the panel returns with a fresh preview. |
| Modeless/detachable stretch panel | Available | **Complete** | Native DPI-aware Windows tool window leaves the viewer undimmed and interactive while previews render. |
| Input and display histogram inspector | Available | **Complete** | Native 256-bin RGB/mono plots use the macOS robust 98th-percentile interior-bin ceiling and expose accessible histogram names. |
| Transfer-curve inspector | Not present | **Deferred** | Track as a shared future enhancement rather than a current macOS parity gap. |
| Fit, pan, wheel zoom, and toolbar zoom | Available | **Complete** | — |
| Pointer-anchored pinch/touch zoom | Available | **Partial** | Native scale/translation manipulation preserves the touched image point without rerendering; final touch-hardware QA remains. |
| Image dimensions, format, and color-kind status | Available | **Complete** | — |
| Image statistics and source-header inspector | Available | **Complete** | Native right-side inspector includes all statistics plus searchable, selectable, and copyable FITS/XISF source headers. |
| Detailed loading and native error states | Available | **Complete** | — |
| Export stretched image without overlays | Available | **Complete** | Runtime-tested at the full 6,248 x 4,176 source resolution. |
| Export with visible overlays | Available | **Complete** | Uses the same Win2D renderer and layer state as the live viewport. |
| PNG, JPEG, and TIFF export | Available | **Complete** | Native Save As picker selects the encoder from the chosen extension. |
| 16-bit PNG/TIFF export | Available | **Complete** | FITS/XISF exports request full-resolution RGBA16 directly from `seiza-cabi`, preserve it through optional overlay compositing, and encode with WIC without passing through the 8-bit viewport. JPEG and imported raster sources remain 8-bit. |
| Copy/paste image | Available | **Complete** | Runtime-tested full 6,167 x 4,094 XISF render through the Windows bitmap clipboard, including Windows BMP/DIB normalization back to a PNG source. |
| Copy/paste processing adjustments | Available | **Partial** | The versioned schema round-trips the ordered stretch stack, color strategy, complete Seiza 0.14 background configuration, and deconvolution with validation and undo; final interactive clipboard QA remains. |
| Directory image stacking | Available | **Complete** | Native WinUI frame/reference selection, filename-filter grouping, normalization, delta-sigma rejection, registration limits, progress/cancel, 32-bit FITS output, and automatic result opening match macOS. Runtime-tested through `seiza-cabi` by registering two 6,248 x 4,176 telescope FITS frames and reopening the 104,371,200-byte output. |
| Calibration-frame preparation | Available | **Partial** | Windows header-probes raw bias, dark, dark-flat, and flat libraries; delegates target/proximity/alternate-anchor/coherent-session matching to shared Rust; builds masters in dependency order; verifies accepted/skipped provenance and the written master's preserved sensor/optics metadata; reports field-specific mismatches; rejects unsafe flat calibration; and reuses a fingerprinted atomic cache. Seiza uses a 2-degree default rotation tolerance, permits session master swaps without judging them against the already-integrated reference, and accepts unknown fields in older chosen masters while still rejecting recorded conflicts. A recognized filename filter can identify a target light with no FILTER header. A selected frame that cannot be inspected or is not a raw light is set aside from matching with a warning instead of refusing the batch, matching macOS. Each directory group and live epoch still requires one common safe master set; psf-guard-style automatic partitioning into multiple calibration sessions remains follow-up work. |
| Stack SNR analysis | Available | **Complete** | Directory and live stacks measure the native accumulator at doubling depths plus the final depth and present noise improvement against the square-root ideal. Runtime-tested with four distinct 6,248 x 4,176, 30-second telescope FITS lights: measured noise fell from 41.76 at one frame to 19.83 at four frames, a 2.11x improvement against the ideal 2.00x. |
| Resumable live folder stacking | Available | **Complete** | A native WinUI window watches and reconciles stable FITS/XISF arrivals, locks one compatible filter/camera geometry, renders bounded previews, snapshots or finishes FITS output, and checkpoints exact native online state with current/previous generation recovery. Runtime-tested end to end through pause, app relaunch, exact resume, new-file ingestion, a 104,371,200-byte non-destructive snapshot, final export, and completion-tombstone retirement. |

## Parallax video (0.8.x)

This slice is audited against [seiza-mac #56](https://github.com/theatrus/seiza-mac/pull/56)
at `48469d6f3588ac651cd13d3ba0689ac187583344` (2026-10-10), independently of the
historical baseline above. It shipped in the 0.8.0 release on published
`seiza-cabi 0.25.1` and `seiza-parallax 0.2.1`; 0.8.1 uses published
`seiza-cabi 0.27.0` and `seiza-parallax 0.4.0`, including dust maps, with no
vendored renderer or crate patch. Dust-map round trips, live camera edits,
source protection, cancellation and safe workspace closure have additional
automated coverage beyond that original parity audit. Windows 0.8.3 uses
published `seiza-cabi 0.30.1` and `seiza-parallax 0.7.0`, adding prepared-scene
tour generation, custom plane masks/stop depths, painted dust, artwork and
PNG/MOV/MKV output. Automated and actual-session validation does not imply a
manual UI pass for these new controls.

| Capability | macOS #56 | Windows | Validation / remaining acceptance criterion |
| --- | --- | --- | --- |
| Independent source snapshot and retained WCS | Available | **Complete** | Native windows opened a real 6,248 × 4,176 FITS snapshot with committed stretch and a 9,595 × 6,346 RGB16 Iris TIFF with solved coordinates. Lossless WIC raster snapshots retain 16-bit distinctions and normalize orientation; originals are not modified. |
| Source/depth, camera, labels and output controls | Available | **Complete** | Native WinUI inspectors expose the Mac controls; source-pixel destination picking and undo were exercised interactively. Renderer, JSON and validation contracts have automated coverage. |
| Generated and editable tours | Available | **Complete** | A real solved image generated and applied an eight-stop, 51.7-second itinerary, with target markers and arrival-time selection. JSON portability, loops, spin and travel turns are also tested. |
| Manual layers and StarXTerminator | Available | **Partial** | Supplied full-size Iris starless/unscreened-stars TIFF layers imported and prepared interactively, with alignment confirmation and orientation checks. Local RC-Astro CLI selection is implemented; a licensed StarXTerminator run still requires user QA. Nothing is bundled or installed. |
| Scene preparation, immutable refit and bounded preview | Available | **Complete** | Actual C ABI integration checks random frame rendering, padded BGRA, scene reuse after input removal, concurrent handles, native fit warnings and cancellation/retry. The published renderer's 88 library tests pass. |
| Focused offline distances | Available | **Complete** | Native adapter selects the exact three datasets, validates header coverage and integrity, and tests narrow corrupt-cache repair entirely offline. Catalog changes invalidate prepared scenes. |
| Silent native H.264 MP4 export | Available | **Complete** | Windows-runtime tests encode and decode MP4, verifying exact sample count, dimensions, FPS, duration, color, top-down orientation, silence, bounded buffers and cancellation/failure preservation. Real Iris TIFF layers produced a 1280 × 720, 48-frame movie at 24 fps with all eight source-folder files hash-identical. |
| Automatic/custom depth planes and given object distances | Not in #56 | **Partial** | Uses published `seiza-cabi` 0.30.1. Requests carry `autoPlanes`, custom mask planes and `distanceOverrides`; arbitrary named overrides replace case-insensitive matches. Native tests verify actual masked-plane rendering and distance overrides, and actual Session checks cover invalidation and undo. Same-name plane cards refresh their metadata. The WinUI section still needs interactive QA on a field with planes. |
| Prepared-scene tours and explicit stop depths | Not in #56 | **Partial** | The released planner generates candidates at full output size on the retained scene; applying preserves the distance reference and target depths. Imported file itineraries preserve authored depths independently from catalogue-plan semantics; moving a stop focus clears its old override. Model/native and actual-session checks pass; new controls still need interactive QA. |
| Dust painting | Not in #56 | **Partial** | Native Windows paint/clear brushes, undo/redo/reset and Apply/Cancel use independent bounded drafts. Pure brush tests and actual-session checks verify private 16-bit map persistence, cancellation, pending camera edits and reprepare. Computer Use could not bind the isolated window, so interactive brush verification remains unconfirmed. |
| PNG sequences and optional MOV/MKV export | Not in #56 | **Partial** | Actual Windows tests verify lossless native-frame PNG parity and new-folder publication; isolated FFmpeg tests verify MOV/MKV H.264, HEVC MOV, timing/colour, cancellation and process cleanup. Export-dialog interaction remains unconfirmed. Windows' half-rate MKV metadata discrepancy is documented; container and decoded timing are correct. |
| Logo and title cards | Not in #56 | **Partial** | Requests send the watermark as `false` or the text until a logo, corner, size or opacity is set, then as the core's `{text, image, corner, size, opacity}` object; `introCard`, `outroCard`, `cardSeconds` and a stop's `card` go with the video settings, and saved tours keep each stop's card. Model tests cover the JSON and validation. The WinUI controls still need interactive QA with real artwork. |
| Native HEVC MP4 export | Available | **Partial** | Choice and native encoder integration are implemented. This machine lacks an HEVC encoder; its actionable error and preservation of previous output are tested. Successful HEVC encoding needs an encoder-equipped machine. |

See [the Windows workflow and safety guide](PARALLAX-VIDEO.md) for input
requirements, itinerary scope, limits and validation commands.

## Catalog settings and managed data

The macOS Settings flow is now part of first-release parity, not a future
enhancement. Previewing remains catalog-free; catalog I/O starts only for
status/setup or an explicitly requested solve.

| Capability | macOS current | Windows | Windows gap / acceptance criterion |
| --- | --- | --- | --- |
| Use Seiza's default catalog directory | Available | **Complete** | Resolved by shared Rust; runtime-tested against the default Windows catalog. |
| Choose and persist a custom catalog directory | Available | **Complete** | Full-trust WinUI folder picker persists the path in `%LOCALAPPDATA%\Seiza\settings.json`. |
| Per-component status | Available | **Complete** | Star catalog, blind index, objects, transients, and minor bodies are reported independently. |
| Separate solve-ready and overlay-ready status | Available | **Complete** | Native readiness cards distinguish the two capabilities. |
| Setup presets | Available | **Complete** | Gaia DR4 G≤13 is recommended. Both apps offer deeper DR4 and legacy DR3 presets. |
| Download and install | Available | **Complete** | Shared Rust owns manifest, cache, download, and atomic install behavior. |
| Verify or repair an existing install | Available | **Complete** | Retrying reuses files only after their size and digest are verified. |
| Structured setup progress | Available | **Complete** | Preparing, manifest, downloading, verifying, installing, and complete are surfaced. |
| File and byte progress | Available | **Complete** | File name/count, downloaded bytes, total bytes, written bytes, and percentage are supported. |
| Full SHA-256 verification feedback | Available | **Complete** | Settings explains full-file verification and the core reports verification progress. |
| Setup continues after Settings closes | Available | **Complete** | The app-scoped singleton controller owns the worker operation. |
| Solve error links to Catalog Settings | Available | **Complete** | A catalog-readiness failure opens the existing download/repair UI directly. |
| Catalog bundle update discovery and selective datasets | Planned | **Deferred** | Track after first-release catalog parity. |

The shared upstream C ABI provides `seiza_catalog_status_json`,
`seiza_catalog_setup`, and the progress callback for all native catalog presets.

## Image-quality analysis

Measured-star analysis is a separate workflow from plate solving. It requires
neither a catalog install nor a WCS solution: the user explicitly chooses
**Analyze stars** from the toolbar or inspector, and the native core measures
FITS/XISF source samples before display stretch. This is implemented against the
published, Cargo-locked Seiza 0.18.8 C ABI. Interactive analysis targets 200
measured stars: an under-filled strict pass can retry through the core-owned
relaxed-SNR and, only if still below target, native-resolution unblurred rungs,
returning one complete pass rather than mixing scales. A registry-backed
managed service test increased a real C925 FITS image from 71 strict-pass stars
to a 146-star adaptive pass with all nine cells reliable. A real XISF image
remained bit-for-bit identical at 468 stars because its first pass met the
target. Both returned ready triangles; the test verified exact native triangle
data and formulas and left both sources unchanged. An isolated
Release-built x64 app then completed viewport analysis and three
full-resolution composited-export checks on the 3,840 x 2,160 C925 source: a
32-bpp Bgra32 measured-stars/grid PNG, a 64-bpp Rgba64 parallelogram-only PNG,
and a 64-bpp Rgba64 triangle-only TIFF. WIC decoding and visual inspection
confirmed source dimensions and registration, the requested layers, complete
labels, smooth gradients, and no chrome, corruption, seams, or rescaling.

| Capability | macOS current | Windows | Windows gap / acceptance criterion |
| --- | --- | --- | --- |
| Explicit, solve-independent Analyze stars action | Available | **Complete** | Toolbar and inspector actions invoke the native FITS/XISF path decoder without catalog access, solving, a stretched-viewport round trip, or C# per-pixel work. The registry-built 0.18.8 runtime increased the real C925 result from 71 strict-pass stars to 146 adaptive stars and left a 468-star XISF result unchanged, without modifying either source. |
| Adaptive star-detection retry | Available | **Complete** | Interactive options request `targetStarCount=200`. The native detector keeps the strict binning-2/sensitivity-30 pass when it is sufficient; otherwise it retries with a relaxed SNR gate and, if still below target, native-resolution unblurred detection, returning the best whole pass rather than merging scales. Serialized options participate in the bounded cache key. |
| Schema-1 measurement model | Available | **Complete** | Source-generated models validate source dimensions, individual star HFR/FWHM and optional PSF fields, exactly nine row/column cells, aggregate tilt/curvature, and optional native triangle provenance before presentation. Both real-file responses passed the full validator with exact native triangle fields and formulas. |
| Measured-star overlay | Available | **Complete** | Yellow HFR circles are explicitly labeled **Measured stars**, distinct from the solver's **Plate-solve detections**. The renderer selects at most the 1,000 sharpest usable measurements and caps HFR labels at 100 when screen space permits so pan and zoom remain responsive. |
| 3x3 sensor-tilt overlay and inspector | Available | **Complete** | Cells show median HFR and star count, compare reliable cells with restrained good/warning/poor coloring, mark fewer than three measurements as a low sample, and suppress best/worst emphasis when the reliable spread is negligible. The guidance says to confirm tilt across multiple frames. |
| Parallelogram tilt diagram | Available | **Complete** | A separate, off-by-default overlay joins the four reliable corner-cell medians into a corner-scaled HFR perimeter with both diagonals; equal corner HFR forms a square. It is suppressed unless every corner has at least three measurements and shares viewport/export transforms. |
| Triangle tilt diagram | Available | **Complete** | Interactive analysis requests the published native three-sector response at image-up angle 0. Both registry-backed real-file tests returned ready triangles with validated radii, axes, readiness, best/worst sectors, and tilt formula. The off-by-default menu becomes available only for a ready result, and the renderer consumes its three sector medians without reusing the four-corner tilt percentage. |
| Major-axis direction safety | Available | **Complete** | Mean elongation is drawn only when a cell has at least three stars, the native response advertises normalized PSF major-axis angles, and coherence exceeds the threshold; missing capability safely disables direction lines. Validated against the published native runtime. |
| Freshness, cache, and bounded execution | Windows-specific | **Complete** | The bounded cache key combines normalized absolute source path, length, timestamp, Windows file identity when available, core version, and serialized options; identical requests share work and only one native detector job runs at a time. Source identity, source dimensions, path, and document generation prevent a result from attaching after navigation. |
| Viewport and composited export parity | Not yet exposed | **Complete** | Measured stars and tilt join solve layers in one image-space scene. Release-built viewport analysis and WIC-decoded 32-bpp PNG plus 64-bpp PNG/TIFF exports confirmed zoom-stable source registration, requested-layer parity, complete labels, and smooth full-resolution output. |

## Plate solving

| Capability | macOS current | Windows | Windows gap / acceptance criterion |
| --- | --- | --- | --- |
| Explicit local blind solve | Available | **Complete** | Runtime-tested through the upstream C ABI on a raw telescope FITS frame. |
| Background solve state | Available | **Complete** | Solving remains off the UI thread and leaves viewing/navigation responsive. |
| Default solve range and SIP order | Available | **Complete** | Matches macOS: 0.1-20 arcsec/pixel and SIP order 0. |
| Solution quality summary | Available | **Complete** | Center RA/Dec, scale, matched/detected stars, RMS, elapsed time, and overlay counts. |
| WCS/SIP result model | Available | **Complete** | Source-generated JSON models cover WCS, SIP, stars, objects, motion, contours, and availability. |
| Solve only on explicit request | Available | **Complete** | Catalog and solve work starts only from the Solve command. |
| Solve from the inspector | Available | **Complete** | Runtime-tested `Not solved` callout starts the same guarded solve flow and failures expose Try again plus catalog remediation when needed. |
| Export FITS WCS sidecar | Available | **Complete** | Runtime-tested header-only `.wcs` export uses 80-byte FITS cards, 2,880-byte blocks, 1-based exported CRPIX, TAN/TAN-SIP types, CD matrix, and complete SIP coefficients. |
| Stale-result protection during navigation | Available | **Complete** | Cancellation plus source path and load-generation checks prevent stale attachment. |
| Cooperative cancellation and in-process catalog/index cache | Planned | **Deferred** | Add after the first correct end-to-end solve. |
| Hinted solve before blind fallback | Planned | **Deferred** | Use trustworthy FITS header hints when available. |

## Solver overlays

The Windows renderer consumes the upstream solve response directly and shares
one Win2D drawing path between the live viewport and full-resolution export.

| Layer or behavior | macOS current | Windows | Windows gap / acceptance criterion |
| --- | --- | --- | --- |
| Overlay availability, unavailable reasons, and counts | Available | **Complete** | Counts and disabled states remain in the overlay menu; detailed core reasons are selectable in the inspector. |
| Named stars | Available | **Complete** | Catalog palette, markers, and labels share the macOS defaults. |
| Field stars with magnitude | Available | **Complete** | Magnitude-aware restrained markers, off by default. |
| Deep-sky objects | Available | **Complete** | Markers, catalog color, labels, and independent filters. |
| Individual DSO catalogs | Available | **Complete** | Messier, NGC, IC, Sharpless/vdB, LBN, Cederblad, dark nebulae, SNR, UGC, PGC, and Other. |
| Detailed OpenNGC contours | Available | **Complete** | Draws projected contours and falls back to rotated catalog ellipses. |
| Independent object labels and outlines | Available | **Partial** | Separate toggles are complete; add label-collision avoidance for dense fields. |
| Current and historical transients | Available | **Complete** | Independent visibility using acquisition-time classification. |
| Comets and asteroids | Available | **Complete** | Acquisition-time positions, distinct markers, motion direction, and arrows. |
| Plate-solve detected-star diagnostics | Available | **Complete** | The diagnostic split-cross layer is labeled **Plate-solve detections**, is off by default, and is distinct from the independently measured HFR/FWHM stars above. |
| RA/Dec coordinate grid and labels | Available | **Complete** | Derived from the solved 0-based WCS, including forward/inverse SIP distortion, and cached per solution. |
| Field-center marker | Available | **Complete** | Drawn in the common solved-image coordinate space. |
| Hide all overlays | Available | **Complete** | One accessible action without losing catalog filter preferences. |
| Overlay transforms during pan/zoom | Available | **Complete** | Centers and outlines track image pixels. Solve labels and unresolved symbols keep a readable screen size. Zooming in reveals more objects as space permits. |
| Catalog-aware palette and restrained styling | Available | **Complete** | Matches the semantic macOS palette with readable haloed labels. |
| Satellite overlays | Planned | **Deferred** | Requires time span, observer, element epoch, and explicit provenance. |

## Windows platform integration

| Capability | macOS analogue | Windows | Windows gap / acceptance criterion |
| --- | --- | --- | --- |
| Product app icon | macOS app icon | **Complete** | The same Seiza artwork is supplied at Windows executable, taskbar, title-bar, Start, Store, tile, lock-screen, splash, and About sizes. |
| Astronomy file registration and document icon | Finder association/icon available | **Complete** | All-users MSI registers `.fits`, `.fit`, `.fts`, and `.xisf` with Windows Default Apps and the Seiza executable icon. |
| Stretched system preview | Quick Look extension available | **Complete** | The all-users MSI registers a bounded, stream-based native Rust `IPreviewHandler` for FITS/XISF. Windows hosts it in low-integrity x64 `prevhost.exe`; it autostretches on `DoPreview` and releases the source stream and child HWND on `Unload`. |
| Content thumbnails on file icons | Finder content thumbnails | **Complete** | The all-users MSI registers a stream-based native Rust `IThumbnailProvider` for FITS and XISF. It runs in Windows' isolated shell host, autostretches mono/RGB/Bayer pixels, preserves aspect ratio without upscaling, and is runtime-tested on telescope files in Explorer. |
| Signed distributable | Signed/notarized universal DMG | **Complete** | The self-contained x64 MSI and bundled first-party binaries are Authenticode signed through Azure Artifact Signing, while the updater independently verifies its appcast and enclosure with Ed25519. ARM64 remains a separate platform roadmap item. |
| Release automation | macOS release workflows | **Complete** | Version tags build and smoke-test the MSI, sign the Sparkle appcast and enclosure in the protected `signing` environment, produce checksums, and publish the GitHub release. |
| Native accessibility | SwiftUI/AppKit accessibility | **Partial** | Core controls are named; add automated coverage for inspector, Settings, and overlay controls. |
| About and native-core provenance | About panel | **Complete** | Reports the Windows app version plus the exact Seiza crate version and 40-character source commit resolved by Cargo. |

## Shared future roadmap

These remain tracked beyond the current macOS parity surface:

- transfer-curve visualization and direct curve editing;
- pixel loupe and WCS-aware cursor sampling;
- compass, scale bar, and WCS cursor readout;
- optional source-FITS WCS injection with explicit provenance;
- sequence comparison, blink/difference views, and registration;
- multi-extension FITS image-HDU navigation;
- lazy FITS cube slices with neighboring-slice preloading;
- crash reporting and a repeatable performance corpus.

## Delivery order

1. **Complete: Catalog Settings vertical slice** — shared Rust ABI, native
   status/location UI, presets, download/repair, durable progress, and tests.
2. **Complete: Solve vertical slice** — safe C# solve bindings, solve state, stale-result
   protection, solution summary, and Settings remediation.
3. **Complete: Overlay/export vertical slice** — common coordinate transform,
   layer menu, grid/center, catalog layers, and clean/composited export.
4. **Complete: Current astronomy processing interaction set** — modeless ordered
   stages, live preview, selectable background correction models, light
   deconvolution, GHS image sampling, histograms, history, and full-resolution
   commit are implemented.
   The remaining stretch-method fixture matrix is tracked as visual QA.
5. **Complete: Windows integration** — app identity, astronomy-file registration,
   Explorer FITS/XISF thumbnails and Preview Pane rendering, multi-window
   activation, true 16-bit PNG/TIFF export, the all-users self-contained WiX
   MSI, Authenticode signing, and installer CI and tag-driven releases are
   complete.
6. **Complete: Image-quality analysis** —
   the explicit catalog-free action, schema-1 models, measured-star, nine-cell
   tilt-grid, and parallelogram overlay, inspector, bounded cache,
   stale-result protection, and shared viewport/export scene are present. The
   published Seiza 0.18.8 C ABI, adaptive detector, and native triangle sectors
   are Cargo-locked,
   and registry-backed managed analysis is complete on real C925 FITS and XISF
   sources: 71 strict stars increased to 146 adaptive stars on the C925 image,
   the 468-star XISF result was unchanged, and both had ready triangles, exact
   native data/formulas, and immutable inputs. Release-built viewport analysis
   and full-resolution 8- and 16-bit
   composited-export checks are complete on the real C925 FITS source.
