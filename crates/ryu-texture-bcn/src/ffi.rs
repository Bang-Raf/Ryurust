//! C-ABI FFI exports for .NET 9 P/Invoke interop.

use crate::bc1::{decode_bc1_surface, decode_bc1_surface_parallel};
use crate::bc2::{decode_bc2_surface, decode_bc2_surface_parallel};
use crate::bc3::{decode_bc3_surface, decode_bc3_surface_parallel};
use crate::bc4::{decode_bc4_surface, decode_bc4_surface_stride};
use crate::bc5::{decode_bc5_surface, decode_bc5_surface_stride};
use crate::bc6h::{decode_bc6h_surface, decode_bc6h_surface_compat, decode_bc6h_surface_parallel};
use crate::bc7::{decode_bc7_surface, decode_bc7_surface_parallel};
use crate::bc7_enc::{encode_bc7_surface, Bc7EncError, Bc7Extent};
use crate::etc2::{decode_etc2_surface, Etc2Error, Etc2Extent, Etc2Format};
use crate::surface::{decode_bcn_surface_multi, RyuBcnSurfaceDesc};

pub const RYU_BCN_SUCCESS: i32 = 0;
pub const RYU_BCN_ERR_NULL_PTR: i32 = -1;
pub const RYU_BCN_ERR_BUFFER_TOO_SMALL: i32 = -2;
pub const RYU_BCN_ERR_INVALID_DIM: i32 = -3;

pub const RYU_TEXTURE_BCN_VERSION: u32 = 0x0001_0000; // 1.0.0

