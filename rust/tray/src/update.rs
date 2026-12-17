//! Looks for a newer version once a day (Updater.Update's check) while only the tray runs. It only tells the user: a
//! click on the notification opens the window, whose updater asks, downloads, verifies and replaces the app and the tray.

use crate::{auto, text::Texts, wide};
use ramsweep_engine::settings::Settings;
use std::{env, fs, ptr, thread, time::Duration};
use windows_sys::Win32::{
    Storage::FileSystem::{
        GetFileVersionInfoSizeW, GetFileVersionInfoW, VS_FIXEDFILEINFO, VerQueryValueW,
    },
    System::Com::Urlmon::URLDownloadToFileW,
};

/// Constants.App.Repository.AssemblyInfoUri: the version of the code on main.
const ASSEMBLY_INFO_URL: &str =
    "https://raw.githubusercontent.com/AdolfotULS/ram-sweep/main/src/Properties/AssemblyInfo.cs";
/// Constants.App.AutoUpdateInterval.
const INTERVAL: Duration = Duration::from_secs(24 * 60 * 60);
/// The first check waits for the sign-in to settle.
const FIRST_DELAY: Duration = Duration::from_secs(2 * 60);

type Version = (u16, u16, u16, u16);

/// Starts the daily check on its own thread.
pub fn start(app: Vec<u16>) {
    let _ = thread::Builder::new().name("Update".into()).spawn(move || {
        thread::sleep(FIRST_DELAY);
        let mut offered = None;
        loop {
            let settings = Settings::load();
            if settings.auto_update
                && let (Some(current), Some(newest)) = (file_version(&app), newest_version())
                && newest > current
                && offered != Some(newest)
            {
                // Once per version, as the app asked once per check
                offered = Some(newest);
                let texts = Texts::load(&settings.language);
                let version = format!("{}.{}.{}", newest.0, newest.1, newest.2);
                auto::notify(
                    "RamSweep".into(),
                    texts.get("UpdateAvailable").replace("{0}", &version),
                );
            }
            thread::sleep(INTERVAL);
        }
    });
}

/// The version on main (the AssemblyVersion attribute), downloaded to a temporary file.
fn newest_version() -> Option<Version> {
    let path = env::temp_dir().join(format!("RamSweep.AssemblyInfo.{}.cs", std::process::id()));
    let (url, file) = (wide(ASSEMBLY_INFO_URL), wide(&path.to_string_lossy()));
    // SAFETY: both strings outlive the call; no callback.
    let downloaded = unsafe {
        URLDownloadToFileW(
            ptr::null_mut(),
            url.as_ptr(),
            file.as_ptr(),
            0,
            ptr::null_mut(),
        )
    } == 0;
    let text = downloaded.then(|| fs::read_to_string(&path).ok()).flatten();
    let _ = fs::remove_file(&path);
    parse_assembly_version(&text?)
}

/// `[assembly: AssemblyVersion("3.0.43.0")]` → (3, 0, 43, 0).
fn parse_assembly_version(text: &str) -> Option<Version> {
    let start = text.find("AssemblyVersion(\"")? + "AssemblyVersion(\"".len();
    let end = start + text[start..].find('"')?;
    let mut parts = text[start..end]
        .split('.')
        .map(|part| part.trim().parse::<u16>());
    let mut next = || parts.next().unwrap_or(Ok(0)).ok();
    Some((next()?, next()?, next()?, next()?))
}

/// The file version of the app (its AssemblyVersion: the build sets no other file version).
fn file_version(app: &[u16]) -> Option<Version> {
    // SAFETY: the buffer has the size the first call asked for; VerQueryValueW points into it while it lives.
    unsafe {
        let size = GetFileVersionInfoSizeW(app.as_ptr(), ptr::null_mut());
        if size == 0 {
            return None;
        }
        let mut buffer = vec![0u8; size as usize];
        if GetFileVersionInfoW(app.as_ptr(), 0, size, buffer.as_mut_ptr().cast()) == 0 {
            return None;
        }
        let mut info: *mut VS_FIXEDFILEINFO = ptr::null_mut();
        let mut length = 0;
        if VerQueryValueW(
            buffer.as_ptr().cast(),
            wide("\\").as_ptr(),
            (&raw mut info).cast(),
            &mut length,
        ) == 0
            || info.is_null()
        {
            return None;
        }
        let info = &*info;
        Some((
            (info.dwFileVersionMS >> 16) as u16,
            info.dwFileVersionMS as u16,
            (info.dwFileVersionLS >> 16) as u16,
            info.dwFileVersionLS as u16,
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_the_assembly_version() {
        let text = "using System;\n[assembly: AssemblyVersion(\"3.0.43.0\")]\n";
        assert_eq!(parse_assembly_version(text), Some((3, 0, 43, 0)));
        assert_eq!(
            parse_assembly_version("[assembly: AssemblyVersion(\"3.1\")]"),
            Some((3, 1, 0, 0))
        );
        assert_eq!(
            parse_assembly_version("[assembly: AssemblyVersion(\"x.1\")]"),
            None
        );
        assert_eq!(parse_assembly_version("nothing"), None);
        // Newer by build number, as Version compares
        assert!((3, 0, 44, 0) > (3, 0, 43, 9));
    }

    #[test]
    fn a_missing_file_has_no_version() {
        assert_eq!(file_version(&wide(r"C:\no\such\file.exe")), None);
    }
}
