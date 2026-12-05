use crate::{wide, INSTALLER, SHA256};
use sha2::{Digest, Sha256};
use std::{fs, io::{self, Read, Seek, SeekFrom, Write}, path::{Path, PathBuf}, ptr::{null, null_mut}, time::{SystemTime, UNIX_EPOCH}};
use std::{os::windows::fs::OpenOptionsExt, sync::{Mutex, atomic::{AtomicU8, AtomicU64, Ordering::Relaxed}}, time::Duration};
use windows_sys::{core::GUID, Win32::{Networking::WinHttp::*, Security::WinTrust::*}};

const SIZE: u64 = 121_346_568;
const YANDEX: &str = "https://cloud-api.yandex.net/v1/disk/public/resources/download?public_key=https%3A%2F%2Fdisk.yandex.ru%2Fd%2FI0sX3DFWoXUQWQ&path=%2F_barsmanager%2FNDP48-x86-x64-AllOS-ENU.exe";
// Public file in the verified mirror's _barsmanager directory.
const GOOGLE: &str = "https://drive.usercontent.google.com/download?id=1eq6O23As41IA7WY5GeQFcp847cmpAo9p&export=download&confirm=t";

struct Handle(*mut core::ffi::c_void);
impl Handle {
    fn new(raw: *mut core::ffi::c_void) -> io::Result<Self> {
        if raw.is_null() { Err(io::Error::last_os_error()) } else { Ok(Self(raw)) }
    }
}
impl Drop for Handle { fn drop(&mut self) { unsafe { WinHttpCloseHandle(self.0); } } }

pub struct DownloadControl {
    state: AtomicU8,
    received: AtomicU64,
    #[cfg(test)]
    resumed_from: AtomicU64,
    request: Mutex<Option<usize>>,
}

impl DownloadControl {
    pub fn new() -> Self {
        Self { state: AtomicU8::new(0), received: AtomicU64::new(0),
            #[cfg(test)]
            resumed_from: AtomicU64::new(0),
            request: Mutex::new(None) }
    }
    pub fn paused(&self) -> bool { self.state.load(Relaxed) == 1 }
    pub fn percent(&self) -> u64 { self.received.load(Relaxed).saturating_mul(100).checked_div(SIZE).unwrap_or(0).min(99) }
    pub fn toggle(&self) { self.change(if self.paused() { 0 } else { 1 }); }
    pub fn cancel(&self) { self.change(2); }

    fn change(&self, state: u8) {
        let mut active = self.request.lock().unwrap();
        self.state.store(state, Relaxed);
        if state != 0 {
            if let Some(handle) = active.take() {
                unsafe { WinHttpCloseHandle(handle as *mut _); }
            }
        }
    }

    fn check(&self) -> io::Result<()> {
        if self.state.load(Relaxed) == 0 { Ok(()) }
        else { Err(io::Error::new(io::ErrorKind::Interrupted, "Загрузка прервана.")) }
    }

    fn wait(&self) -> io::Result<()> {
        while self.paused() { std::thread::sleep(Duration::from_millis(100)); }
        self.check()
    }
}

struct Request<'a> {
    raw: *mut core::ffi::c_void,
    control: Option<&'a DownloadControl>,
}
impl<'a> Request<'a> {
    fn new(raw: *mut core::ffi::c_void, control: Option<&'a DownloadControl>) -> io::Result<Self> {
        if raw.is_null() { return Err(io::Error::last_os_error()); }
        if let Some(control) = control {
            let mut active = control.request.lock().unwrap();
            if let Err(error) = control.check() {
                unsafe { WinHttpCloseHandle(raw); }
                return Err(error);
            }
            *active = Some(raw as usize);
        }
        Ok(Self { raw, control })
    }
}
impl Drop for Request<'_> {
    fn drop(&mut self) {
        if let Some(control) = self.control {
            let mut active = control.request.lock().unwrap();
            if active.take().is_none() { return; }
        }
        unsafe { WinHttpCloseHandle(self.raw); }
    }
}

