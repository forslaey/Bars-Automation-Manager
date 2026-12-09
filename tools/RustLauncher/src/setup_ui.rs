use crate::wide;
use std::mem::zeroed;
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::LibraryLoader::{GetProcAddress, LoadLibraryW},
    UI::{Controls::DRAWITEMSTRUCT, WindowsAndMessaging::*},
};

const fn rgb(value: u32) -> u32 {
    ((value & 0xff) << 16) | (value & 0xff00) | ((value >> 16) & 0xff)
}

pub struct Theme {
    pub dark: bool,
    pub canvas: u32,
    pub surface: u32,
    pub field: u32,
    pub text: u32,
    pub muted: u32,
    pub border: u32,
    pub accent: u32,
    pub emphasis: u32,
    pub danger: u32,
    pub warning: u32,
    pub selection: u32,
    pub selection_text: u32,
    disabled: u32,
    disabled_text: u32,
}

impl Theme {
    pub fn new(dark: bool) -> Self {
        let color = |light, night| rgb(if dark { night } else { light });
        Self {
            dark,
            canvas: color(0xF6FAF9, 0x111918),
            surface: color(0xFFFFFF, 0x182321),
            field: color(0xE7F5F1, 0x1C312D),
            text: color(0x37352F, 0xF3F7F4),
            muted: color(0x506359, 0xB7C7BC),
            border: color(0x91ADA4, 0x45675F),
            accent: rgb(0x00766B),
            emphasis: color(0x08776D, 0x57D8C0),
            danger: color(0xA52B2B, 0xFFB1AE),
            warning: color(0x775011, 0xF4CC73),
            selection: color(0xD5F0E9, 0x22423C),
            selection_text: color(0x243B2D, 0xF5FFF4),
            disabled: color(0xE4EBE1, 0x243029),
            disabled_text: color(0x556451, 0x9CAFA2),
        }
    }
}

#[derive(Clone, Copy)]
pub struct Scale(pub i32);

impl Scale {
    pub fn px(self, logical: i32) -> i32 {
        (logical * self.0 + 48) / 96
    }

    pub fn rect(self, x: i32, y: i32, width: i32, height: i32) -> RECT {
        RECT { left: self.px(x), top: self.px(y), right: self.px(x + width), bottom: self.px(y + height) }
    }
}

pub struct Placement {
    pub scale: Scale,
    pub bounds: RECT,
}

fn fit_scale(native_dpi: i32, width: i32, height: i32, work_width: i32, work_height: i32) -> Scale {
    Scale(native_dpi.min(work_width * 96 / width).min(work_height * 96 / height).max(1))
}

pub unsafe fn place(owner: HWND, width: i32, height: i32, style: u32) -> Placement {
    let mut cursor = POINT { x: 0, y: 0 };
    GetCursorPos(&mut cursor);
    let monitor = if owner.is_null() {
        MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST)
    } else {
        MonitorFromWindow(owner, MONITOR_DEFAULTTONEAREST)
    };
    let mut monitor_info: MONITORINFO = zeroed();
    monitor_info.cbSize = std::mem::size_of::<MONITORINFO>() as u32;
    let area = if GetMonitorInfoW(monitor, &mut monitor_info) != 0 { monitor_info.rcWork } else {
        RECT { left: 0, top: 0, right: GetSystemMetrics(SM_CXSCREEN), bottom: GetSystemMetrics(SM_CYSCREEN) }
    };
    let dc = GetDC(owner);
    let dpi = if dc.is_null() { 96 } else {
        let dpi = GetDeviceCaps(dc, LOGPIXELSX as i32).max(96);
        ReleaseDC(owner, dc);
        dpi
    };
    let mut frame: RECT = zeroed();
    AdjustWindowRectEx(&mut frame, style, 0, 0);
    let (frame_width, frame_height) = (frame.right - frame.left, frame.bottom - frame.top);
    let scale = fit_scale(dpi, width, height,
        area.right - area.left - frame_width - 16, area.bottom - area.top - frame_height - 16);
    let (width, height) = (scale.px(width) + frame_width, scale.px(height) + frame_height);
    let mut anchor = area;
    if !owner.is_null() { GetWindowRect(owner, &mut anchor); }
    let x = (anchor.left + (anchor.right - anchor.left - width) / 2)
        .clamp(area.left, (area.right - width).max(area.left));
    let y = (anchor.top + (anchor.bottom - anchor.top - height) / 2)
        .clamp(area.top, (area.bottom - height).max(area.top));
    Placement { scale, bounds: RECT { left: x, top: y, right: x + width, bottom: y + height } }
}

