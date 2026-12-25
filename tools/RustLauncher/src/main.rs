#![windows_subsystem = "windows"]

mod setup;
mod setup_ui;
mod framework_cloud;
mod protected_cache;

use sha2::{Digest, Sha256};
use std::{
    env, fs,
    io,
    os::windows::{ffi::OsStrExt, fs::{MetadataExt, OpenOptionsExt}},
    path::{Path, PathBuf},
    process::{self, Command},
    time::{Instant, SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::{
    Foundation::{HWND, CloseHandle},
    System::Threading::{WaitForSingleObject, GetExitCodeProcess},
    UI::Shell::{ShellExecuteExW, SHELLEXECUTEINFOW, SEE_MASK_NOCLOSEPROCESS},
    System::Registry::{RegGetValueW, HKEY_LOCAL_MACHINE},
    UI::{Shell::{IsUserAnAdmin, ShellExecuteW}, WindowsAndMessaging::AllowSetForegroundWindow},
};

include!(concat!(env!("OUT_DIR"), "/manager_metadata.rs"));
const COMPRESSED_MANAGER: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/manager.deflate"));
#[cfg(test)]
const MANAGER: &[u8] = include_bytes!(env!("BARS_EMBEDDED_MANAGER"));

fn extract_manager(output: &mut fs::File) -> io::Result<()> {
    let mut input = flate2::read::DeflateDecoder::new(COMPRESSED_MANAGER);
    if io::copy(&mut input, output)? != IMAGE_SIZE {
        return Err(io::Error::other("Неверный размер встроенного менеджера."));
    }
    output.sync_all()
}
const INSTALLER: &str = "NDP48-x86-x64-AllOS-ENU.exe";
const PACKAGE_FOLDER: &str = "_barsmanager";
const MICROSOFT_PAGE: &str = "https://dotnet.microsoft.com/ru-ru/download/dotnet-framework/thank-you/net48-offline-installer";
const SHA256: &str = "0a3a390c47e639d0f7fc65b21195fee6b7f65b066f80f70c60fab191d14b7e40";
const REQUIRED_FRAMEWORK: u32 = 528040;

fn wide(value: impl AsRef<std::ffi::OsStr>) -> Vec<u16> {
    value.as_ref().encode_wide().chain(Some(0)).collect()
}

fn release() -> (u32, u32) {
    let mut value: u32 = 0;
    let mut size: u32 = 4;
    let status = unsafe {
        RegGetValueW(HKEY_LOCAL_MACHINE,
            wide(r"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full").as_ptr(),
            wide("Release").as_ptr(), 0x20010, std::ptr::null_mut(),
            (&mut value as *mut u32).cast(), &mut size)
    };
    (value, status)
}

fn framework_ready() -> bool {
    let (version, status) = release();
    status == 0 && version >= REQUIRED_FRAMEWORK
}

fn local_package(folder: &Path) -> Option<PathBuf> {
    [folder.join(INSTALLER), folder.join(PACKAGE_FOLDER).join(INSTALLER)]
        .into_iter().find(|file| file.is_file())
}

fn locate(directory: &Path) -> Option<PathBuf> {
    [Some(directory), directory.parent(), Some(Path::new(r"C:\Менеджер автоматизации Барс"))]
        .into_iter().flatten().find_map(|root| {
            let folder = if root.file_name().is_some_and(|name| name.to_string_lossy().eq_ignore_ascii_case(PACKAGE_FOLDER)) {
                root.to_path_buf()
            } else { root.join(PACKAGE_FOLDER) };
            let file = folder.join(INSTALLER);
            file.is_file().then_some(file)
        })
}

fn open(owner: HWND, verb: &str, target: impl AsRef<std::ffi::OsStr>) -> bool {
    unsafe {
        ShellExecuteW(owner, wide(verb).as_ptr(), wide(target).as_ptr(),
            std::ptr::null(), std::ptr::null(), 1) as isize > 32
    }
}

fn install(file: &Path) -> io::Result<u32> {
    let input = fs::OpenOptions::new().read(true).share_mode(1).open(file)?;
    framework_cloud::verify(file, &input)?;
    let path=wide(file);
    let verb=wide("runas");
    unsafe {
        let mut request: SHELLEXECUTEINFOW=std::mem::zeroed();
        request.cbSize=std::mem::size_of_val(&request) as u32;
        request.fMask=SEE_MASK_NOCLOSEPROCESS;
        request.lpVerb=verb.as_ptr();
        request.lpFile=path.as_ptr();
        request.nShow=1;
        if ShellExecuteExW(&mut request)==0||request.hProcess.is_null() {
            return Err(io::Error::last_os_error());
        }
        drop(input);
        let mut code=0;
        let success=WaitForSingleObject(request.hProcess,u32::MAX)==0 &&
            GetExitCodeProcess(request.hProcess,&mut code)!=0;
        let error=io::Error::last_os_error();
        CloseHandle(request.hProcess);
        if success {Ok(code)} else {Err(error)}
    }
}


fn checked_cache(name: &std::ffi::OsStr) -> io::Result<(PathBuf, fs::File, bool)> {
    let folder = protected_cache::folder(IMAGE_SHA256)?;
    populate_cache(&folder, name)
}

fn populate_cache(folder: &Path, name: &std::ffi::OsStr) -> io::Result<(PathBuf, fs::File, bool)> {
    let path = folder.join(name);
    // Serialize validation/recovery inside the protected directory. A partial
    // image from an interrupted extraction must not poison this version forever.
    let lock_path = folder.join("extract.lock");
    let mut lock = None;
    for _ in 0..20 {
        match fs::OpenOptions::new().write(true).create(true).truncate(false).share_mode(0).open(&lock_path) {
            Ok(file) => { lock = Some(file); break; }
            Err(error) if error.raw_os_error() == Some(32) => std::thread::sleep(std::time::Duration::from_millis(50)),
            Err(error) => return Err(error),
        }
    }
    let _lock = lock.ok_or_else(|| io::Error::other("Кэш используется другим запуском."))?;
    let created = match verify_cached_image(&path) {
        Ok(image) => return Ok((path, image, false)),
        Err(_) => {
            if path.exists() { fs::remove_file(&path)?; }
            let stamp = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_nanos();
            let staging = folder.join(format!("extract-{}-{stamp}.tmp", process::id()));
            let result = (|| {
                let mut output = fs::OpenOptions::new().write(true).create_new(true).share_mode(0).open(&staging)?;
                extract_manager(&mut output)?; drop(output);
                fs::rename(&staging, &path)
            })();
            if result.is_err() { let _ = fs::remove_file(&staging); }
            result?;
            true
        }
    };
    Ok((path.clone(), verify_cached_image(&path)?, created))
}

#[cfg(test)]
mod cache_tests {
    use super::*;
    #[test]
    fn interrupted_cache_is_repaired_and_locked_image_is_never_replaced() {
        let stamp = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
        let folder = env::temp_dir().join(format!("bars-cache-test-{}-{stamp}", process::id()));
        fs::create_dir(&folder).unwrap();
        let name = std::ffi::OsStr::new("fixture.exe");
        let path = folder.join(name);
        fs::write(&path, b"partial").unwrap();
        let (_, image, repaired) = populate_cache(&folder, name).unwrap();
        assert!(repaired); assert_eq!(image.metadata().unwrap().len(), MANAGER.len() as u64);
        assert!(fs::OpenOptions::new().write(true).truncate(true).open(&path).is_err());
        drop(image);
        let (_, image, repaired) = populate_cache(&folder, name).unwrap();
        assert!(!repaired); drop(image);
        let mut corrupt = MANAGER.to_vec(); corrupt[0] ^= 0xff;
        fs::write(&path, corrupt).unwrap();
        let (_, image, repaired) = populate_cache(&folder, name).unwrap();
        assert!(repaired); drop(image);
        assert_eq!(fs::read(&path).unwrap(), MANAGER);
        assert!(!fs::read_dir(&folder).unwrap().any(|entry| entry.unwrap().path().extension().is_some_and(|ext| ext == "tmp")));
        fs::remove_dir_all(folder).unwrap();
    }
}

fn verify_cached_image(path: &Path) -> io::Result<fs::File> {
    if fs::symlink_metadata(&path)?.file_attributes() & 0x400 != 0 {
        return Err(io::Error::other("Точка перенаправления в файле кэша."));
    }
    let mut image = fs::OpenOptions::new().read(true).share_mode(1).open(&path)?;
    if image.metadata()?.len() != IMAGE_SIZE {
        return Err(io::Error::other("Размер копии менеджера в кэше отличается."));
    }
    let mut hash = Sha256::new();
    io::copy(&mut image, &mut hash)?;
    if format!("{:x}", hash.finalize()) != IMAGE_SHA256 {
        return Err(io::Error::other("Содержимое копии менеджера в кэше отличается."));
    }
    Ok(image)
}

fn run_manager(file: &Path, directory: &Path, trace: &mut StartupTrace) -> io::Result<i32> {
    trace.mark("native.spawn.begin");
    let mut child = Command::new(file)
        .args(env::args_os().skip(1))
        .current_dir(directory)
        .env("BARS_MANAGER_LAUNCH_DIRECTORY", directory)

        .spawn()?;
    trace.mark("native.spawn.end");
    unsafe { AllowSetForegroundWindow(child.id()); }
    trace.save(child.id(), None);
    let code = child.wait()?.code().unwrap_or(1);
    trace.mark("native.child-exit");
    trace.save(child.id(), Some(code));
    Ok(code)
}

fn start_manager(directory: &Path, name: &std::ffi::OsStr, trace: &mut StartupTrace) -> io::Result<i32> {
    if unsafe { IsUserAnAdmin() } != 0 {
        if let Ok((file, _locked_image, created)) = checked_cache(name) {
            trace.mark(if created { "native.cache-created" } else { "native.cache-hit" });
            return run_manager(&file, directory, trace);
        }
        trace.mark("native.cache-unavailable");
    } else {
        trace.mark("native.cache-skipped-standard");
    }
    let stamp = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_nanos();
    let temporary = env::temp_dir().join(format!("bars-manager-{}-{stamp}", process::id()));
    fs::create_dir(&temporary)?;
    trace.mark("native.temp-ready");
    let file = temporary.join(name);
    let result = (|| {
        let mut output = fs::OpenOptions::new().write(true).create_new(true).share_mode(0).open(&file)?;
        extract_manager(&mut output)?;
        drop(output);
        let _verified_image = verify_cached_image(&file)?;
        trace.mark("native.extracted");
        run_manager(&file, directory, trace)
    })();
    let _ = fs::remove_file(file);
    let _ = fs::remove_dir(temporary);
    result
}

struct StartupTrace {
    start: Instant,
    origin_ms: u128,
    events: Vec<(&'static str, u128)>,
}

impl StartupTrace {
    fn new() -> Self {
        let start = Instant::now();
        let origin_ms = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_millis();
        let events = Vec::new();
        Self { start, origin_ms, events }
    }

    fn mark(&mut self, name: &'static str) {
        self.events.push((name, self.start.elapsed().as_millis()));
    }

    fn save(&self, child: u32, code: Option<i32>) {
        let Some(root) = env::var_os("LOCALAPPDATA") else { return; };
        let directory = PathBuf::from(root).join("BARS").join("Менеджер автоматизации Барс").join("logs").join("Debug").join("Rust");
        if fs::create_dir_all(&directory).is_err() { return; }
        let mut report = format!("native_origin_unix_ms={} | pid={} | child={}\n", self.origin_ms, process::id(), child);
        for (name, time) in &self.events {
            report.push_str(&format!("{time} | {name}\n"));
        }
        if let Some(code) = code { report.push_str(&format!("exit={code} | hex=0x{:08X}\n", code as u32)); }
        let _ = fs::write(directory.join(format!("native-startup-{}-{}-{child}.log", self.origin_ms, process::id())), report);
    }
}

fn main() {
    if env::args_os().nth(1).as_deref() == Some(std::ffi::OsStr::new("--preview-framework-ui")) {
        setup::preview(env::args_os().nth(2).as_deref() != Some(std::ffi::OsStr::new("light")));
        return;
    }
    let mut trace = StartupTrace::new();
    trace.mark("native.entry");
    let (version, status) = release();
    trace.mark("native.framework-checked");
    if env::args_os().nth(1).as_deref() == Some(std::ffi::OsStr::new("--check-framework")) {
        process::exit(if status == 0 && version >= REQUIRED_FRAMEWORK { 0 } else { 2 });
    }
    if status != 0 && status != 2 && status != 3 {
        trace.mark("native.framework-check-failed");
        trace.save(0, Some(status as i32));
        setup::show(None, &format!("Не удалось проверить .NET Framework. Код Windows: {status}."), false);
        process::exit(1);
    }
    let executable = match env::current_exe() {
        Ok(file) => file,
        Err(error) => {
            trace.mark("native.executable-path-failed");
            trace.save(0, error.raw_os_error());
            setup::show(None, &format!("Не удалось определить расположение программы. {error}"), false);
            process::exit(1);
        }
    };
    let directory = executable.parent().unwrap_or(Path::new("."));
    if version < REQUIRED_FRAMEWORK {
        trace.mark("native.framework-required");
        let installed = setup::show(locate(directory), "Для запуска нужен .NET Framework 4.8.", true);
        if !installed { trace.mark("native.framework-setup-incomplete"); trace.save(0, Some(2)); process::exit(2); }
        match Command::new(&executable).args(env::args_os().skip(1)).spawn() {
            Ok(child) => {
                trace.mark("native.framework-installed-relaunch");
                trace.save(child.id(), Some(0));
                unsafe { AllowSetForegroundWindow(child.id()); }
                process::exit(0);
            }
            Err(error) => {
                trace.mark("native.framework-relaunch-failed");
                trace.save(0, error.raw_os_error());
                setup::show(None, &format!("Framework установлен, но менеджер не запустился. {error}"), false);
                process::exit(1);
            }
        }
    }
    match start_manager(directory, executable.file_name().unwrap_or(std::ffi::OsStr::new("Bars.Automation.Manager.exe")), &mut trace) {
        Ok(code) => process::exit(code),
        Err(error) => {
            trace.mark("native.manager-launch-failed");
            trace.save(0, error.raw_os_error());
            setup::show(None, &format!("Не удалось открыть Менеджер автоматизации Барс. {error}"), false);
            process::exit(1);
        }
    }
}
