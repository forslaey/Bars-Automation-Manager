use crate::{
    framework_cloud, framework_ready, install, local_package, open, setup_ui as ui, wide, MICROSOFT_PAGE,
};
use std::{
    cell::{Cell, RefCell},
    io, mem::zeroed,
    path::{Path, PathBuf},
    ptr::null_mut,
    sync::{Arc, mpsc::{self, Receiver, TryRecvError}},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::LibraryLoader::GetModuleHandleW,
    UI::{Controls::{DRAWITEMSTRUCT, MEASUREITEMSTRUCT}, Input::KeyboardAndMouse::*, Shell::*, WindowsAndMessaging::*},
};

const INSTALL: usize = 101;
const PICK: usize = 102;
const DOWNLOAD: usize = 103;
const CLOSE: usize = 104;
const YANDEX: usize = 105;
const GOOGLE: usize = 106;
const MICROSOFT: usize = 107;
const UP: usize = 201;
const ENTER_PATH: usize = 202;
const CANCEL_PICK: usize = 203;
const CHOOSE: usize = 204;
const PATH_LIST: usize = 205;
const PATH_EDIT: usize = 206;

const ACTION_STYLE: u32 = WS_TABSTOP | BS_OWNERDRAW as u32;
const WINDOW_STYLE: u32 = WS_CAPTION | WS_SYSMENU | WS_POPUP;
const SS_NOPREFIX: u32 = 0x0080;
const SS_PATHELLIPSIS: isize = 0x8000;
const SS_ELLIPSISMASK: isize = 0xc000;

struct Visuals {
    theme: ui::Theme,
    scale: ui::Scale,
    canvas: HBRUSH,
    surface: HBRUSH,
    field: HBRUSH,
    font: HFONT,
    button_font: HFONT,
    title_font: HFONT,
}

impl Visuals {
    unsafe fn new(dark: bool, scale: ui::Scale) -> Self {
        let theme = ui::Theme::new(dark);
        Self {
            canvas: CreateSolidBrush(theme.canvas),
            surface: CreateSolidBrush(theme.surface),
            field: CreateSolidBrush(theme.field),
            font: ui::font(scale, 16, 400),
            button_font: ui::font(scale, 16, 600),
            title_font: ui::font(scale, 23, 600),
            theme,
            scale,
        }
    }
}

impl Drop for Visuals {
    fn drop(&mut self) {
        unsafe {
            for handle in [self.canvas, self.surface, self.field, self.font, self.button_font, self.title_font] {
                if !handle.is_null() { DeleteObject(handle); }
            }
        }
    }
}

unsafe fn control(window: HWND, kind: &str, label: &str, style: u32, id: usize, rect: RECT, font: HFONT) -> HWND {
    let child = CreateWindowExW(0, wide(kind).as_ptr(), wide(label).as_ptr(), WS_CHILD | WS_VISIBLE | style,
        rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top, window, id as HMENU,
        GetModuleHandleW(null_mut()), null_mut());
    SendMessageW(child, WM_SETFONT, font as usize, 1);
    child
}