fn valid_range(range: &str, position: u64, size: u64) -> bool {
    size > position && range == format!("bytes {position}-{}/{size}", size - 1)
}

fn get<W: Write>(url: &str, limit: u64, output: &mut W, offset: u64, control: Option<&DownloadControl>,
    prepare: impl FnOnce(&mut W, u64) -> io::Result<()>) -> io::Result<u64> {
    let (host, resource) = url.strip_prefix("https://").and_then(|url| url.split_once('/'))
        .filter(|(host, _)| !host.is_empty() && host.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'.' || b == b'-'))
        .ok_or_else(|| io::Error::other("Источник вернул недопустимый HTTPS-адрес."))?;
    unsafe {
        let session = Handle::new(WinHttpOpen(wide("Bars-Automation-Manager").as_ptr(), WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, null(), null(), 0))?;
        WinHttpSetTimeouts(session.0, 15_000, 20_000, 20_000, 15_000);
        let connection = Handle::new(WinHttpConnect(session.0, wide(host).as_ptr(), 443, 0))?;
        let request = Request::new(WinHttpOpenRequest(connection.0, wide("GET").as_ptr(), wide(format!("/{resource}")).as_ptr(), null(), null(), null(), WINHTTP_FLAG_SECURE), control)?;
        let range = wide(if offset == 0 { String::new() } else { format!("Range: bytes={offset}-\r\n") });
        if WinHttpSendRequest(request.raw, range.as_ptr(), (range.len() - 1) as u32, null_mut(), 0, 0, 0) == 0 ||
            WinHttpReceiveResponse(request.raw, null_mut()) == 0 {
            return Err(io::Error::last_os_error());
        }
        let mut status = 0u32;
        let mut length = 4;
        if WinHttpQueryHeaders(request.raw, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, null(), (&mut status as *mut u32).cast(), &mut length, null_mut()) == 0 {
            return Err(io::Error::last_os_error());
        }
        let mut total = match status {
            200 => 0,
            206 if offset > 0 => {
                let mut value = [0u16; 128];
                let mut len = (value.len()*2) as u32;
                if WinHttpQueryHeaders(request.raw, WINHTTP_QUERY_CONTENT_RANGE, null(), value.as_mut_ptr().cast(), &mut len, null_mut()) == 0 ||
                    !valid_range(&String::from_utf16_lossy(&value[..(len as usize/2)]).trim_end_matches('\0'), offset, limit) {
                    return Err(io::Error::new(io::ErrorKind::InvalidData, "Сервер не подтвердил диапазон докачки."));
                }
                offset
            }
            416 if offset > 0 => return Err(io::Error::new(io::ErrorKind::InvalidData, "Сервер не подтвердил докачку.")),
            _ => return Err(io::Error::other(format!("Источник ответил HTTP {status}."))),
        };
        #[cfg(test)]
        if let Some(control) = control { control.resumed_from.store(total, Relaxed); }
        prepare(output, total)?;
        let mut buffer = [0u8; 64 * 1024];
        loop {
            if let Some(control) = control { control.check()?; control.received.store(total, Relaxed); }
            let mut count = 0;
            if WinHttpReadData(request.raw, buffer.as_mut_ptr().cast(), buffer.len() as u32, &mut count) == 0 { return Err(io::Error::last_os_error()); }
            if count == 0 { return Ok(total); }
            total += u64::from(count);
            if total > limit { return Err(io::Error::new(io::ErrorKind::InvalidData, "Источник вернул файл неожиданного размера.")); }
            output.write_all(&buffer[..count as usize])?;
        }
    }
}