pub unsafe fn font(scale: Scale, size: i32, weight: i32) -> HFONT {
    CreateFontW(-scale.px(size).max(1), 0, 0, 0, weight, 0, 0, 0, 1, 0, 0, 5, 0,
        wide("Segoe UI").as_ptr())
}

pub unsafe fn fill(dc: HDC, area: &RECT, color: u32) {
    let brush = CreateSolidBrush(color);
    FillRect(dc, area, brush);
    DeleteObject(brush);
}

pub unsafe fn rounded(dc: HDC, area: RECT, face: u32, border: u32, background: u32, diameter: i32) {
    rounded_gradient(dc, area, face, face, border, background, diameter);
}

fn row_color(top: u32, bottom: u32, y: i32, height: i32) -> u32 {
    let span = (height - 1).max(1) as u32;
    let offset = y.clamp(0, span as i32) as u32;
    [0, 8, 16].into_iter().fold(0, |pixel, shift| {
        let start = (top >> shift) & 0xff;
        let end = (bottom >> shift) & 0xff;
        pixel | (((start * (span - offset) + end * offset + span / 2) / span) << shift)
    })
}

unsafe fn rounded_gradient(dc: HDC, area: RECT, face: u32, end: u32, border: u32, background: u32, diameter: i32) {
    let width = area.right - area.left;
    let height = area.bottom - area.top;
    if width <= 0 || height <= 0 { return; }
    let radius = diameter.min(width).min(height).max(0) / 2;
    if radius == 0 {
        fill(dc, &area, border);
        fill(dc, &RECT { left: area.left + 1, top: area.top + 1, right: area.right - 1, bottom: area.bottom - 1 }, face);
        return;
    }

    let vertical = RECT { left: area.left + radius, right: area.right - radius, ..area };
    let horizontal = RECT { top: area.top + radius, bottom: area.bottom - radius, ..area };
    fill(dc, &vertical, border);
    fill(dc, &horizontal, border);
    if face == end {
        fill(dc, &RECT { top: area.top + 1, bottom: area.bottom - 1, ..vertical }, face);
        fill(dc, &RECT { left: area.left + 1, right: area.right - 1, ..horizontal }, face);
    } else {
        for y in 1..height-1 {
            let inset = if y >= radius && y < height-radius { 1 } else { radius };
            let row = RECT { left: area.left+inset, top: area.top+y, right: area.right-inset, bottom: area.top+y+1 };
            fill(dc, &row, row_color(face, end, y, height));
        }
    }

    for y in 0..radius {
        for x in 0..radius {
            let (outside, edge, inside) = corner_coverage(x, y, radius);
            if outside == 16 { continue; }

            for (px, py) in [
                (area.left + x, area.top + y), (area.right - 1 - x, area.top + y),
                (area.left + x, area.bottom - 1 - y), (area.right - 1 - x, area.bottom - 1 - y),
            ] {
                let row = row_color(face, end, py - area.top, height);
                SetPixelV(dc, px, py, mix_samples([(background, outside), (border, edge), (row, inside)]));
            }
        }
    }
}

fn corner_coverage(x: i32, y: i32, radius: i32) -> (u32, u32, u32) {
    // Use a 4×4 sample grid at the corners; the uninterrupted straight edges are GDI fills.
    let outer = (8 * radius).pow(2);
    let inner = (8 * (radius - 1)).pow(2);
    let mut outside = 0;
    let mut inside = 0;
    for dy in [1, 3, 5, 7] {
        for dx in [1, 3, 5, 7] {
            let distance = (8 * (radius - x) - dx).pow(2) + (8 * (radius - y) - dy).pow(2);
            if distance > outer { outside += 1; }
            else if distance <= inner { inside += 1; }
        }
    }
    (outside, 16 - outside - inside, inside)
}

fn mix_samples(colors: [(u32, u32); 3]) -> u32 {
    [0, 8, 16].into_iter().fold(0, |pixel, shift| {
        let sum: u32 = colors.iter().map(|(color, count)| ((color >> shift) & 0xff) * count).sum();
        pixel | (((sum + 8) / 16) << shift)
    })
}

