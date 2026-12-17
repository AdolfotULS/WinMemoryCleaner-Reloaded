//! The tray icon with the memory usage drawn on it, with GDI+ and the same shapes, font and colors as the app
//! (NotificationService.GetMemoryUsageIcon, GetBackgroundBrush, GetTextBrush).

use crate::wide;
use ramsweep_engine::settings::Settings;
use std::ptr;
use windows_sys::Win32::{
    Graphics::GdiPlus::*,
    UI::WindowsAndMessaging::{GetSystemMetrics, HICON, SM_CXSMICON, SM_CYSMICON},
};

const DARK_TASKBAR: u32 = 0xFF1C_1C1C;
const LIGHT_TASKBAR: u32 = 0xFFEE_EEEE;
/// PixelFormat32bppARGB (gdipluspixelformats.h), the format of `new Bitmap(width, height)`; windows-sys does not define it.
const PIXEL_FORMAT_32BPP_ARGB: i32 = 0x0026_200A;

/// Starts GDI+ for the life of the process.
pub fn start() {
    let input = GdiplusStartupInput {
        GdiplusVersion: 1,
        ..Default::default()
    };
    let mut token = 0usize;
    // SAFETY: the input struct is valid for the call; GDI+ stays loaded until the process ends.
    unsafe { GdiplusStartup(&mut token, &input, ptr::null_mut()) };
}

/// The background (none when transparent) and text colors for the memory usage.
pub fn colors(
    settings: &Settings,
    percentage: u32,
    optimizing: bool,
    light_taskbar: bool,
) -> (Option<u32>, u32) {
    let state = |normal: u32| {
        if optimizing {
            settings.optimizing_color
        } else if percentage >= settings.danger_level {
            settings.danger_color
        } else if percentage >= settings.warning_level {
            settings.warning_color
        } else {
            normal
        }
    };
    if !settings.transparent_background {
        return (Some(state(settings.background_color)), settings.text_color);
    }
    // Transparent: the text is drawn on the taskbar, which has its own light or dark theme
    (
        None,
        readable(
            state(settings.text_color),
            if light_taskbar {
                LIGHT_TASKBAR
            } else {
                DARK_TASKBAR
            },
        ),
    )
}

/// The memory usage icon: two digits (99 at most) on a rounded square, sized to the system small icon.
/// Returns null when GDI+ fails, so the caller shows the app icon instead.
pub fn memory_icon(percentage: u32, background: Option<u32>, text: u32) -> HICON {
    // SAFETY: system metrics have no preconditions.
    let (width, height) = unsafe { (GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON)) };
    let (width, height) = if width < 16 || height < 16 {
        (16, 16)
    } else {
        (width, height)
    };
    // Every coordinate below was designed for a 16x16 icon
    let scale = height as f32 / 16.0;
    let digits: Vec<u16> = format!("{:02}", percentage.min(99))
        .encode_utf16()
        .collect();
    let mut icon: HICON = ptr::null_mut();

    // SAFETY: every GDI+ object is created here, checked through the null pointers GDI+ leaves on failure, and deleted before returning.
    unsafe {
        let mut bitmap = ptr::null_mut();
        GdipCreateBitmapFromScan0(
            width,
            height,
            0,
            PIXEL_FORMAT_32BPP_ARGB,
            ptr::null(),
            &mut bitmap,
        );
        if bitmap.is_null() {
            return icon;
        }
        let mut graphics = ptr::null_mut();
        GdipGetImageGraphicsContext(bitmap.cast(), &mut graphics);
        GdipSetInterpolationMode(graphics, InterpolationModeHighQualityBicubic);
        GdipSetPixelOffsetMode(graphics, PixelOffsetModeHighQuality);
        GdipSetSmoothingMode(graphics, SmoothingModeAntiAlias);
        GdipSetTextRenderingHint(
            graphics,
            if scale > 1.0 {
                TextRenderingHintAntiAliasGridFit
            } else {
                TextRenderingHintSingleBitPerPixelGridFit
            },
        );

        if let Some(color) = background {
            let (diameter, offset) = (10.0 * scale, 5.0 * scale);
            let mut path = ptr::null_mut();
            GdipCreatePath(FillModeAlternate, &mut path);
            GdipAddPathArc(path, 0.0, 0.0, diameter, diameter, 180.0, 90.0);
            GdipAddPathArc(path, offset, 0.0, diameter, diameter, 270.0, 90.0);
            GdipAddPathArc(path, offset, offset, diameter, diameter, 0.0, 90.0);
            GdipAddPathArc(path, 0.0, offset, diameter, diameter, 90.0, 90.0);
            GdipClosePathFigure(path);
            let mut brush = ptr::null_mut();
            GdipCreateSolidFill(color, &mut brush);
            GdipFillPath(graphics, brush.cast(), path);
            GdipDeleteBrush(brush.cast());
            GdipDeletePath(path);
        }

        // Consolas, as the app; GDI+ falls back to the generic sans serif when it is missing, as .NET does
        let mut family = ptr::null_mut();
        GdipCreateFontFamilyFromName(wide("Consolas").as_ptr(), ptr::null_mut(), &mut family);
        if family.is_null() {
            GdipGetGenericFontFamilySansSerif(&mut family);
        }
        let mut font = ptr::null_mut();
        GdipCreateFont(family, 14.0 * scale, FontStyleRegular, UnitPixel, &mut font);
        let mut format = ptr::null_mut();
        GdipCreateStringFormat(0, 0, &mut format);
        GdipSetStringFormatAlign(format, StringAlignmentCenter);
        GdipSetStringFormatLineAlign(format, StringAlignmentCenter);
        let mut brush = ptr::null_mut();
        GdipCreateSolidFill(text, &mut brush);

        // Centered on (8, 9) of the 16x16 design
        let layout = RectF {
            X: 8.0 * scale,
            Y: 9.0 * scale,
            Width: 0.0,
            Height: 0.0,
        };
        GdipDrawString(
            graphics,
            digits.as_ptr(),
            digits.len() as i32,
            font,
            &layout,
            format,
            brush.cast(),
        );
        GdipCreateHICONFromBitmap(bitmap, &mut icon);

        GdipDeleteBrush(brush.cast());
        GdipDeleteStringFormat(format);
        GdipDeleteFont(font);
        GdipDeleteFontFamily(family);
        GdipDeleteGraphics(graphics);
        GdipDisposeImage(bitmap.cast());
    }
    icon
}

