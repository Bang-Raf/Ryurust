use crate::aes_ctr::{decrypt_nca_ctr, decrypt_nca_ctr_inplace};
use crate::deflate_codec::decompress_deflate_block;
use crate::lz4_codec::{compress_lz4_block, decompress_lz4_block};
use crate::nso::{load_nso_segments, parse_nso_header, scan_ro_section_info, RyuNsoHeaderInfo};
use crate::pfs0::{find_pfs0_file, get_pfs0_entry, parse_pfs0_header};
use crate::zstd_codec::{compress_zstd_block, decompress_zstd_block};
use std::slice;

pub const RYU_STORAGE_OK: i32 = 0;
pub const RYU_STORAGE_ERR_NULL_PTR: i32 = -1;
pub const RYU_STORAGE_ERR_CAPACITY: i32 = -2;
pub const RYU_STORAGE_ERR_CORRUPT_HEADER: i32 = -3;
pub const RYU_STORAGE_ERR_DECOMPRESS: i32 = -4;
pub const RYU_STORAGE_ERR_NOT_FOUND: i32 = -5;

pub const RYU_STORAGE_FS_VERSION: u32 = 0x0001_0000;

#[no_mangle]
pub extern "C" fn ryu_storage_fs_version() -> u32 {
    RYU_STORAGE_FS_VERSION
}

/// # Safety
/// `src` must be valid for reads and `dst` for writes of `len` bytes, and the two
/// buffers must not overlap (no in-place decryption). `key` and the counter must each
/// be valid for reads of 16 bytes.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_nca_decrypt_stream(
    src: *const u8,
    dst: *mut u8,
    len: usize,
    key: *const u8,
    counter: *const u8,
) -> i32 {
    ryu_storage_nca_decrypt_ctr_offset(src, dst, len, key, counter, 0)
}

/// # Safety
/// `src` must be valid for reads and `dst` for writes of `len` bytes; the two buffers must
/// either be disjoint or start at the same address (`src == dst`, in-place decryption).
/// `key` and the counter must each be valid for reads of 16 bytes.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_nca_decrypt_ctr_offset(
    src: *const u8,
    dst: *mut u8,
    len: usize,
    key: *const u8,
    base_counter: *const u8,
    offset_bytes: u64,
) -> i32 {
    if src.is_null() || dst.is_null() || key.is_null() || base_counter.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if len == 0 {
        return RYU_STORAGE_OK;
    }

    let key_arr = *(key as *const [u8; 16]);
    let counter_arr = *(base_counter as *const [u8; 16]);

    if std::ptr::eq(src, dst.cast_const()) {
        let dst_slice = slice::from_raw_parts_mut(dst, len);
        decrypt_nca_ctr_inplace(dst_slice, &key_arr, &counter_arr, offset_bytes);
        RYU_STORAGE_OK
    } else {
        let src_slice = slice::from_raw_parts(src, len);
        let dst_slice = slice::from_raw_parts_mut(dst, len);
        match decrypt_nca_ctr(src_slice, dst_slice, &key_arr, &counter_arr, offset_bytes) {
            Ok(_) => RYU_STORAGE_OK,
            Err(_) => RYU_STORAGE_ERR_DECOMPRESS,
        }
    }
}

/// # Safety
/// `buf` must be valid for reads and writes of `len` bytes. `key` and `base_counter`
/// must each be valid for reads of 16 bytes.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_nca_decrypt_ctr_inplace(
    buf: *mut u8,
    len: usize,
    key: *const u8,
    base_counter: *const u8,
    offset_bytes: u64,
) -> i32 {
    if buf.is_null() || key.is_null() || base_counter.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if len == 0 {
        return RYU_STORAGE_OK;
    }
    let buf_slice = slice::from_raw_parts_mut(buf, len);
    let key_arr = *(key as *const [u8; 16]);
    let counter_arr = *(base_counter as *const [u8; 16]);
    decrypt_nca_ctr_inplace(buf_slice, &key_arr, &counter_arr, offset_bytes);
    RYU_STORAGE_OK
}

