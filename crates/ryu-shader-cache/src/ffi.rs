use crate::crc32::*;
use crate::lz4::*;
use crate::toc::*;
use std::slice;

pub const RYU_SHADER_CACHE_VERSION: u32 = 0x0001_0000;

#[no_mangle]
pub extern "C" fn ryu_shader_cache_version() -> u32 {
    RYU_SHADER_CACHE_VERSION
}

/// # Safety
/// `data` must be null or readable for `len` bytes. `out_header` may be null,
/// otherwise it must be writable for one `TocHeader`.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_validate_toc(
    data: *const u8,
    len: usize,
    expected_magic: u32,
    out_header: *mut TocHeader,
) -> i32 {
    if data.is_null() || len < 32 {
        return -1;
    }

    let slice = slice::from_raw_parts(data, len);
    match validate_header(slice, expected_magic) {
        Ok(header) => {
            if !out_header.is_null() {
                *out_header = header;
            }
            0
        }
        Err(TocError::InvalidMagic) => -2,
        Err(TocError::UnsupportedVersion) => -3,
        Err(_) => -4,
    }
}

/// # Safety
/// `data` must be null or readable for `len` bytes. `out_entries` must be null or
/// writable for `max_entries` elements and must not overlap `data`.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_parse_entries(
    data: *const u8,
    len: usize,
    out_entries: *mut OffsetAndSize,
    max_entries: usize,
) -> i32 {
    if data.is_null() || out_entries.is_null() || max_entries == 0 {
        return -1;
    }

    let slice = slice::from_raw_parts(data, len);
    let out_slice = slice::from_raw_parts_mut(out_entries, max_entries);

    // Negative results match `ryu_shader_cache_validate_toc`'s header error codes.
    match parse_toc_entries(slice, out_slice) {
        Ok(count) => count as i32,
        Err(TocError::InvalidMagic) => -2,
        Err(TocError::UnsupportedVersion) => -3,
        Err(_) => -1,
    }
}

/// Parses 8-byte `u64` data offsets from a Ryubing `TOCS` (shared.toc) buffer.
///
/// # Safety
/// `data` must be null or readable for `len` bytes; `out_offsets` must be null or
/// writable for `max_entries` `u64`s.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_parse_shared_toc(
    data: *const u8,
    len: usize,
    out_offsets: *mut u64,
    max_entries: usize,
) -> i32 {
    if data.is_null() || out_offsets.is_null() || max_entries == 0 {
        return -1;
    }

    let slice = slice::from_raw_parts(data, len);
    let out_slice = slice::from_raw_parts_mut(out_offsets, max_entries);

    match parse_shared_toc_offsets(slice, out_slice) {
        Ok(count) => count as i32,
        Err(TocError::InvalidMagic) => -2,
        Err(TocError::UnsupportedVersion) => -3,
        Err(_) => -1,
    }
}

/// Validates a Ryubing guest shader cache (`TOCG`, v1.1) header.
///
/// # Safety
/// `data` must be null or readable for `len` bytes; `out_header` may be null or writable.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_validate_guest_toc(
    data: *const u8,
    len: usize,
    out_header: *mut TocGuestHeader,
) -> i32 {
    if data.is_null() || len < 32 {
        return -1;
    }

    let slice = slice::from_raw_parts(data, len);
    match validate_guest_toc(slice) {
        Ok(header) => {
            if !out_header.is_null() {
                *out_header = header;
            }
            0
        }
        Err(TocError::InvalidMagic) => -2,
        Err(TocError::UnsupportedVersion) => -3,
        Err(_) => -4,
    }
}

/// Parses 16-byte `TocGuestEntry` records from a Ryubing `TOCG` (v1.1) buffer.
///
/// # Safety
/// `data` must be null or readable for `len` bytes; `out_entries` must be null or
/// writable for `max_entries` `TocGuestEntry` items.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_parse_guest_toc(
    data: *const u8,
    len: usize,
    out_entries: *mut TocGuestEntry,
    max_entries: usize,
) -> i32 {
    if data.is_null() || out_entries.is_null() || max_entries == 0 {
        return -1;
    }

    let slice = slice::from_raw_parts(data, len);
    let out_slice = slice::from_raw_parts_mut(out_entries, max_entries);

    match parse_guest_toc_entries(slice, out_slice) {
        Ok(count) => count as i32,
        Err(TocError::InvalidMagic) => -2,
        Err(TocError::UnsupportedVersion) => -3,
        Err(_) => -1,
    }
}