pub fn verify(path: &Path, mut input: impl Read) -> io::Result<()> {
    let mut hash = Sha256::new();
    io::copy(&mut input, &mut hash)?;
    if format!("{:x}", hash.finalize()) != SHA256 {
        return Err(io::Error::other("Файл отличается от проверенного пакета Microsoft."));
    }
    let name = wide(path);
    unsafe {
        let mut file: WINTRUST_FILE_INFO = std::mem::zeroed();
        file.cbStruct = std::mem::size_of_val(&file) as u32;
        file.pcwszFilePath = name.as_ptr();
        let mut data: WINTRUST_DATA = std::mem::zeroed();
        data.cbStruct = std::mem::size_of_val(&data) as u32;
        data.dwUIChoice = WTD_UI_NONE;
        data.dwUnionChoice = WTD_CHOICE_FILE;
        data.Anonymous.pFile = &mut file;
        data.dwStateAction = WTD_STATEACTION_VERIFY;
        let mut policy = GUID::from_u128(0x00aac56b_cd44_11d0_8cc2_00c04fc295ee);
        let result = WinVerifyTrust(null_mut(), &mut policy, (&mut data as *mut WINTRUST_DATA).cast());
        data.dwStateAction = WTD_STATEACTION_CLOSE;
        WinVerifyTrust(null_mut(), &mut policy, (&mut data as *mut WINTRUST_DATA).cast());
        if result != 0 { return Err(io::Error::other(format!("Подпись установщика не подтверждена (0x{:08X}).", result as u32))); }
    }
    Ok(())
}

pub fn download_with_control(yandex: bool, control: &DownloadControl) -> io::Result<PathBuf> {
    let cache = std::env::var_os("LOCALAPPDATA").map(PathBuf::from).unwrap_or_else(std::env::temp_dir)
        .join("BARS").join("FrameworkDownloads").join(SHA256);
    download_into(yandex, control, &cache)
}

fn download_into(yandex: bool, control: &DownloadControl, cache: &Path) -> io::Result<PathBuf> {
    fs::create_dir_all(cache)?;
    let _lease = fs::OpenOptions::new().create(true).read(true).write(true).share_mode(0)
        .open(cache.join("download.lock"))?;
    let part = cache.join("download.part");
    let mut retries = 0;
    loop {
        control.wait()?;
        let mut file = fs::OpenOptions::new().create(true).read(true).write(true).open(&part)?;
        let mut offset = file.metadata()?.len();
        if offset == SIZE { break; }
        if offset > SIZE { file.set_len(0)?; offset = 0; }
        let result = (|| {
            let link = if yandex {
                let mut metadata = Vec::new();
                get(YANDEX, 64 * 1024, &mut metadata, 0, None, |_, _| Ok(()))?;
                let text = std::str::from_utf8(&metadata).map_err(io::Error::other)?;
                text.split_once("\"href\"").and_then(|(_, value)| value.trim_start().strip_prefix(':'))
                    .and_then(|value| value.trim_start().strip_prefix('"')).and_then(|value| value.split_once('"'))
                    .map(|(url, _)| url.to_owned()).ok_or_else(|| io::Error::other("Яндекс Диск не предоставил ссылку на установщик."))?
            } else { GOOGLE.to_owned() };
            get(&link.replace("\\/", "/"), SIZE, &mut file, offset, Some(control), |file, start| {
                file.set_len(start)?;
                file.seek(SeekFrom::Start(start))?;
                Ok(())
            })
        })();
        file.sync_data()?;
        if matches!(result, Ok(SIZE)) { break; }
        if control.paused() { continue; }
        control.check()?;
        if let Err(ref error) = result {
            if error.kind() == io::ErrorKind::InvalidData && offset > 0 { file.set_len(0)?; }
        }
        if retries >= 2 { return Err(result.err().unwrap_or_else(|| io::Error::other("Установщик скачан не полностью."))); }
        retries += 1;
    }

    control.wait()?;
    if let Err(error) = verify(&part, fs::File::open(&part)?) {
        let _ = fs::remove_file(&part);
        return Err(error);
    }
    let stamp = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_nanos();
    let folder = std::env::temp_dir().join(format!("bars-framework-{}-{stamp}", std::process::id()));
    fs::create_dir(&folder)?;
    let file = folder.join(INSTALLER);
    match fs::rename(&part, &file) {
        Ok(()) => Ok(file),
        Err(_) => {
            if let Err(error) = fs::copy(&part, &file) {
                remove(&file);
                return Err(error);
            }
            let _ = fs::remove_file(&part);
            Ok(file)
        }
    }
}

