# Local analysis observer patch

This source comes from [seiza-analysis 0.27.0 on crates.io](https://crates.io/crates/seiza-analysis/0.27.0),
published from [the Seiza 0.72.0 release commit](https://github.com/theatrus/seiza/tree/cc057e08434f27a3335203cdf9c6dc3125c206f7/seiza-analysis).
The Apache 2.0 license is included.

The local changes to `src/lib.rs` add `analyze_with_progress`, progress counters
and cooperative cancellation checkpoints around the original calculation.
`analyze` calls the same routine with a no-op observer. The manifest uses the
Windows workspace's published dependencies, and the tests include the published
project analysis suite.

Checkpoints cover discovery, reading, detector measurement, registration and
sampling, and depth replay. A decoder, detector, or registrar finishes its
current operation before stopping. Rust drops temporary samples on return.

The Windows adapter provides the host callback ABI in
`rust/seiza-platform/src/analysis.rs`. Remove this local override when upstream
offers an equivalent progress and cancellation API. The portable ZIP includes
this notice and records the patch in `seiza-build-info.json`.