/// # Safety
/// `src` must be valid for reads of `src_len` bytes and `dst` for writes of
/// `dst_capacity` bytes, without overlapping; `out_decompressed_bytes` must be valid for
/// writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_lz4_decompress_block(
    src: *const u8,
    src_len: usize,
    dst: *mut u8,
    dst_capacity: usize,
    out_decompressed_bytes: *mut usize,
) -> i32 {
    if src.is_null() || dst.is_null() || out_decompressed_bytes.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if src_len == 0 {
        *out_decompressed_bytes = 0;
        return RYU_STORAGE_OK;
    }

    let src_slice = slice::from_raw_parts(src, src_len);
    let dst_slice = slice::from_raw_parts_mut(dst, dst_capacity);

    match decompress_lz4_block(src_slice, dst_slice) {
        Ok(decompressed_len) => {
            *out_decompressed_bytes = decompressed_len;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_DECOMPRESS,
    }
}

/// # Safety
/// `src` must be valid for reads of `src_len` bytes and `dst` for writes of
/// `dst_capacity` bytes, without overlapping; `out_compressed_bytes` must be valid for
/// writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_lz4_compress_block(
    src: *const u8,
    src_len: usize,
    dst: *mut u8,
    dst_capacity: usize,
    out_compressed_bytes: *mut usize,
) -> i32 {
    if src.is_null() || dst.is_null() || out_compressed_bytes.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if src_len == 0 {
        *out_compressed_bytes = 0;
        return RYU_STORAGE_OK;
    }

    let src_slice = slice::from_raw_parts(src, src_len);
    let dst_slice = slice::from_raw_parts_mut(dst, dst_capacity);

    match compress_lz4_block(src_slice, dst_slice) {
        Ok(compressed_len) => {
            *out_compressed_bytes = compressed_len;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_CAPACITY,
    }
}

/// # Safety
/// `src` must be valid for reads of `src_len` bytes and `dst` for writes of
/// `dst_capacity` bytes, without overlapping; `out_decompressed_bytes` must be valid for
/// writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_zstd_decompress_block(
    src: *const u8,
    src_len: usize,
    dst: *mut u8,
    dst_capacity: usize,
    out_decompressed_bytes: *mut usize,
) -> i32 {
    if src.is_null() || dst.is_null() || out_decompressed_bytes.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if src_len == 0 {
        *out_decompressed_bytes = 0;
        return RYU_STORAGE_OK;
    }

    let src_slice = slice::from_raw_parts(src, src_len);
    let dst_slice = slice::from_raw_parts_mut(dst, dst_capacity);

    match decompress_zstd_block(src_slice, dst_slice) {
        Ok(decompressed_len) => {
            *out_decompressed_bytes = decompressed_len;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_DECOMPRESS,
    }
}

/// # Safety
/// `src` must be valid for reads of `src_len` bytes and `dst` for writes of
/// `dst_capacity` bytes, without overlapping; `out_compressed_bytes` must be valid for
/// writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_zstd_compress_block(
    src: *const u8,
    src_len: usize,
    dst: *mut u8,
    dst_capacity: usize,
    compression_level: i32,
    out_compressed_bytes: *mut usize,
) -> i32 {
    if src.is_null() || dst.is_null() || out_compressed_bytes.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if src_len == 0 {
        *out_compressed_bytes = 0;
        return RYU_STORAGE_OK;
    }

    let src_slice = slice::from_raw_parts(src, src_len);
    let dst_slice = slice::from_raw_parts_mut(dst, dst_capacity);

    match compress_zstd_block(src_slice, dst_slice, compression_level) {
        Ok(compressed_len) => {
            *out_compressed_bytes = compressed_len;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_CAPACITY,
    }
}

/// # Safety
/// `src` must be valid for reads of `src_len` bytes and `dst` for writes of
/// `dst_capacity` bytes, without overlapping; `out_decompressed_bytes` must be valid for
/// writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_deflate_decompress_block(
    src: *const u8,
    src_len: usize,
    dst: *mut u8,
    dst_capacity: usize,
    out_decompressed_bytes: *mut usize,
) -> i32 {
    if src.is_null() || dst.is_null() || out_decompressed_bytes.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }
    if src_len == 0 {
        *out_decompressed_bytes = 0;
        return RYU_STORAGE_OK;
    }

    let src_slice = slice::from_raw_parts(src, src_len);
    let dst_slice = slice::from_raw_parts_mut(dst, dst_capacity);

    match decompress_deflate_block(src_slice, dst_slice) {
        Ok(decompressed_len) => {
            *out_decompressed_bytes = decompressed_len;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_DECOMPRESS,
    }
}

