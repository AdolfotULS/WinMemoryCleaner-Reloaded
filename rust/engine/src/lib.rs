//! RamSweep's memory engine, ported from the C# app (src/Core, src/Service): what the tray process runs in the
//! background and what the app window asks it to do. Windows 10 and 11 only.

pub mod settings;
pub mod types;

pub mod activity;
pub mod apps;
pub mod away;
pub mod efficiency;
pub mod engine;
pub mod memory;
pub mod optimizer;
pub mod pause;
pub mod policy;
pub mod pressure;
pub mod protection;
pub mod quiet;
pub mod snapshot;
pub mod start_monitor;
pub mod status;
pub mod trim;

/// A zero-terminated UTF-16 copy of the text, for Windows calls.
pub fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(Some(0)).collect()
}