pub unsafe fn button(item: &DRAWITEMSTRUCT, theme: &Theme, scale: Scale, choice: Option<bool>, exit_action: bool, font: HFONT) {
    let area = item.rcItem;
    let width = area.right - area.left;
    let height = area.bottom - area.top;
    let buffer = CreateCompatibleDC(item.hDC);
    if buffer.is_null() {
        paint_button(item.hDC, item, theme, scale, choice, exit_action, font);
        return;
    }
    let bitmap = CreateCompatibleBitmap(item.hDC, width, height);
    if bitmap.is_null() {
        DeleteDC(buffer);
        paint_button(item.hDC, item, theme, scale, choice, exit_action, font);
        return;
    }
    let saved = SelectObject(buffer, bitmap);
    SetViewportOrgEx(buffer, -area.left, -area.top, std::ptr::null_mut());
    paint_button(buffer, item, theme, scale, choice, exit_action, font);
    SetViewportOrgEx(buffer, 0, 0, std::ptr::null_mut());
    BitBlt(item.hDC, area.left, area.top, width, height, buffer, 0, 0, SRCCOPY);
    SelectObject(buffer, saved);
    DeleteObject(bitmap);
    DeleteDC(buffer);
}

unsafe fn paint_button(dc: HDC, item: &DRAWITEMSTRUCT, theme: &Theme, scale: Scale, choice: Option<bool>, exit_action: bool, font: HFONT) {
    let disabled = item.itemState & 4 != 0;
    let pressed = item.itemState & 1 != 0;
    let focused = item.itemState & 16 != 0;
    let checked = choice == Some(true);
    let (background, end, text, border) = if choice.is_some() {
        let (face, text, edge) = if disabled {
            (theme.disabled, theme.disabled_text, theme.border)
        } else if checked || pressed {
            (theme.selection, theme.selection_text, theme.emphasis)
        } else { (theme.surface, theme.text, theme.border) };
        (face, face, text, edge)
    } else if disabled {
        (rgb(0x324A42), rgb(0x202F2C), rgb(0xC4B39B), rgb(0x465D53))
    } else if exit_action {
        (rgb(0xD34516), rgb(0xB82200), rgb(0xFFFFFF), rgb(0xCA552E))
    } else {
        (rgb(0x155C55), rgb(0x082E30), rgb(0xFFC386), rgb(0x358C81))
    };
    let (background, end) = if pressed && !disabled && choice.is_none() {
        (row_color(background, 0, 1, 6), row_color(end, 0, 1, 6))
    } else { (background, end) };
    let mut rect = item.rcItem;
    fill(dc, &rect, theme.canvas);
    let focus_edge = if choice.is_some() { theme.accent } else { rgb(0x50DBC5) };
    rounded_gradient(dc, rect, background, end, if focused && !disabled { focus_edge } else { border }, theme.canvas, scale.px(14));
    let mut flags = DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX;
    if choice.is_some() {
        let diameter = scale.px(16).max(4);
        let top = rect.top + (rect.bottom - rect.top - diameter) / 2;
        let left = rect.left + scale.px(12);
        let face = if checked { theme.accent } else { background };
        let outline = if checked { theme.accent } else { theme.border };
        let center = if checked { rgb(0xFFFFFF) } else { face };
        for y in 0..diameter {
            for x in 0..diameter {
                let pixel = radio_pixel(x, y, diameter, [background, outline, face, center]);
                SetPixelV(dc, left + x, top + y, pixel);
            }
        }
        rect.left += scale.px(34);
        rect.right -= scale.px(8);
        flags &= !DT_CENTER;
    } else {
        rect.left += scale.px(6);
        rect.right -= scale.px(6);
    }
    let mut label = [0u16; 128];
    GetWindowTextW(item.hwndItem, label.as_mut_ptr(), label.len() as i32);
    let old_font = SelectObject(dc, font);
    SetBkMode(dc, TRANSPARENT as i32);
    SetTextColor(dc, text);
    DrawTextW(dc, label.as_ptr(), -1, &mut rect, flags);
    SelectObject(dc, old_font);
}

fn radio_pixel(x: i32, y: i32, diameter: i32, colors: [u32; 4]) -> u32 {
    // Sample the circles at four positions per axis and composite onto the button.
    let radius = diameter as f32 * 0.5;
    let outline = radius * 0.86;
    let dot = radius * 0.34;
    let mut channels = [0; 3];
    for dy in [0.125, 0.375, 0.625, 0.875] {
        for dx in [0.125, 0.375, 0.625, 0.875] {
            let horizontal = x as f32 + dx - radius;
            let vertical = y as f32 + dy - radius;
            let distance = horizontal * horizontal + vertical * vertical;
            let color = if distance > radius * radius { colors[0] }
                else if distance > outline * outline { colors[1] }
                else if distance > dot * dot { colors[2] }
                else { colors[3] };
            for (shift, channel) in channels.iter_mut().enumerate() {
                *channel += (color >> (shift * 8)) & 0xff;
            }
        }
    }
    channels.into_iter().enumerate().fold(0, |pixel, (shift, channel)|
        pixel | (((channel + 8) / 16) << (shift * 8)))
}