#[no_mangle]
pub extern "C" fn ryu_texture_bcn_version() -> u32 {
    RYU_TEXTURE_BCN_VERSION
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc1(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc1_surface(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc2(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc2_surface(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc3(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc3_surface(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc4(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc4_surface(src, dst, width, height, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc5(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc5_surface(src, dst, width, height, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc6h(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc6h_surface(src, dst, width, height, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` must be valid for reads of `src_len` bytes and `dst_ptr` for writes of `dst_len`
/// bytes, without overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc7(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc7_surface(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc4`, with explicit `stride` in bytes.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc4_stride(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    stride: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc4_surface_stride(src, dst, width, height, stride, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc5`, with explicit `stride_pixels` in texels.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc5_stride(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    stride_pixels: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc5_surface_stride(src, dst, width, height, stride_pixels, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc1`.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc1_parallel(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc1_surface_parallel(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc2`.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc2_parallel(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc2_surface_parallel(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc3`.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc3_parallel(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc3_surface_parallel(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc6h`.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc6h_parallel(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc6h_surface_parallel(src, dst, width, height, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc6h`; matches C# `BC6Decoder` on partial edge blocks.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc6h_compat(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
    signed: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc6h_surface_compat(src, dst, width, height, signed != 0) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// Same pointer validity requirements as `ryu_texture_decode_bc7`.
#[no_mangle]
pub unsafe extern "C" fn ryu_texture_decode_bc7_parallel(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: usize,
    height: usize,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    match decode_bc7_surface_parallel(src, dst, width, height) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

unsafe fn decode_etc2_ffi(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    format: Etc2Format,
    extent: (i32, i32, i32, i32, i32),
) -> i32 {
    let (width, height, depth, levels, layers) = extent;
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    if width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 {
        return RYU_BCN_ERR_INVALID_DIM;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    let ext = Etc2Extent {
        width: width as usize,
        height: height as usize,
        depth: depth as usize,
        levels: levels as usize,
        layers: layers as usize,
    };
    match decode_etc2_surface(src, dst, format, ext) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(Etc2Error::InvalidDimensions) => RYU_BCN_ERR_INVALID_DIM,
        Err(Etc2Error::BufferTooSmall) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// # Safety
/// `src_ptr` and `dst_ptr` must be non-null, non-overlapping slices of their declared byte lengths.
#[no_mangle]
pub unsafe extern "C" fn ryu_bcn_decode_etc2_rgb(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    decode_etc2_ffi(
        src_ptr,
        src_len,
        dst_ptr,
        dst_len,
        Etc2Format::Rgb,
        (width, height, depth, levels, layers),
    )
}

/// # Safety
/// `src_ptr` and `dst_ptr` must be non-null, non-overlapping slices of their declared byte lengths.
#[no_mangle]
pub unsafe extern "C" fn ryu_bcn_decode_etc2_pta(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    decode_etc2_ffi(
        src_ptr,
        src_len,
        dst_ptr,
        dst_len,
        Etc2Format::Pta,
        (width, height, depth, levels, layers),
    )
}

/// # Safety
/// `src_ptr` and `dst_ptr` must be non-null, non-overlapping slices of their declared byte lengths.
#[no_mangle]
pub unsafe extern "C" fn ryu_bcn_decode_etc2_rgba(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    decode_etc2_ffi(
        src_ptr,
        src_len,
        dst_ptr,
        dst_len,
        Etc2Format::Rgba,
        (width, height, depth, levels, layers),
    )
}

/// # Safety
/// `src_ptr` (`src_len`) and `dst_ptr` (`dst_len`) must be non-null and non-overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_bcn_encode_bc7(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    if width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 {
        return RYU_BCN_ERR_INVALID_DIM;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    let extent = Bc7Extent {
        width: width as usize,
        height: height as usize,
        depth: depth as usize,
        levels: levels as usize,
        layers: layers as usize,
    };
    match encode_bc7_surface(src, dst, extent) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(Bc7EncError::InvalidDimensions) => RYU_BCN_ERR_INVALID_DIM,
        Err(Bc7EncError::BufferTooSmall) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

/// Decodes an entire multi-mip/multi-layer/3D BC1-BC7 surface in a single pass.
///
/// # Safety
/// `src_ptr` (`src_len`), `dst_ptr` (`dst_len`), and `desc` must be non-null and valid,
/// with `src_ptr` and `dst_ptr` non-overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_bcn_decode_surface(
    src_ptr: *const u8,
    src_len: usize,
    dst_ptr: *mut u8,
    dst_len: usize,
    desc: *const RyuBcnSurfaceDesc,
) -> i32 {
    if src_ptr.is_null() || dst_ptr.is_null() || desc.is_null() {
        return RYU_BCN_ERR_NULL_PTR;
    }
    let src = std::slice::from_raw_parts(src_ptr, src_len);
    let dst = std::slice::from_raw_parts_mut(dst_ptr, dst_len);
    let d = *desc;
    match decode_bcn_surface_multi(src, dst, &d) {
        Ok(()) => RYU_BCN_SUCCESS,
        Err(_) => RYU_BCN_ERR_BUFFER_TOO_SMALL,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::{null, null_mut};

    #[test]
    fn version_export_returns_constant() {
        assert_eq!(ryu_texture_bcn_version(), RYU_TEXTURE_BCN_VERSION);
        assert_eq!(RYU_TEXTURE_BCN_VERSION, 0x0001_0000);
    }

    #[test]
    fn null_pointers_are_rejected() {
        const E: i32 = RYU_BCN_ERR_NULL_PTR;
        // SAFETY: every call passes null for both pointers, which each function rejects
        // before touching memory.
        unsafe {
            assert_eq!(ryu_texture_decode_bc1(null(), 8, null_mut(), 64, 4, 4), E);
            assert_eq!(ryu_texture_decode_bc2(null(), 16, null_mut(), 64, 4, 4), E);
            assert_eq!(ryu_texture_decode_bc3(null(), 16, null_mut(), 64, 4, 4), E);
            assert_eq!(
                ryu_texture_decode_bc4(null(), 8, null_mut(), 16, 4, 4, 0),
                E
            );
            assert_eq!(
                ryu_texture_decode_bc5(null(), 16, null_mut(), 32, 4, 4, 0),
                E
            );
            assert_eq!(
                ryu_texture_decode_bc6h(null(), 16, null_mut(), 128, 4, 4, 0),
                E
            );
            assert_eq!(ryu_texture_decode_bc7(null(), 16, null_mut(), 64, 4, 4), E);
        }
    }

    #[test]
    fn single_null_pointer_is_rejected() {
        let src = [0u8; 8];
        let mut dst = [0u8; 64];
        // SAFETY: the non-null pointer in each call is valid for the length passed with it.
        unsafe {
            assert_eq!(
                ryu_texture_decode_bc1(src.as_ptr(), 8, null_mut(), 64, 4, 4),
                RYU_BCN_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_texture_decode_bc1(null(), 8, dst.as_mut_ptr(), 64, 4, 4),
                RYU_BCN_ERR_NULL_PTR
            );
        }
    }

    #[test]
    fn etc2_all_modes_and_partial_tile_edges() {
        unsafe {
            assert_eq!(
                ryu_bcn_decode_etc2_rgb(null(), 8, null_mut(), 64, 4, 4, 1, 1, 1),
                RYU_BCN_ERR_NULL_PTR
            );

            // 5x5 texture -> 2x2 = 4 blocks (partial right/bottom edge) across 2 mip levels (5x5 -> 2x2).
            // Cover diff=0 (individual 444), diff=1 + r2>31 (59T), diff=1 + g2>31 (58H), diff=1 + b2>31 (57P), diff=1 valid (ETC1).
            let blocks = [
                0x1234_5678_0012_3456u64, // individual (bit 25 = 0)
                0xAAAA_BBBB_0200_00FCu64, // diff=1, r1=31, dr=-3 -> check overflow/underflow or r1=0,dr=-1 (bits 0..2=7 -> -1 -> r2=u32::MAX > 31 -> 59T)
                0x1122_3344_0200_0700u64, // g1=0, dg=-1 -> 58H
                0x5566_7788_0207_0000u64, // b1=0, db=-1 -> 57P
                0x99AA_BBCC_0200_0000u64, // mip 1 (2x2)
            ];
            let src: Vec<u8> = blocks.iter().flat_map(|b| b.to_le_bytes()).collect();
            let mut dst = vec![0u8; (5 * 5 + 2 * 2) * 4];
            assert_eq!(
                ryu_bcn_decode_etc2_rgb(
                    src.as_ptr(),
                    src.len(),
                    dst.as_mut_ptr(),
                    dst.len(),
                    5,
                    5,
                    1,
                    2,
                    1
                ),
                RYU_BCN_SUCCESS
            );
            // RGB must set alpha=255 on every pixel.
            assert!(dst.as_chunks::<4>().0.iter().all(|px| px[3] == 255));

            assert_eq!(
                ryu_bcn_decode_etc2_pta(
                    src.as_ptr(),
                    src.len(),
                    dst.as_mut_ptr(),
                    dst.len(),
                    5,
                    5,
                    1,
                    2,
                    1
                ),
                RYU_BCN_SUCCESS
            );

            // RGBA: 5 blocks * 16B = 80B
            let rgba_src: Vec<u8> = blocks
                .iter()
                .flat_map(|b| {
                    let alpha = 0x1234_5678_9ABC_2080u64; // base=0x80, mul=2
                    alpha.to_le_bytes().into_iter().chain(b.to_le_bytes())
                })
                .collect();
            assert_eq!(
                ryu_bcn_decode_etc2_rgba(
                    rgba_src.as_ptr(),
                    rgba_src.len(),
                    dst.as_mut_ptr(),
                    dst.len(),
                    5,
                    5,
                    1,
                    2,
                    1
                ),
                RYU_BCN_SUCCESS
            );
        }
    }

    #[test]
    fn bc7_encode_decode_psnr_and_opaque_alpha() {
        const W: usize = 64;
        const H: usize = 64;
        let mut rgba = vec![0u8; W * H * 4];
        for y in 0..H {
            for x in 0..W {
                let p = (y * W + x) * 4;
                rgba[p] = ((x * 4) & 0xff) as u8;
                rgba[p + 1] = ((y * 4) & 0xff) as u8;
                rgba[p + 2] = (((x + y) * 2) & 0xff) as u8;
                rgba[p + 3] = 255;
            }
        }
        let mut encoded = vec![0u8; (W / 4) * (H / 4) * 16];
        let mut decoded = vec![0u8; W * H * 4];
        unsafe {
            assert_eq!(
                ryu_bcn_encode_bc7(
                    rgba.as_ptr(),
                    rgba.len(),
                    encoded.as_mut_ptr(),
                    encoded.len(),
                    W as i32,
                    H as i32,
                    1,
                    1,
                    1,
                ),
                RYU_BCN_SUCCESS
            );
            assert_eq!(
                ryu_texture_decode_bc7_parallel(
                    encoded.as_ptr(),
                    encoded.len(),
                    decoded.as_mut_ptr(),
                    decoded.len(),
                    W,
                    H,
                ),
                RYU_BCN_SUCCESS
            );
        }

        assert!(decoded.as_chunks::<4>().0.iter().all(|px| px[3] == 255));
        let mse: f64 = rgba
            .iter()
            .zip(decoded.iter())
            .map(|(&a, &b)| {
                let d = f64::from(a) - f64::from(b);
                d * d
            })
            .sum::<f64>()
            / (rgba.len() as f64);
        let psnr = 10.0 * (255.0f64 * 255.0 / mse.max(1e-9)).log10();
        assert!(psnr > 34.0, "BC7 PSNR too low: {psnr:.2} dB");
    }
}
