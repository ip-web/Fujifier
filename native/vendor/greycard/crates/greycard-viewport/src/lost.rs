//! The window's device lost, as the viewport's waits see it: the flag
//! for the run, and the wait that reads it. What the window does about
//! a loss, the quit and the start again, is the window's.

use std::sync::atomic::{AtomicBool, Ordering};

use greycard_gpu::{panic_message, wgpu};

/// Whether the window's device has been lost this run: set by the
/// window's device-lost callback, and by a wait that panicked on it.
pub static LOST: AtomicBool = AtomicBool::new(false);

/// Whether the window's device has been lost this run.
pub fn lost() -> bool {
    LOST.load(Ordering::SeqCst)
}

/// Wait on the window's device as `poll_type` says, for the
/// viewport's read backs and its scopes: an error rather than wgpu's
/// panic once the device is lost.
pub fn poll(device: &wgpu::Device, poll_type: wgpu::PollType) -> Result<(), String> {
    if lost() {
        return Err("the GPU device was lost".into());
    }
    match std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| device.poll(poll_type))) {
        Ok(Ok(_)) => Ok(()),
        Ok(Err(e)) => Err(e.to_string()),
        Err(payload) => {
            LOST.store(true, Ordering::SeqCst);
            Err(format!(
                "the GPU device was lost: {}",
                panic_message(payload.as_ref())
            ))
        }
    }
}

/// Why a frame's wait ended without the work done.
#[derive(Debug, Clone)]
pub enum WaitError {
    /// The frame's work did not finish within the deadline.
    Timeout,
    /// The device was lost while waiting.
    Lost(String),
    /// Another wait or read-back failure.
    Other(String),
}

impl std::fmt::Display for WaitError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            WaitError::Timeout => f.write_str("the viewport frame deadline was reached"),
            WaitError::Lost(why) => write!(f, "{why}"),
            WaitError::Other(why) => f.write_str(why),
        }
    }
}

impl std::error::Error for WaitError {}

/// [`poll`] with a deadline: the frame's own wait, so a stalled GPU
/// command stream is a timeout rather than a wait that never returns.
pub fn wait(device: &wgpu::Device, deadline: std::time::Duration) -> Result<(), WaitError> {
    if lost() {
        return Err(WaitError::Lost("the GPU device was lost".into()));
    }
    let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        device.poll(wgpu::PollType::Wait {
            submission_index: None,
            timeout: Some(deadline),
        })
    }));
    match result {
        Ok(Ok(_)) => Ok(()),
        Ok(Err(wgpu::PollError::Timeout)) => Err(WaitError::Timeout),
        Ok(Err(e)) => Err(WaitError::Other(e.to_string())),
        Err(payload) => {
            LOST.store(true, Ordering::SeqCst);
            Err(WaitError::Lost(format!(
                "the GPU device was lost: {}",
                panic_message(payload.as_ref())
            )))
        }
    }
}