/// The color, darkened or lightened just enough (keeping its hue) to reach a 4.5:1 contrast with the background.
fn readable(color: u32, background: u32) -> u32 {
    let target = if luminance(background) > 0.5 {
        0xFF00_0000
    } else {
        0xFFFF_FFFF
    };
    for step in 0..=20 {
        let amount = f64::from(step) / 20.0;
        let mix = |shift: u32| {
            let (from, to) = (
                f64::from((color >> shift) & 0xFF),
                f64::from((target >> shift) & 0xFF),
            );
            // Math.Round in .NET rounds halves to even
            ((from + (to - from) * amount).round_ties_even() as u32) << shift
        };
        let mixed = (color & 0xFF00_0000) | mix(16) | mix(8) | mix(0);
        if contrast(mixed, background) >= 4.5 {
            return mixed;
        }
    }
    target
}

fn contrast(first: u32, second: u32) -> f64 {
    let (first, second) = (luminance(first), luminance(second));
    (first.max(second) + 0.05) / (first.min(second) + 0.05)
}

/// WCAG relative luminance.
fn luminance(color: u32) -> f64 {
    let linear = |shift: u32| {
        let value = f64::from((color >> shift) & 0xFF) / 255.0;
        if value <= 0.04045 {
            value / 12.92
        } else {
            ((value + 0.055) / 1.055).powf(2.4)
        }
    };
    0.2126 * linear(16) + 0.7152 * linear(8) + 0.0722 * linear(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn readable_colors_reach_the_contrast() {
        // White text on a dark taskbar is already readable
        assert_eq!(readable(0xFFFF_FFFF, DARK_TASKBAR), 0xFFFF_FFFF);
        let on_light = readable(0xFFFF_FFFF, LIGHT_TASKBAR);
        assert!(contrast(on_light, LIGHT_TASKBAR) >= 4.5);
        // Darkened only as much as needed, keeping the alpha
        assert_ne!(on_light, 0xFF00_0000);
        assert_eq!(on_light >> 24, 0xFF);
    }

    #[test]
    fn colors_follow_the_levels() {
        let mut settings = Settings::load();
        settings.transparent_background = false;
        settings.warning_level = 80;
        settings.danger_level = 90;
        assert_eq!(
            colors(&settings, 50, false, false).0,
            Some(settings.background_color)
        );
        assert_eq!(
            colors(&settings, 85, false, false).0,
            Some(settings.warning_color)
        );
        assert_eq!(
            colors(&settings, 95, false, false).0,
            Some(settings.danger_color)
        );
        assert_eq!(
            colors(&settings, 95, true, false).0,
            Some(settings.optimizing_color)
        );
        settings.transparent_background = true;
        assert_eq!(colors(&settings, 50, false, false).0, None);
    }

    #[test]
    fn draws_an_icon() {
        start();
        assert!(!memory_icon(100, Some(0xFF00_6400), 0xFFFF_FFFF).is_null());
        assert!(!memory_icon(7, None, 0xFFFF_FFFF).is_null());
    }
}