/// # Safety
/// `src` must be null or readable for `src_len` bytes and `dst` null or writable for
/// `dst_cap` bytes, without overlap. `out_uncompressed_len` may be null, otherwise it
/// must be writable for one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_decompress_lz4(
    src: *const u8,
    src_len: usize,
    dst: *mut u8,
    dst_cap: usize,
    out_uncompressed_len: *mut usize,
) -> i32 {
    if src.is_null() || dst.is_null() || src_len == 0 || dst_cap == 0 {
        return -1;
    }

    let src_slice = slice::from_raw_parts(src, src_len);
    let dst_slice = slice::from_raw_parts_mut(dst, dst_cap);

    match decompress_lz4_block(src_slice, dst_slice) {
        Ok(decomp_len) => {
            if !out_uncompressed_len.is_null() {
                *out_uncompressed_len = decomp_len;
            }
            0
        }
        Err(_) => -2,
    }
}

/// Returns 0 for a null or empty buffer (there is no separate error channel).
///
/// # Safety
/// `data` must be null or readable for `len` bytes.
#[no_mangle]
pub unsafe extern "C" fn ryu_shader_cache_crc32(data: *const u8, len: usize) -> u32 {
    if data.is_null() || len == 0 {
        return 0;
    }

    let slice = slice::from_raw_parts(data, len);
    compute_crc32(slice)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn version_matches_constant() {
        assert_eq!(ryu_shader_cache_version(), RYU_SHADER_CACHE_VERSION);
        assert_eq!(RYU_SHADER_CACHE_VERSION, 0x0001_0000);
    }

    #[test]
    fn null_pointers_are_rejected() {
        let data = [0u8; 64];
        let mut out = [0u8; 64];
        let mut entries = [OffsetAndSize::default(); 4];
        let mut len = 7usize;
        // SAFETY: null buffers are rejected before use; every non-null pointer
        // refers to a live local of the stated length.
        unsafe {
            assert_eq!(
                ryu_shader_cache_validate_toc(ptr::null(), 64, 0, ptr::null_mut()),
                -1
            );
            // A null `out_header` is optional: validation still runs (bad magic here).
            assert_eq!(
                ryu_shader_cache_validate_toc(data.as_ptr(), 64, 0x1234_5678, ptr::null_mut()),
                -2
            );
            assert_eq!(
                ryu_shader_cache_parse_entries(ptr::null(), 64, entries.as_mut_ptr(), 4),
                -1
            );
            assert_eq!(
                ryu_shader_cache_parse_entries(data.as_ptr(), 64, ptr::null_mut(), 4),
                -1
            );
            assert_eq!(
                ryu_shader_cache_decompress_lz4(ptr::null(), 64, out.as_mut_ptr(), 64, &mut len),
                -1
            );
            assert_eq!(
                ryu_shader_cache_decompress_lz4(data.as_ptr(), 64, ptr::null_mut(), 64, &mut len),
                -1
            );
            assert_eq!(len, 7);
            assert_eq!(ryu_shader_cache_crc32(ptr::null(), 64), 0);

            // Verify TOCS 8B offset parsing and TOCG v1.1 parsing.
            let mut tocs = [0u8; 48];
            tocs[0..4].copy_from_slice(&TOCS_MAGIC.to_le_bytes());
            tocs[4..8].copy_from_slice(&FILE_FORMAT_VERSION_PACKED.to_le_bytes());
            tocs[32..40].copy_from_slice(&0x1000u64.to_le_bytes());
            tocs[40..48].copy_from_slice(&0x2400u64.to_le_bytes());
            let mut offs = [0u64; 4];
            assert_eq!(
                ryu_shader_cache_parse_shared_toc(tocs.as_ptr(), tocs.len(), offs.as_mut_ptr(), 4),
                2
            );
            assert_eq!(&offs[..2], &[0x1000, 0x2400]);

            let mut tocg = [0u8; 48];
            tocg[0..4].copy_from_slice(&TOCG_MAGIC.to_le_bytes());
            tocg[4..8].copy_from_slice(&GUEST_FILE_FORMAT_VERSION_PACKED.to_le_bytes());
            tocg[12..16].copy_from_slice(&1u32.to_le_bytes());
            tocg[32..36].copy_from_slice(&64u32.to_le_bytes());
            tocg[36..40].copy_from_slice(&128u32.to_le_bytes());
            tocg[40..44].copy_from_slice(&16u32.to_le_bytes());
            tocg[44..48].copy_from_slice(&0xDEAD_BEEFu32.to_le_bytes());
            let mut gh = TocGuestHeader::default();
            assert_eq!(
                ryu_shader_cache_validate_guest_toc(tocg.as_ptr(), tocg.len(), &mut gh),
                0
            );
            assert_eq!(gh.modifications_count, 1);
            let mut gentries = [TocGuestEntry::default(); 2];
            assert_eq!(
                ryu_shader_cache_parse_guest_toc(
                    tocg.as_ptr(),
                    tocg.len(),
                    gentries.as_mut_ptr(),
                    2
                ),
                1
            );
            assert_eq!(
                gentries[0],
                TocGuestEntry {
                    offset: 64,
                    code_size: 128,
                    cb1_data_size: 16,
                    hash: 0xDEAD_BEEF
                }
            );
        }
    }
}
