mod archive;
mod projection;

/// Continue a ZIP (IEEE) CRC from the finalized checksum of the preceding bytes.
///
/// The caller must provide a readable buffer of `len` bytes for this call.
#[no_mangle]
pub unsafe extern "C" fn bars_zip_crc32(previous: u32, bytes: *const u8, len: u32) -> u32 {
    if len == 0 {
        return previous;
    }

    let mut hasher = crc32fast::Hasher::new_with_initial(previous);
    // The buffer is borrowed only for this call and never retained.
    hasher.update(unsafe { std::slice::from_raw_parts(bytes, len as usize) });
    hasher.finalize()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn crc_matches_zip_vector_across_chunks() {
        let first = b"1234";
        let second = b"56789";
        unsafe {
            let crc = bars_zip_crc32(0, first.as_ptr(), first.len() as u32);
            assert_eq!(bars_zip_crc32(crc, second.as_ptr(), second.len() as u32), 0xcbf43926);
            assert_eq!(bars_zip_crc32(crc, std::ptr::null(), 0), crc);
        }
    }
}