/// # Safety
/// `header_ptr` must be valid for reads of `header_len` bytes; both out-pointers must
/// be valid for writing one `u32`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_pfs0_verify_header(
    header_ptr: *const u8,
    header_len: usize,
    out_num_files: *mut u32,
    out_string_table_size: *mut u32,
) -> i32 {
    if header_ptr.is_null() || out_num_files.is_null() || out_string_table_size.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }

    let data = slice::from_raw_parts(header_ptr, header_len);
    match parse_pfs0_header(data) {
        Ok(info) => {
            *out_num_files = info.num_files;
            *out_string_table_size = info.string_table_size;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_CORRUPT_HEADER,
    }
}

/// # Safety
/// `header_ptr` must be valid for reads of `header_len` bytes and `file_name_ptr` for
/// reads of `file_name_len` bytes; both out-pointers must be valid for writing one `u64`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_pfs0_find_file(
    header_ptr: *const u8,
    header_len: usize,
    file_name_ptr: *const u8,
    file_name_len: usize,
    out_offset: *mut u64,
    out_size: *mut u64,
) -> i32 {
    if header_ptr.is_null() || file_name_ptr.is_null() || out_offset.is_null() || out_size.is_null()
    {
        return RYU_STORAGE_ERR_NULL_PTR;
    }

    let data = slice::from_raw_parts(header_ptr, header_len);
    let name_bytes = slice::from_raw_parts(file_name_ptr, file_name_len);
    let name_str = match std::str::from_utf8(name_bytes) {
        Ok(s) => s,
        Err(_) => return RYU_STORAGE_ERR_NOT_FOUND,
    };

    match find_pfs0_file(data, name_str) {
        Ok(entry) => {
            *out_offset = entry.offset;
            *out_size = entry.size;
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_NOT_FOUND,
    }
}

/// # Safety
/// `header_ptr` must be valid for reads of `header_len` bytes and `name_buf` for writes
/// of `name_buf_capacity` bytes; `out_offset`/`out_size` must be valid for writing one
/// `u64` and `out_name_len` for writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_pfs0_get_entry(
    header_ptr: *const u8,
    header_len: usize,
    index: u32,
    out_offset: *mut u64,
    out_size: *mut u64,
    name_buf: *mut u8,
    name_buf_capacity: usize,
    out_name_len: *mut usize,
) -> i32 {
    if header_ptr.is_null()
        || out_offset.is_null()
        || out_size.is_null()
        || name_buf.is_null()
        || out_name_len.is_null()
    {
        return RYU_STORAGE_ERR_NULL_PTR;
    }

    let data = slice::from_raw_parts(header_ptr, header_len);
    match get_pfs0_entry(data, index) {
        Ok((entry, name)) => {
            let name_bytes = name.as_bytes();
            if name_bytes.len() > name_buf_capacity {
                return RYU_STORAGE_ERR_CAPACITY;
            }
            let name_slice = slice::from_raw_parts_mut(name_buf, name_buf_capacity);
            name_slice[..name_bytes.len()].copy_from_slice(name_bytes);
            *out_offset = entry.offset;
            *out_size = entry.size;
            *out_name_len = name_bytes.len();
            RYU_STORAGE_OK
        }
        Err(_) => RYU_STORAGE_ERR_NOT_FOUND,
    }
}

/// # Safety
/// `hdr_ptr` must be valid for reads of `hdr_len` bytes, and `out_info` must be valid for
/// writing one `RyuNsoHeaderInfo`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_nso_parse_header(
    hdr_ptr: *const u8,
    hdr_len: usize,
    out_info: *mut RyuNsoHeaderInfo,
) -> i32 {
    if hdr_ptr.is_null() || out_info.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }

    let hdr = slice::from_raw_parts(hdr_ptr, hdr_len);
    match parse_nso_header(hdr) {
        Ok(info) => {
            *out_info = info;
            RYU_STORAGE_OK
        }
        Err(code) => code,
    }
}

