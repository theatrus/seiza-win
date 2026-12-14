//! Windows progress/cancellation binding; scientific calculations live in seiza-analysis.
use serde::{Deserialize, Serialize};
use serde_json::json;
use std::collections::HashMap;
use std::ffi::{CStr, CString, c_char, c_void};
use std::path::PathBuf;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    inputs: Vec<PathBuf>,
}

type ProgressCallback = unsafe extern "C" fn(*const c_char, *mut c_void) -> i32;

fn notify(
    callback: Option<ProgressCallback>,
    context: *mut c_void,
    event: &impl Serialize,
) -> Result<bool, serde_json::Error> {
    let Some(callback) = callback else {
        return Ok(true);
    };
    let json = CString::new(serde_json::to_vec(event)?).expect("JSON escapes NULs");
    Ok(unsafe { callback(json.as_ptr(), context) != 0 })
}

/// Callback returns zero to cancel. Its JSON is borrowed only during the call.
/// Result/error strings must be freed with seiza_win_string_free.
/// # Safety
/// request is NUL-terminated UTF-8; callback/context live until return;
/// error_out is null or writable. Callback must not unwind across the ABI.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn seiza_win_analyze_project_json(
    request: *const c_char,
    callback: Option<ProgressCallback>,
    context: *mut c_void,
    error_out: *mut *mut c_char,
) -> *mut c_char {
    super::boundary(error_out, || {
        if request.is_null() {
            return Err("Missing analysis request".into());
        }
        let request: Request =
            serde_json::from_slice(unsafe { CStr::from_ptr(request) }.to_bytes())
                .map_err(|e| e.to_string())?;
        let mut progress_error = None;
        let report = seiza_analysis::analyze_with_progress(
            &request.inputs,
            &Default::default(),
            &mut |event| match notify(callback, context, &event) {
                Ok(keep_going) => keep_going,
                Err(error) => {
                    progress_error = Some(error);
                    false
                }
            },
        );
        if let Some(error) = progress_error {
            return Err(error.to_string());
        }
        let report = report.map_err(|e| e.to_string())?;
        let writing = json!({
            "phase": "report", "completed": 0, "total": 0,
            "detail": "Creating HTML report", "path": null
        });
        if !notify(callback, context, &writing).map_err(|e| e.to_string())? {
            return Err(seiza_analysis::Error::Cancelled.to_string());
        }
        let html = seiza_analysis::render_html(&report).map_err(|e| e.to_string())?;
        // CFA and RGB have multiple rows per file. Count a file once, and
        // count it as measured if any component yielded measurements.
        let mut files = HashMap::new();
        for frame in &report.frames {
            *files.entry(&frame.path).or_insert(false) |= frame.measurement_status == "measured";
        }
        let result = json!({
            "html": html, "measured": files.values().filter(|&&measured| measured).count(),
            "total": files.len()
        });
        Ok(CString::new(result.to_string())
            .expect("JSON escapes NULs")
            .into_raw())
    })
    .unwrap_or(std::ptr::null_mut())
}