pub unsafe fn frame(window: HWND, theme: &Theme, scale: Scale) {
    let module = LoadLibraryW(wide("dwmapi.dll").as_ptr());
    let mut rounded_by_windows = false;
    if !module.is_null() {
        if let Some(raw) = GetProcAddress(module, b"DwmSetWindowAttribute\0".as_ptr()) {
            let apply: unsafe extern "system" fn(HWND, u32, *const u32, u32) -> i32 = std::mem::transmute(raw);
            let mode = theme.dark as u32;
            if apply(window, 20, &mode, 4) < 0 { apply(window, 19, &mode, 4); }
            apply(window, 34, &theme.border, 4);
            apply(window, 35, &theme.surface, 4);
            apply(window, 36, &theme.text, 4);
            rounded_by_windows = apply(window, 33, &2, 4) >= 0;
        }
        FreeLibrary(module);
    }
    if !rounded_by_windows {
        let mut bounds: RECT = zeroed();
        if GetWindowRect(window, &mut bounds) != 0 {
            let region = CreateRoundRectRgn(0, 0, bounds.right - bounds.left + 1,
                bounds.bottom - bounds.top + 1, scale.px(16), scale.px(16));
            if !region.is_null() && SetWindowRgn(window, region, 1) == 0 {
                DeleteObject(region);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rounded_corner_blends_canvas_border_and_surface_across_dpi() {
        for dpi in [96, 120, 144, 192] {
            let radius = Scale(dpi).px(14) / 2;
            assert_eq!(corner_coverage(0, 0, radius), (16, 0, 0));
            assert_eq!(corner_coverage(radius - 1, radius - 1, radius), (0, 0, 16));
            let mut transitions = 0;
            for x in 0..radius {
                for y in 0..radius {
                    let (outside, edge, inside) = corner_coverage(x, y, radius);
                    assert_eq!((outside, edge, inside), corner_coverage(y, x, radius));
                    assert_eq!(outside + edge + inside, 16);
                    if outside > 0 && outside < 16 { transitions += 1; }
                }
            }
            assert!(transitions >= radius / 2);
            for dark in [false, true] {
                let theme = Theme::new(dark);
                let mixed = mix_samples([(theme.canvas, 8), (theme.border, 8), (theme.surface, 0)]);
                assert_ne!(mixed, theme.canvas);
                assert_ne!(mixed, theme.border);
            }
        }
    }

    #[test]
    fn radio_is_antialiased_and_symmetric_in_both_themes() {
        for dark in [false, true] {
            let theme = Theme::new(dark);
            let white = rgb(0xFFFFFF);
            let colors = [theme.selection, theme.accent, theme.accent, white];
            for dpi in [96, 120, 144, 192] {
                let size = Scale(dpi).px(16);
                assert_eq!(radio_pixel(0, 0, size, colors), colors[0]);
                assert_eq!(radio_pixel(size / 2, size / 2, size, colors), white);
                let mut blends_edge = false;
                for x in 0..size {
                    for y in 0..size {
                        let pixel = radio_pixel(x, y, size, colors);
                        assert_eq!(pixel, radio_pixel(size - 1 - x, y, size, colors));
                        assert_eq!(pixel, radio_pixel(y, x, size, colors));
                        if x < size / 4 && !colors.contains(&pixel) { blends_edge = true; }
                    }
                }
                assert!(blends_edge);
            }
        }
    }

    #[test]
    fn branded_dialogs_fit_compact_and_portrait_work_areas() {
        for (screen_width, screen_height) in [(1920, 1040), (1366, 728), (1024, 560), (600, 880), (768, 984)] {
            for dpi in [96, 120, 144, 192] {
                for (width, height) in [(648, 354), (648, 196), (636, 442)] {
                    let available_width = screen_width - 32;
                    let available_height = screen_height - 58;
                    let scale = fit_scale(dpi, width, height, available_width, available_height);
                    assert!(scale.px(width) <= available_width);
                    assert!(scale.px(height) <= available_height);
                    assert!(scale.0 <= dpi);
                }
            }
        }
    }
}