/// # Safety
/// `raw_ptr` must be valid for reads of `raw_len` bytes, `dst_ptr` must be valid for
/// writes of `dst_len` bytes without overlapping `raw_ptr`, and `out_info` must be valid
/// for writing one `RyuNsoHeaderInfo`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_nso_load(
    raw_ptr: *const u8,
    raw_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    out_info: *mut RyuNsoHeaderInfo,
) -> i32 {
    if raw_ptr.is_null() || dst_ptr.is_null() || out_info.is_null() {
        return RYU_STORAGE_ERR_NULL_PTR;
    }

    let raw = slice::from_raw_parts(raw_ptr, raw_len);
    let dst = slice::from_raw_parts_mut(dst_ptr, dst_len);
    match load_nso_segments(raw, dst) {
        Ok(info) => {
            *out_info = info;
            RYU_STORAGE_OK
        }
        Err(code) => code,
    }
}

/// # Safety
/// `ro_ptr` must be valid for reads of `ro_len` bytes (when `ro_len > 0`), `out_ptr` for
/// writes of `out_cap` bytes (when `out_cap > 0`), and `out_len` for writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_storage_nso_scan_ro_info(
    ro_ptr: *const u8,
    ro_len: usize,
    use_crlf: u8,
    out_ptr: *mut u8,
    out_cap: usize,
    out_len: *mut usize,
) -> i32 {
    if out_len.is_null() || (ro_len > 0 && ro_ptr.is_null()) || (out_cap > 0 && out_ptr.is_null()) {
        return RYU_STORAGE_ERR_NULL_PTR;
    }

    let ro = if ro_len == 0 {
        &[]
    } else {
        slice::from_raw_parts(ro_ptr, ro_len)
    };
    let out = if out_cap == 0 {
        &mut []
    } else {
        slice::from_raw_parts_mut(out_ptr, out_cap)
    };

    match scan_ro_section_info(ro, use_crlf != 0, out) {
        Ok(len) => {
            *out_len = len;
            RYU_STORAGE_OK
        }
        Err((code, needed)) => {
            *out_len = needed;
            code
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn version_matches_constant() {
        assert_eq!(ryu_storage_fs_version(), RYU_STORAGE_FS_VERSION);
    }

    #[test]
    fn null_pointers_are_rejected() {
        let src = [0u8; 32];
        let mut dst = [0u8; 64];
        let key = [0u8; 16];
        let ctr = [0u8; 16];
        let mut n = 0usize;
        let (mut a, mut b) = (0u32, 0u32);
        let (mut off, mut size) = (0u64, 0u64);
        let (s, d, k, c) = (src.as_ptr(), dst.as_mut_ptr(), key.as_ptr(), ctr.as_ptr());
        let (cap, np) = (dst.len(), ptr::null::<u8>());
        let nm = ptr::null_mut::<u8>();
        const E: i32 = RYU_STORAGE_ERR_NULL_PTR;
        unsafe {
            assert_eq!(ryu_storage_nca_decrypt_stream(np, d, 32, k, c), E);
            assert_eq!(ryu_storage_nca_decrypt_stream(s, nm, 32, k, c), E);
            assert_eq!(ryu_storage_nca_decrypt_stream(s, d, 32, np, c), E);
            assert_eq!(ryu_storage_nca_decrypt_stream(s, d, 32, k, np), E);
            assert_eq!(ryu_storage_nca_decrypt_ctr_offset(np, d, 32, k, c, 0), E);
            assert_eq!(ryu_storage_nca_decrypt_ctr_offset(s, nm, 32, k, c, 0), E);
            assert_eq!(ryu_storage_nca_decrypt_ctr_offset(s, d, 32, np, c, 0), E);
            assert_eq!(ryu_storage_nca_decrypt_ctr_offset(s, d, 32, k, np, 0), E);

            assert_eq!(ryu_storage_lz4_decompress_block(np, 32, d, cap, &mut n), E);
            assert_eq!(ryu_storage_lz4_decompress_block(s, 32, nm, cap, &mut n), E);
            assert_eq!(
                ryu_storage_lz4_decompress_block(s, 32, d, cap, ptr::null_mut()),
                E
            );
            assert_eq!(ryu_storage_lz4_compress_block(np, 32, d, cap, &mut n), E);
            assert_eq!(ryu_storage_lz4_compress_block(s, 32, nm, cap, &mut n), E);
            assert_eq!(
                ryu_storage_lz4_compress_block(s, 32, d, cap, ptr::null_mut()),
                E
            );
            assert_eq!(ryu_storage_zstd_decompress_block(np, 32, d, cap, &mut n), E);
            assert_eq!(ryu_storage_zstd_decompress_block(s, 32, nm, cap, &mut n), E);
            assert_eq!(
                ryu_storage_zstd_decompress_block(s, 32, d, cap, ptr::null_mut()),
                E
            );
            assert_eq!(
                ryu_storage_zstd_compress_block(np, 32, d, cap, 3, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_zstd_compress_block(s, 32, nm, cap, 3, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_zstd_compress_block(s, 32, d, cap, 3, ptr::null_mut()),
                E
            );

            assert_eq!(ryu_storage_pfs0_verify_header(np, 32, &mut a, &mut b), E);
            assert_eq!(
                ryu_storage_pfs0_verify_header(s, 32, ptr::null_mut(), &mut b),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_verify_header(s, 32, &mut a, ptr::null_mut()),
                E
            );

            assert_eq!(
                ryu_storage_pfs0_find_file(np, 32, k, 4, &mut off, &mut size),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_find_file(s, 32, np, 4, &mut off, &mut size),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_find_file(s, 32, k, 4, ptr::null_mut(), &mut size),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_find_file(s, 32, k, 4, &mut off, ptr::null_mut()),
                E
            );

            assert_eq!(
                ryu_storage_pfs0_get_entry(np, 32, 0, &mut off, &mut size, d, cap, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_get_entry(s, 32, 0, ptr::null_mut(), &mut size, d, cap, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_get_entry(s, 32, 0, &mut off, ptr::null_mut(), d, cap, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_get_entry(s, 32, 0, &mut off, &mut size, nm, cap, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_pfs0_get_entry(s, 32, 0, &mut off, &mut size, d, cap, ptr::null_mut()),
                E
            );
            assert_eq!(
                ryu_storage_deflate_decompress_block(np, 32, d, cap, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_deflate_decompress_block(s, 32, nm, cap, &mut n),
                E
            );
            assert_eq!(
                ryu_storage_deflate_decompress_block(s, 32, d, cap, ptr::null_mut()),
                E
            );
            let mut nso_info = std::mem::zeroed::<RyuNsoHeaderInfo>();
            assert_eq!(ryu_storage_nso_parse_header(np, 256, &mut nso_info), E);
            assert_eq!(ryu_storage_nso_parse_header(s, 32, ptr::null_mut()), E);
            assert_eq!(ryu_storage_nso_load(np, 256, d, cap, &mut nso_info), E);
            assert_eq!(ryu_storage_nso_load(s, 32, nm, cap, &mut nso_info), E);
            assert_eq!(ryu_storage_nso_load(s, 32, d, cap, ptr::null_mut()), E);
            assert_eq!(ryu_storage_nso_scan_ro_info(np, 1, 0, d, cap, &mut n), E);
            assert_eq!(ryu_storage_nso_scan_ro_info(s, 1, 0, nm, 1, &mut n), E);
            assert_eq!(
                ryu_storage_nso_scan_ro_info(s, 1, 0, d, cap, ptr::null_mut()),
                E
            );
        }
    }

    #[test]
    fn deflate_ffi_roundtrip_and_zero_len() {
        let payload = b"Ryurust PTC raw deflate FFI test payload!".repeat(64);
        let mut comp = libdeflater::Compressor::new(libdeflater::CompressionLvl::fastest());
        let mut compressed = vec![0u8; comp.deflate_compress_bound(payload.len())];
        let comp_len = comp.deflate_compress(&payload, &mut compressed).unwrap();

        let mut dst = vec![0u8; payload.len()];
        let mut out_len = 0usize;
        unsafe {
            assert_eq!(
                ryu_storage_deflate_decompress_block(
                    compressed.as_ptr(),
                    comp_len,
                    dst.as_mut_ptr(),
                    dst.len(),
                    &mut out_len
                ),
                RYU_STORAGE_OK
            );
            assert_eq!(out_len, payload.len());
            assert_eq!(dst, payload);

            out_len = 999;
            assert_eq!(
                ryu_storage_deflate_decompress_block(
                    compressed.as_ptr(),
                    0,
                    dst.as_mut_ptr(),
                    dst.len(),
                    &mut out_len
                ),
                RYU_STORAGE_OK
            );
            assert_eq!(out_len, 0);
        }
    }
}
