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
            canvas: color(0xF7F9F8, 0x121714),
            surface: color(0xFFFFFF, 0x1B241E),
            field: color(0xE9F2EC, 0x25362C),
            text: color(0x37352F, 0xF3F7F4),
            muted: color(0x506359, 0xB7C7BC),
            border: color(0x83958E, 0x4B6153),
            accent: rgb(0x00824C),
            danger: color(0xA52B2B, 0xFFB1AE),
            warning: color(0x775011, 0xF4CC73),
            selection: color(0xCEE9D9, 0x245B40),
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

pub unsafe fn rounded(dc: HDC, area: RECT, fill: u32, border: u32, diameter: i32) {
    let brush = CreateSolidBrush(fill);
    let pen = CreatePen(PS_SOLID, 1, border);
    let old_brush = SelectObject(dc, brush);
    let old_pen = SelectObject(dc, pen);
    RoundRect(dc, area.left, area.top, area.right, area.bottom, diameter, diameter);
    SelectObject(dc, old_pen);
    SelectObject(dc, old_brush);
    DeleteObject(pen);
    DeleteObject(brush);
}

pub unsafe fn button(item: &DRAWITEMSTRUCT, theme: &Theme, scale: Scale, primary: bool, choice: Option<bool>, font: HFONT) {
    let disabled = item.itemState & 4 != 0;
    let pressed = item.itemState & 1 != 0;
    let focused = item.itemState & 16 != 0;
    let checked = choice == Some(true);
    let (background, text, border) = if disabled {
        (theme.disabled, theme.disabled_text, theme.border)
    } else if primary {
        (if pressed { rgb(0x006B3F) } else { theme.accent }, rgb(0xFFFFFF), theme.accent)
    } else if checked || pressed {
        (theme.selection, theme.selection_text, theme.accent)
    } else {
        (theme.surface, theme.text, theme.border)
    };
    let mut rect = item.rcItem;
    fill(item.hDC, &rect, theme.canvas);
    rounded(item.hDC, rect, background, if focused && !primary { theme.accent } else { border }, scale.px(14));
    let mut flags = DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX;
    if choice.is_some() {
        let diameter = scale.px(15);
        let top = rect.top + (rect.bottom - rect.top - diameter) / 2;
        let left = rect.left + scale.px(12);
        rounded(item.hDC, RECT { left, top, right: left + diameter, bottom: top + diameter },
            if checked { theme.accent } else { background }, if checked { theme.accent } else { theme.border }, diameter);
        if checked {
            let delta = scale.px(5);
            rounded(item.hDC, RECT { left: left + delta, top: top + delta,
                right: left + diameter - delta, bottom: top + diameter - delta },
                rgb(0xFFFFFF), rgb(0xFFFFFF), diameter);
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
    let old_font = SelectObject(item.hDC, font);
    SetBkMode(item.hDC, TRANSPARENT as i32);
    SetTextColor(item.hDC, text);
    DrawTextW(item.hDC, label.as_ptr(), -1, &mut rect, flags);
    SelectObject(item.hDC, old_font);
    if focused && primary {
        let mut focus = item.rcItem;
        InflateRect(&mut focus, -scale.px(4), -scale.px(4));
        DrawFocusRect(item.hDC, &focus);
    }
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
