use flate2::{Decompress, FlushDecompress, Status};
use std::{
    ffi::OsString,
    fs::File,
    io::{BufWriter, Write},
    os::windows::ffi::OsStringExt,
    path::PathBuf,
    slice,
};
use zip::{write::SimpleFileOptions, CompressionMethod, DateTime, ZipWriter};

type ReadBlock = unsafe extern "C" fn(*mut u8, u32) -> i32;
type WriteBlock = unsafe extern "C" fn(*const u8, u32) -> i32;

// Status: 0 success, 1 invalid data, 2 callback stopped.
#[no_mangle]
pub unsafe extern "C" fn bars_zip_inflate(
    read: ReadBlock,
    write: WriteBlock,
    length: u64,
    checksum: u32,
) -> i32 {
    let mut decoder = Decompress::new(false);
    let mut crc = crc32fast::Hasher::new();
    let mut input = [0; 65536];
    let mut output = [0; 65536];
    let (mut begin, mut end) = (0, 0);
    let mut eof = false;
    loop {
        if begin == end && !eof {
            let count = read(input.as_mut_ptr(), input.len() as u32);
            if count < 0 || count as usize > input.len() {
                return 2;
            }
            begin = 0;
            end = count as usize;
            eof = count == 0;
        }
        let (before_in, before_out) = (decoder.total_in(), decoder.total_out());
        let status = match decoder.decompress(
            &input[begin..end],
            &mut output,
            FlushDecompress::None,
        ) {
            Ok(status) => status,
            Err(_) => return 1,
        };
        let consumed = (decoder.total_in() - before_in) as usize;
        let produced = (decoder.total_out() - before_out) as usize;
        begin += consumed;
        if decoder.total_out() > length {
            return 1;
        }
        if produced != 0 {
            crc.update(&output[..produced]);
            if write(output.as_ptr(), produced as u32) != 0 {
                return 2;
            }
        }
        if status == Status::StreamEnd {
            return i32::from(decoder.total_out() != length || crc.finalize() != checksum);
        }
        if consumed == 0 && produced == 0 {
            return 1;
        }
    }
}

type Writer = ZipWriter<BufWriter<File>>;

#[no_mangle]
pub unsafe extern "C" fn bars_zip_writer_open(path: *const u16, len: u32) -> *mut Writer {
    let path = PathBuf::from(OsString::from_wide(slice::from_raw_parts(path, len as usize)));
    match File::options().write(true).create_new(true).open(path) {
        Ok(file) => Box::into_raw(Box::new(ZipWriter::new(BufWriter::new(file)))),
        Err(_) => std::ptr::null_mut(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn bars_zip_writer_entry(
    writer: *mut Writer,
    name: *const u8,
    len: u32,
    length: u64,
    date: u16,
    time: u16,
) -> i32 {
    let Ok(name) = std::str::from_utf8(slice::from_raw_parts(name, len as usize)) else {
        return 1;
    };
    let modified = DateTime::try_from_msdos(date, time).unwrap_or_default();
    let options = SimpleFileOptions::default()
        .compression_method(CompressionMethod::Deflated)
        .compression_level(Some(1))
        .last_modified_time(modified)
        .large_file(length >= 4_000_000_000);
    i32::from((*writer).start_file(name, options).is_err())
}

#[no_mangle]
pub unsafe extern "C" fn bars_zip_writer_write(writer: *mut Writer, data: *const u8, len: u32) -> i32 {
    i32::from((*writer).write_all(slice::from_raw_parts(data, len as usize)).is_err())
}

#[no_mangle]
pub unsafe extern "C" fn bars_zip_writer_close(writer: *mut Writer, publish: i32) -> i32 {
    let writer = *Box::from_raw(writer);
    if publish == 0 {
        return 0;
    }
    match writer.finish() {
        Ok(mut output) => i32::from(output.flush().and_then(|_| output.get_ref().sync_all()).is_err()),
        Err(_) => 1,
    }
}