unsafe fn dialog_loop(window: HWND, nested: bool) {
    let mut message: MSG = zeroed();
    while IsWindow(window) != 0 {
        let result = GetMessageW(&mut message, null_mut(), 0, 0);
        if result <= 0 {
            if result == 0 && nested { PostQuitMessage(message.wParam as i32); }
            break;
        }
        if message.message == WM_KEYDOWN {
            let focused = GetDlgCtrlID(message.hwnd) as usize;
            let key = message.wParam as u16;
            if key == VK_ESCAPE {
                SendMessageW(window, WM_CLOSE, 0, 0);
                continue;
            }
            if nested && key == VK_RETURN && matches!(focused, PATH_EDIT | PATH_LIST) {
                SendMessageW(window, WM_COMMAND, ENTER_PATH, 0);
                continue;
            }
            if !nested && (YANDEX..=MICROSOFT).contains(&focused) && matches!(key, VK_LEFT | VK_RIGHT | VK_UP | VK_DOWN) {
                let direction = if matches!(key, VK_LEFT | VK_UP) { 2 } else { 1 };
                let next = YANDEX + (focused - YANDEX + direction) % 3;
                SetFocus(GetDlgItem(window, next as i32));
                SendMessageW(window, WM_COMMAND, next, 0);
                continue;
            }
        }
        if IsDialogMessageW(window, &message) == 0 {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }
    if IsWindow(window) != 0 { DestroyWindow(window); }
}

struct RegisteredWindow {
    instance: HINSTANCE,
    name: Vec<u16>,
}

impl RegisteredWindow {
    unsafe fn new(name: &str, procedure: WNDPROC, background: HBRUSH, icon: HICON) -> Option<Self> {
        let instance = GetModuleHandleW(null_mut());
        let name = wide(name);
        let mut class: WNDCLASSW = zeroed();
        class.lpfnWndProc = procedure;
        class.hInstance = instance;
        class.hIcon = icon;
        class.hCursor = LoadCursorW(null_mut(), IDC_ARROW);
        class.hbrBackground = background;
        class.lpszClassName = name.as_ptr();
        (RegisterClassW(&class) != 0).then_some(Self { instance, name })
    }

    unsafe fn create(&self, owner: HWND, title: &str, bounds: RECT, style: u32, state: *mut core::ffi::c_void) -> HWND {
        CreateWindowExW(0, self.name.as_ptr(), wide(title).as_ptr(), style,
            bounds.left, bounds.top, bounds.right - bounds.left, bounds.bottom - bounds.top,
            owner, null_mut(), self.instance, state)
    }
}

impl Drop for RegisteredWindow {
    fn drop(&mut self) {
        unsafe { UnregisterClassW(self.name.as_ptr(), self.instance); }
    }
}

#[derive(Clone, Copy)]
enum Tone { Text, Warning, Error }

#[derive(PartialEq, Debug)]
enum InstallOutcome { Launch, Restart, Missing, Failed(u32) }

fn install_outcome(code: u32, ready: impl FnOnce() -> bool) -> InstallOutcome {
    match code {
        0 if ready() => InstallOutcome::Launch,
        0 => InstallOutcome::Missing,
        1641 | 3010 => InstallOutcome::Restart,
        code => InstallOutcome::Failed(code),
    }
}

struct State {
    visual: Visuals,
    icon: HICON,
    can_install: bool,
    launch: Cell<bool>,
    selected: RefCell<Option<PathBuf>>,
    source: Cell<usize>,
    status: Cell<HWND>,
    tone: Cell<Tone>,
    install: Cell<HWND>,
    download_button: Cell<HWND>,
    download: RefCell<Option<Receiver<io::Result<PathBuf>>>>,
    download_control: RefCell<Option<Arc<framework_cloud::DownloadControl>>>,
    temporary: RefCell<Option<PathBuf>>,
    installing: RefCell<Option<Receiver<io::Result<u32>>>>,
}

impl State {
    unsafe fn status(&self, text: &str, tone: Tone) {
        self.status_text(text, tone, false);
    }

    unsafe fn status_path(&self, path: &Path) {
        self.status_text(&path.to_string_lossy(), Tone::Text, true);
    }

    unsafe fn status_text(&self, text: &str, tone: Tone, is_path: bool) {
        self.tone.set(tone);
        let window = self.status.get();
        let old_style = GetWindowLongPtrW(window, GWL_STYLE);
        let style = (old_style & !SS_ELLIPSISMASK) | if is_path { SS_PATHELLIPSIS } else { 0 };
        if style != old_style { SetWindowLongPtrW(window, GWL_STYLE, style); }
        SetWindowTextW(window, wide(text).as_ptr());
        InvalidateRect(window, null_mut(), 1);
    }

    unsafe fn status_color(&self) -> u32 {
        match self.tone.get() {
            Tone::Text => self.visual.theme.text,
            Tone::Warning => self.visual.theme.warning,
            Tone::Error => self.visual.theme.danger,
        }
    }

    fn busy(&self) -> bool { self.download.borrow().is_some() || self.installing.borrow().is_some() }

    unsafe fn update_actions(&self, window: HWND) {
        let idle = !self.busy();
        EnableWindow(self.install.get(), (idle && self.selected.borrow().is_some()) as i32);
        let control = self.download_control.borrow();
        let label = match control.as_ref() {
            Some(control) if control.paused() => "Продолжить",
            Some(_) => "Пауза",
            None => "Скачать…",
        };
        SetWindowTextW(self.download_button.get(), wide(label).as_ptr());
        EnableWindow(self.download_button.get(), self.installing.borrow().is_none() as i32);
        EnableWindow(GetDlgItem(window, CLOSE as i32), self.installing.borrow().is_none() as i32);
        for id in [PICK, YANDEX, GOOGLE, MICROSOFT] {
            EnableWindow(GetDlgItem(window, id as i32), idle as i32);
        }
    }

    fn clear_download(&self) {
        if let Some(path) = self.temporary.borrow_mut().take() { framework_cloud::remove(&path); }
    }
}

struct FolderPicker {
    visual: Visuals,
    path: RefCell<PathBuf>,
    children: RefCell<Vec<PathBuf>>,
    selected: RefCell<Option<PathBuf>>,
    edit: Cell<HWND>,
    list: Cell<HWND>,
    hint: Cell<HWND>,
}

impl FolderPicker {
    unsafe fn show_paths(&self, path: Option<PathBuf>) {
        let mut children: Vec<PathBuf> = match &path {
            Some(folder) => match std::fs::read_dir(folder) {
                Ok(entries) => entries.filter_map(Result::ok).map(|entry| entry.path()).filter(|p| p.is_dir()).collect(),
                Err(_) => {
                    self.notice("Не удалось открыть папку.");
                    return;
                }
            },
            None => ('A'..='Z').map(|letter| PathBuf::from(format!("{letter}:\\"))).filter(|p| p.is_dir()).collect(),
        };
        children.sort_by_key(|p| p.to_string_lossy().to_lowercase());
        let path = path.unwrap_or_default();
        self.path.replace(path.clone());
        SetWindowTextW(self.edit.get(), wide(path).as_ptr());
        SendMessageW(self.list.get(), WM_SETREDRAW, 0, 0);
        SendMessageW(self.list.get(), LB_RESETCONTENT, 0, 0);
        for item in &children {
            let label = item.file_name().map(|name| name.to_string_lossy()).unwrap_or_else(|| item.to_string_lossy());
            SendMessageW(self.list.get(), LB_ADDSTRING, 0, wide(label.as_ref()).as_ptr() as isize);
        }
        let empty = children.is_empty();
        self.children.replace(children);
        SendMessageW(self.list.get(), WM_SETREDRAW, 1, 0);
        InvalidateRect(self.list.get(), null_mut(), 1);
        self.notice(if empty { "В этой папке нет вложенных папок." } else { "" });
    }

    unsafe fn notice(&self, text: &str) {
        SetWindowTextW(self.hint.get(), wide(text).as_ptr());
    }

    unsafe fn typed_path(&self) -> PathBuf {
        use std::os::windows::ffi::OsStringExt;
        let edit = self.edit.get();
        let mut text = vec![0u16; GetWindowTextLengthW(edit).max(0) as usize + 1];
        let count = GetWindowTextW(edit, text.as_mut_ptr(), text.len() as i32).max(0) as usize;
        PathBuf::from(std::ffi::OsString::from_wide(&text[..count]))
    }

    unsafe fn highlighted(&self) -> Option<PathBuf> {
        let index = SendMessageW(self.list.get(), LB_GETCURSEL, 0, 0);
        self.children.borrow().get(index as usize).cloned()
    }

    unsafe fn candidate(&self) -> PathBuf {
        let typed = self.typed_path();
        if *self.path.borrow() == typed { self.highlighted().unwrap_or(typed) } else { typed }
    }
}

unsafe fn draw_folder_row(state: &FolderPicker, item: &DRAWITEMSTRUCT) {
    let visual = &state.visual;
    let theme = &visual.theme;
    let scale = visual.scale;
    let selected = item.itemState & 1 != 0;
    let area = item.rcItem;
    ui::fill(item.hDC, &area, theme.surface);
    if item.itemID == u32::MAX { return; }
    let mut highlight = area;
    InflateRect(&mut highlight, -scale.px(2), -scale.px(1));
    if selected { ui::rounded(item.hDC, highlight, theme.selection, theme.selection, scale.px(8)); }
    let len = SendMessageW(state.list.get(), LB_GETTEXTLEN, item.itemID as usize, 0);
    if len < 0 { return; }
    let mut text = vec![0u16; len as usize + 1];
    SendMessageW(state.list.get(), LB_GETTEXT, item.itemID as usize, text.as_mut_ptr() as isize);
    SetBkMode(item.hDC, TRANSPARENT as i32);
    SetTextColor(item.hDC, if selected { theme.selection_text } else { theme.text });
    let old_font = SelectObject(item.hDC, visual.font);
    let mut rect = area;
    rect.left += scale.px(11);
    rect.right -= scale.px(8);
    DrawTextW(item.hDC, text.as_ptr(), -1, &mut rect, DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
    SelectObject(item.hDC, old_font);
}

unsafe extern "system" fn folder_proc(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if message == WM_NCCREATE {
        SetWindowLongPtrW(window, GWLP_USERDATA, (*(l as *const CREATESTRUCTW)).lpCreateParams as isize);
    }
    let Some(state) = (GetWindowLongPtrW(window, GWLP_USERDATA) as *const FolderPicker).as_ref() else {
        return DefWindowProcW(window, message, w, l);
    };
    let visual = &state.visual;
    let (theme, scale) = (&visual.theme, visual.scale);
    match message {
        WM_PAINT => {
            let mut paint: PAINTSTRUCT = zeroed();
            let dc = BeginPaint(window, &mut paint);
            let border = if !state.edit.get().is_null() && GetFocus() == state.edit.get() { theme.accent } else { theme.border };
            ui::rounded(dc, scale.rect(24, 56, 365, 42), theme.field, border, scale.px(12));
            ui::rounded(dc, scale.rect(24, 112, 588, 252), theme.surface, theme.border, scale.px(14));
            EndPaint(window, &paint);
            return 0;
        }
        WM_CTLCOLOREDIT => {
            SetTextColor(w as HDC, theme.text);
            SetBkColor(w as HDC, theme.field);
            return visual.field as isize;
        }
        WM_CTLCOLORLISTBOX => {
            SetTextColor(w as HDC, theme.text);
            SetBkColor(w as HDC, theme.surface);
            return visual.surface as isize;
        }
        WM_CTLCOLORSTATIC => {
            let label = l as HWND;
            let section = label == GetDlgItem(window, 208);
            SetTextColor(w as HDC, if label == state.hint.get() || section { theme.muted } else { theme.text });
            SetBkMode(w as HDC, TRANSPARENT as i32);
            return if section { visual.surface } else { visual.canvas } as isize;
        }
        WM_MEASUREITEM => {
            let item = &mut *(l as *mut MEASUREITEMSTRUCT);
            if item.CtlID == PATH_LIST as u32 {
                item.itemHeight = scale.px(30) as u32;
                return 1;
            }
        }
        WM_DRAWITEM => {
            let item = &*(l as *const DRAWITEMSTRUCT);
            if item.CtlID == PATH_LIST as u32 { draw_folder_row(state, item); }
            else { ui::button(item, theme, scale, item.CtlID == CHOOSE as u32, None, visual.button_font); }
            return 1;
        }
        WM_COMMAND => {
            match (w & 0xffff, (w >> 16) & 0xffff) {
                (UP, _) => {
                    let parent = state.path.borrow().parent().map(Path::to_path_buf);
                    state.show_paths(parent);
                }
                (ENTER_PATH, _) => {
                    let path = state.candidate();
                    if path.is_absolute() { state.show_paths(Some(path)); }
                    else { state.notice("Укажи полный путь к папке."); }
                }
                (CANCEL_PICK, _) => { DestroyWindow(window); }
                (CHOOSE, _) => {
                    let path = state.candidate();
                    if path.is_absolute() && path.is_dir() {
                        state.selected.replace(Some(path));
                        DestroyWindow(window);
                    } else { state.notice("Выбери существующую папку."); }
                }
                (PATH_LIST, 2) => { if let Some(path) = state.highlighted() { state.show_paths(Some(path)); } }
                (PATH_EDIT, 0x0100 | 0x0200) => {
                    InvalidateRect(window, &scale.rect(24, 56, 365, 42), 1);
                }
                _ => {}
            }
            return 0;
        }
        WM_CLOSE => { DestroyWindow(window); return 0; }
        _ => {}
    }
    DefWindowProcW(window, message, w, l)
}

unsafe fn choose_folder(owner: HWND, dark: bool, icon: HICON, initial: Option<PathBuf>) -> Option<PathBuf> {
    let placement = ui::place(owner, 636, 442, WINDOW_STYLE);
    let mut state = Box::new(FolderPicker {
        visual: Visuals::new(dark, placement.scale),
        path: RefCell::new(PathBuf::new()), children: RefCell::new(Vec::new()), selected: RefCell::new(None),
        edit: Cell::new(null_mut()), list: Cell::new(null_mut()), hint: Cell::new(null_mut()),
    });
    let class = RegisteredWindow::new("BARS.Rust.FolderPicker", Some(folder_proc), state.visual.canvas, icon)?;
    let window = class.create(owner, "Выбор папки с установщиком", placement.bounds, WINDOW_STYLE,
        (&mut *state as *mut FolderPicker).cast());
    if window.is_null() { return None; }
    let visual = &state.visual;
    let scale = visual.scale;
    let child = |kind, text, style, id, x, y, width, height, font| {
        control(window, kind, text, style, id, scale.rect(x, y, width, height), font)
    };
    ui::frame(window, &visual.theme, scale);
    child("STATIC", "Папка с установщиком", SS_NOPREFIX, 207, 24, 20, 588, 30, visual.title_font);
    state.edit.set(child("EDIT", "", WS_TABSTOP | ES_AUTOHSCROLL as u32, PATH_EDIT, 34, 67, 344, 24, visual.font));
    child("BUTTON", "Выше", ACTION_STYLE, UP, 401, 56, 92, 42, visual.button_font);
    child("BUTTON", "Перейти", ACTION_STYLE, ENTER_PATH, 505, 56, 107, 42, visual.button_font);
    child("STATIC", "Имя", SS_NOPREFIX, 208, 40, 123, 550, 22, visual.button_font);
    let list = child("LISTBOX", "", WS_TABSTOP | WS_VSCROLL | (LBS_NOTIFY | LBS_OWNERDRAWFIXED | LBS_HASSTRINGS | LBS_NOINTEGRALHEIGHT) as u32,
        PATH_LIST, 32, 149, 572, 208, visual.font);
    state.list.set(list);
    state.hint.set(child("STATIC", "", SS_NOPREFIX, 209, 24, 376, 290, 42, visual.font));
    child("BUTTON", "Отмена", ACTION_STYLE, CANCEL_PICK, 326, 376, 132, 44, visual.button_font);
    child("BUTTON", "Выбрать папку", ACTION_STYLE, CHOOSE, 470, 376, 142, 44, visual.button_font);
    let default = PathBuf::from(r"C:\Менеджер автоматизации Барс");
    state.show_paths(initial.filter(|path| path.is_dir()).or_else(|| default.is_dir().then_some(default)));
    EnableWindow(owner, 0);
    ShowWindow(window, SW_SHOWNORMAL);
    SetFocus(state.edit.get());
    dialog_loop(window, true);
    EnableWindow(owner, 1);
    SetForegroundWindow(owner);
    let selected = state.selected.borrow_mut().take();
    selected
}

unsafe extern "system" fn procedure(window: HWND, message: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    if message == WM_NCCREATE {
        SetWindowLongPtrW(window, GWLP_USERDATA, (*(l as *const CREATESTRUCTW)).lpCreateParams as isize);
    }
    let Some(state) = (GetWindowLongPtrW(window, GWLP_USERDATA) as *const State).as_ref() else {
        return DefWindowProcW(window, message, w, l);
    };
    let visual = &state.visual;
    let (theme, scale) = (&visual.theme, visual.scale);
    match message {
        WM_PAINT => {
            let mut paint: PAINTSTRUCT = zeroed();
            let dc = BeginPaint(window, &mut paint);
            if !state.icon.is_null() {
                DrawIconEx(dc, scale.px(24), scale.px(24), state.icon, scale.px(36), scale.px(36), 0, null_mut(), DI_NORMAL);
            }
            if state.can_install {
                ui::rounded(dc, scale.rect(24, 112, 600, 78), theme.surface, theme.border, scale.px(14));
            }
            EndPaint(window, &paint);
            return 0;
        }
        WM_CTLCOLORSTATIC => {
            let label = l as HWND;
            SetTextColor(w as HDC, if label == state.status.get() { state.status_color() }
                else if label == GetDlgItem(window, 109) { theme.muted } else { theme.text });
            SetBkMode(w as HDC, TRANSPARENT as i32);
            return if label == state.status.get() { visual.surface } else { visual.canvas } as isize;
        }
        WM_DRAWITEM => {
            let item = &*(l as *const DRAWITEMSTRUCT);
            let id = item.CtlID as usize;
            let choice = (YANDEX..=MICROSOFT).contains(&id).then_some(id == state.source.get());
            ui::button(item, theme, scale, id == INSTALL || (!state.can_install && id == CLOSE), choice, visual.button_font);
            return 1;
        }
        WM_COMMAND => {
            let id = w & 0xffff;
            match id {
                INSTALL if !state.busy() => {
                    if let Some(path) = state.selected.borrow().clone() {
                        if SetTimer(window, 2, 150, None) == 0 {
                            state.status("Не удалось подготовить установку.", Tone::Error);
                            return 0;
                        }
                        let (tx, rx) = mpsc::channel();
                        state.installing.replace(Some(rx));
                        state.update_actions(window);
                        state.status("Устанавливаем .NET Framework 4.8…", Tone::Text);
                        std::thread::spawn(move || { let _ = tx.send(install(&path)); });
                    }
                }
                PICK if !state.busy() => {
                    let initial = state.selected.borrow().as_ref().and_then(|path| path.parent().map(Path::to_path_buf));
                    if let Some(folder) = choose_folder(window, theme.dark, state.icon, initial) {
                        state.clear_download();
                        let path = local_package(&folder);
                        state.selected.replace(path.clone());
                        if let Some(path) = path { state.status_path(&path); }
                        else { state.status("В выбранной папке установщик не найден.", Tone::Warning); }
                        state.update_actions(window);
                    }
                }
                YANDEX..=MICROSOFT if !state.busy() => {
                    let previous = state.source.replace(id);
                    if previous != id {
                        for choice in [previous, id] { InvalidateRect(GetDlgItem(window, choice as i32), null_mut(), 1); }
                    }
                }
                DOWNLOAD if state.download.borrow().is_some() => {
                    if let Some(control) = state.download_control.borrow().as_ref() { control.toggle(); }
                    state.update_actions(window);
                }
                DOWNLOAD if !state.busy() => {
                    if state.source.get() == MICROSOFT {
                        if !open(window, "open", MICROSOFT_PAGE) {
                            state.status("Не удалось открыть страницу Microsoft.", Tone::Error);
                        }
                    } else {
                        if SetTimer(window, 1, 150, None) == 0 {
                            state.status("Не удалось запустить загрузку.", Tone::Error);
                            return 0;
                        }
                        let yandex = state.source.get() == YANDEX;
                        let (tx, rx) = mpsc::channel();
                        let control = Arc::new(framework_cloud::DownloadControl::new());
                        state.download_control.replace(Some(control.clone()));
                        state.download.replace(Some(rx));
                        state.update_actions(window);
                        state.status("Скачиваем и проверяем установщик .NET Framework 4.8…", Tone::Text);
                        std::thread::spawn(move || { let _ = tx.send(framework_cloud::download_with_control(yandex, &control)); });
                    }
                }
                CLOSE => { SendMessageW(window, WM_CLOSE, 0, 0); }
                _ => {}
            }
            return 0;
        }
        WM_TIMER if w == 1 => {
            let result = match state.download.borrow().as_ref().map(|receiver| receiver.try_recv()) {
                Some(Ok(result)) => result,
                Some(Err(TryRecvError::Disconnected)) => Err(io::Error::other("Загрузка прервалась.")),
                _ => {
                    if let Some(control) = state.download_control.borrow().as_ref() {
                        let status = if control.paused() { "Пауза" } else { "Скачиваем .NET Framework 4.8" };
                        state.status(&format!("{status} · {}%", control.percent()), Tone::Text);
                    }
                    return 0;
                }
            };
            KillTimer(window, 1);
            state.download.borrow_mut().take();
            state.download_control.borrow_mut().take();
            match result {
                Ok(path) => {
                    state.clear_download();
                    state.temporary.replace(Some(path.clone()));
                    state.selected.replace(Some(path));
                    state.status("Установщик скачан и проверен. Нажми «Установить».", Tone::Text);
                }
                Err(error) => state.status(&format!("Не удалось скачать установщик. {error}"), Tone::Error),
            }
            state.update_actions(window);
            return 0;
        }
        WM_TIMER if w == 2 => {
            let result = match state.installing.borrow().as_ref().map(|receiver| receiver.try_recv()) {
                Some(Ok(result)) => result,
                Some(Err(TryRecvError::Disconnected)) => Err(io::Error::other("Ожидание установки прервано.")),
                _ => return 0,
            };
            KillTimer(window, 2);
            state.installing.borrow_mut().take();
            match result {
                Ok(code) => match install_outcome(code, framework_ready) {
                    InstallOutcome::Launch => {
                        state.launch.set(true);
                        DestroyWindow(window);
                        return 0;
                    }
                    InstallOutcome::Restart => state.status("Установка завершена. Перезагрузи Windows и запусти менеджер.", Tone::Warning),
                    InstallOutcome::Missing => state.status("Windows пока не подтверждает наличие .NET Framework 4.8. Проверь результат установки.", Tone::Warning),
                    InstallOutcome::Failed(code) => state.status(&format!("Установщик завершился с кодом {code}."), Tone::Error),
                },
                Err(error) => state.status(&format!("Не удалось выполнить установку. {error}"), Tone::Error),
            }
            state.update_actions(window);
            return 0;
        }
        WM_CLOSE if state.installing.borrow().is_some() => return 0,
        WM_CLOSE => {
            if let Some(control) = state.download_control.borrow().as_ref() { control.cancel(); }
        }
        WM_DESTROY => {
            state.clear_download();
            return 0;
        }
        _ => {}
    }
    DefWindowProcW(window, message, w, l)
}

fn dark_theme() -> bool {
    let root = std::env::var_os("LOCALAPPDATA").map(PathBuf::from).unwrap_or_default().join("BARS");
    ["Менеджер автоматизации Барс", "ServiceManager3000"].into_iter()
        .find_map(|name| std::fs::read_to_string(root.join(name).join("theme.txt")).ok())
        .is_some_and(|text| text.trim() == "dark")
}

pub fn show(selected: Option<PathBuf>, text: &str, can_install: bool) -> bool {
    unsafe {
        SetProcessDPIAware();
        let window_style = WINDOW_STYLE | WS_MINIMIZEBOX;
        let placement = ui::place(null_mut(), 648, if can_install { 354 } else { 196 }, window_style);
        let mut icon = null_mut();
        if let Ok(exe) = std::env::current_exe() { ExtractIconExW(wide(exe).as_ptr(), 0, &mut icon, null_mut(), 1); }
        let result = show_window(selected, text, can_install, placement, window_style, icon);
        if !icon.is_null() { DestroyIcon(icon); }
        result
    }
}

unsafe fn show_window(
    selected: Option<PathBuf>, text: &str, can_install: bool, placement: ui::Placement, window_style: u32, icon: HICON,
) -> bool {
    let mut state = Box::new(State {
        visual: Visuals::new(dark_theme(), placement.scale), icon, can_install, launch: Cell::new(false),
        selected: RefCell::new(selected), source: Cell::new(YANDEX), status: Cell::new(null_mut()),
        tone: Cell::new(Tone::Text), install: Cell::new(null_mut()), download_button: Cell::new(null_mut()),
        download: RefCell::new(None), download_control: RefCell::new(None), temporary: RefCell::new(None), installing: RefCell::new(None),
    });
    let Some(class) = RegisteredWindow::new("BARS.Rust.Framework.Setup", Some(procedure), state.visual.canvas, icon) else {
        return false;
    };
    let window = class.create(null_mut(), "Подготовка к запуску", placement.bounds, window_style,
        (&mut *state as *mut State).cast());
    if window.is_null() { return false; }
    let visual = &state.visual;
    let scale = visual.scale;
    ui::frame(window, &visual.theme, scale);
    let child = |kind, text, style, id, x, y, width, height, font| {
        control(window, kind, text, style, id, scale.rect(x, y, width, height), font)
    };
    child("STATIC", "Менеджер автоматизации Барс", SS_NOPREFIX, 108, 74, 20, 550, 34, visual.title_font);
    child("STATIC", text, SS_NOPREFIX, 110, 74, 59, 550, 48, visual.font);
    if can_install {
        state.status.set(child("STATIC", "", SS_NOPREFIX, 111, 40, 126, 568, 50, visual.font));
        if let Some(path) = state.selected.borrow().as_ref() { state.status_path(path); }
        else { state.status("Локальный установщик не найден. Выбери папку или источник загрузки.", Tone::Text); }
        child("STATIC", "Источник загрузки", SS_NOPREFIX, 109, 24, 204, 600, 24, visual.button_font);
        for (id, title, x) in [(YANDEX, "Яндекс Диск", 24), (GOOGLE, "Google Диск", 228), (MICROSOFT, "Microsoft", 432)] {
            child("BUTTON", title, ACTION_STYLE, id, x, 233, 192, 38, visual.button_font);
        }
        child("BUTTON", "Выбрать папку…", ACTION_STYLE, PICK, 24, 286, 165, 44, visual.button_font);
        state.download_button.set(child("BUTTON", "Скачать…", ACTION_STYLE, DOWNLOAD, 201, 286, 133, 44, visual.button_font));
        child("BUTTON", "Закрыть", ACTION_STYLE, CLOSE, 346, 286, 133, 44, visual.button_font);
        state.install.set(child("BUTTON", "Установить", ACTION_STYLE, INSTALL, 491, 286, 133, 44, visual.button_font));
        state.update_actions(window);
    } else {
        child("BUTTON", "Закрыть", ACTION_STYLE, CLOSE, 483, 128, 141, 44, visual.button_font);
    }
    ShowWindow(window, SW_SHOWNORMAL);
    UpdateWindow(window);
    dialog_loop(window, false);
    state.launch.get()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn launches_only_after_success_and_confirmed_runtime() {
        assert_eq!(install_outcome(0, || true), InstallOutcome::Launch);
        assert_eq!(install_outcome(0, || false), InstallOutcome::Missing);
        for code in [1641, 3010] {
            assert_eq!(install_outcome(code, || panic!("A reboot blocks launch")), InstallOutcome::Restart);
        }
        assert_eq!(install_outcome(1603, || panic!("Installation failed")), InstallOutcome::Failed(1603));
    }
}