#[cfg(test)]
fn download(yandex: bool) -> io::Result<PathBuf> {
    download_with_control(yandex, &DownloadControl::new())
}

pub fn remove(file: &Path) {
    let _ = fs::remove_file(file);
    if let Some(folder) = file.parent() { let _ = fs::remove_dir(folder); }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ranges_and_pause_preserve_the_download_position() {
        assert!(valid_range("bytes 8-15/16", 8, 16));
        assert!(!valid_range("bytes 7-15/16", 8, 16));
        assert!(!valid_range("bytes 8-15/17", 8, 16));
        let control = DownloadControl::new();
        control.received.store(SIZE / 2, Relaxed);
        control.toggle();
        assert!(control.paused());
        assert_eq!(control.percent(), 50);
        assert!(control.check().is_err());
        control.toggle();
        assert!(control.check().is_ok());
        control.cancel();
        assert!(control.check().is_err());
    }

    #[test]
    fn rejects_wrong_payload() {
        let error = verify(Path::new(INSTALLER), &b"wrong installer"[..]).unwrap_err();
        assert!(error.to_string().contains("отличается"));
    }

    fn fixture_cache() -> PathBuf {
        PathBuf::from(std::env::var_os("BARS_FRAMEWORK_TEST_CACHE").expect("temporary test cache"))
    }

    #[test]
    #[ignore = "uses the real Framework source and retains a partial for a second process"]
    fn leaves_partial_after_pause_and_exit() {
        let control=DownloadControl::new();
        let cache=fixture_cache();
        std::thread::scope(|scope| {
            let worker=scope.spawn(||download_into(true,&control,&cache));
            let started=std::time::Instant::now();
            while control.received.load(Relaxed)<128*1024 && !worker.is_finished() && started.elapsed()<Duration::from_secs(30) {
                std::thread::sleep(Duration::from_millis(10));
            }
            control.toggle();
            std::thread::sleep(Duration::from_millis(200));
            let position=control.received.load(Relaxed);
            std::thread::sleep(Duration::from_millis(350));
            let stayed_paused=control.received.load(Relaxed)==position;
            control.cancel();
            assert!(worker.join().unwrap().is_err());
            assert!(stayed_paused);
        });
        let length=fs::metadata(cache.join("download.part")).unwrap().len();
        assert!(length>0 && length<SIZE);
        println!("Saved {length} bytes from Framework after pause and exit.");
    }

    #[test]
    #[ignore = "continues the real Framework transfer left by an earlier test process"]
    fn resumes_framework_in_new_process() {
        let cache=fixture_cache();
        let before=fs::metadata(cache.join("download.part")).unwrap().len();
        let control=DownloadControl::new();
        let file=download_into(true,&control,&cache).expect("resumed Framework download");
        assert_eq!(control.resumed_from.load(Relaxed),before);
        assert_eq!(fs::metadata(&file).unwrap().len(),SIZE);
        remove(&file);
        println!("Resumed at {before} bytes and verified Framework SHA-256 and signature.");
    }

    #[test]
    #[ignore = "downloads the Framework installer without executing it"]
    fn verifies_live_mirrors() {
        for yandex in [true, false] {
            let file = download(yandex).expect(if yandex { "Yandex Disk" } else { "Google Drive" });
            assert_eq!(fs::metadata(&file).unwrap().len(), SIZE);
            remove(&file);
        }
    }
}
