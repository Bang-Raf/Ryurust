use crate::bc7_transcode::{bc7_enc::Bc7Extent, query_bc7_size, transcode_astc_to_bc7};
use crate::decoder::{decode_astc_to_rgba8, decompress_block, query_decompressed_size};

pub const RYU_TEXTURE_ASTC_VERSION: u32 = 0x0001_0000;

#[no_mangle]
pub extern "C" fn ryu_texture_astc_version() -> u32 {
    RYU_TEXTURE_ASTC_VERSION
}

#[no_mangle]
pub extern "C" fn ryu_astc_query_decompressed_size(
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> usize {
    if width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 {
        return 0;
    }
    query_decompressed_size(
        width as usize,
        height as usize,
        depth as usize,
        levels as usize,
        layers as usize,
    )
}

/// Decodes one block. Returns `0` on success, `1` for an illegal or unsupported block
/// (the texels are then zero, as in C#), `-1` for null pointers or bad block sizes.
/// Block sizes above 12x12 are rejected with `-1`, as C# rejects them with an exception.
///
/// # Safety
/// `input_16_bytes` must be valid for reads of 16 bytes and `output_rgba8` valid for
/// writes of `block_width * block_height` `u32`s; the two must not overlap.
#[no_mangle]
pub unsafe extern "C" fn ryu_astc_decompress_block(
    input_16_bytes: *const u8,
    output_rgba8: *mut u32,
    block_width: i32,
    block_height: i32,
) -> i32 {
    if input_16_bytes.is_null()
        || output_rgba8.is_null()
        || !(1..=12).contains(&block_width)
        || !(1..=12).contains(&block_height)
    {
        return -1;
    }

    let input_bytes: &[u8; 16] = &*(input_16_bytes as *const [u8; 16]);
    let out_slice =
        std::slice::from_raw_parts_mut(output_rgba8, (block_width * block_height) as usize);

    if decompress_block(
        input_bytes,
        out_slice,
        block_width as usize,
        block_height as usize,
    ) {
        0
    } else {
        1
    }
}

/// Decodes a whole ASTC texture to RGBA8 (see [`decode_astc_to_rgba8`]).
///
/// Returns:
/// * `0`: every block decoded (C# `TryDecodeToRgba8` returns `true`).
/// * `1`: the output was fully written but at least one block was illegal or
///   unsupported and was written as zeros (C# returns `false`); also returned,
///   with nothing written, when `input_len` / `output_len` are too small for the texture.
/// * `-1`: a null pointer. `-2`: a non-positive dimension, level or layer count.
///
/// # Safety
/// `input_ptr` must be valid for reads of `input_len` bytes and `output_ptr` valid for
/// writes of `output_len` bytes; the two buffers must not overlap.
#[no_mangle]
pub unsafe extern "C" fn ryu_astc_decode_to_rgba8(
    input_ptr: *const u8,
    input_len: usize,
    output_ptr: *mut u8,
    output_len: usize,
    block_width: i32,
    block_height: i32,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    if input_ptr.is_null() || output_ptr.is_null() {
        return -1;
    }
    if block_width <= 0
        || block_height <= 0
        || width <= 0
        || height <= 0
        || depth <= 0
        || levels <= 0
        || layers <= 0
    {
        return -2;
    }

    let in_slice = std::slice::from_raw_parts(input_ptr, input_len);
    let out_slice = std::slice::from_raw_parts_mut(output_ptr, output_len);

    let ok = decode_astc_to_rgba8(
        in_slice,
        out_slice,
        block_width as usize,
        block_height as usize,
        width as usize,
        height as usize,
        depth as usize,
        levels as usize,
        layers as usize,
    );

    if ok {
        0
    } else {
        1
    }
}

/// Parallel version of [`ryu_astc_decode_to_rgba8`]; same arguments and return codes.
///
/// # Safety
/// Same requirements as [`ryu_astc_decode_to_rgba8`].
#[no_mangle]
pub unsafe extern "C" fn ryu_astc_decode_to_rgba8_parallel(
    input_ptr: *const u8,
    input_len: usize,
    output_ptr: *mut u8,
    output_len: usize,
    block_width: i32,
    block_height: i32,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    if input_ptr.is_null() || output_ptr.is_null() {
        return -1;
    }
    if block_width <= 0
        || block_height <= 0
        || width <= 0
        || height <= 0
        || depth <= 0
        || levels <= 0
        || layers <= 0
    {
        return -2;
    }

    let in_slice = std::slice::from_raw_parts(input_ptr, input_len);
    let out_slice = std::slice::from_raw_parts_mut(output_ptr, output_len);

    #[cfg(feature = "parallel")]
    let ok = crate::decoder::decode_astc_to_rgba8_parallel(
        in_slice,
        out_slice,
        block_width as usize,
        block_height as usize,
        width as usize,
        height as usize,
        depth as usize,
        levels as usize,
        layers as usize,
    );

    #[cfg(not(feature = "parallel"))]
    let ok = decode_astc_to_rgba8(
        in_slice,
        out_slice,
        block_width as usize,
        block_height as usize,
        width as usize,
        height as usize,
        depth as usize,
        levels as usize,
        layers as usize,
    );

    if ok {
        0
    } else {
        1
    }
}

#[no_mangle]
pub extern "C" fn ryu_astc_query_bc7_size(
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> usize {
    if width <= 0 || height <= 0 || depth <= 0 || levels <= 0 || layers <= 0 {
        return 0;
    }
    query_bc7_size(
        width as usize,
        height as usize,
        depth as usize,
        levels as usize,
        layers as usize,
    )
    .unwrap_or(0)
}

/// Fused ASTC decode + BC7 recompression without intermediate full-image RGBA8 buffers.
///
/// Returns `0` when all blocks valid, `1` when invalid ASTC blocks were encountered (or short input/output),
/// `-1` on null pointers, and `-2` on invalid dimensions.
///
/// # Safety
/// `input_ptr` (`input_len`) and `output_ptr` (`output_len`) must be non-null and non-overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_astc_transcode_bc7(
    input_ptr: *const u8,
    input_len: usize,
    output_ptr: *mut u8,
    output_len: usize,
    block_width: i32,
    block_height: i32,
    width: i32,
    height: i32,
    depth: i32,
    levels: i32,
    layers: i32,
) -> i32 {
    if input_ptr.is_null() || output_ptr.is_null() {
        return -1;
    }
    if block_width <= 0
        || block_height <= 0
        || width <= 0
        || height <= 0
        || depth <= 0
        || levels <= 0
        || layers <= 0
    {
        return -2;
    }

    let in_slice = std::slice::from_raw_parts(input_ptr, input_len);
    let out_slice = std::slice::from_raw_parts_mut(output_ptr, output_len);
    let extent = Bc7Extent {
        width: width as usize,
        height: height as usize,
        depth: depth as usize,
        levels: levels as usize,
        layers: layers as usize,
    };

    match transcode_astc_to_bc7(
        in_slice,
        out_slice,
        block_width as usize,
        block_height as usize,
        extent,
    ) {
        Some(true) => 0,
        Some(false) | None => 1,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn version_export_returns_constant() {
        assert_eq!(ryu_texture_astc_version(), RYU_TEXTURE_ASTC_VERSION);
    }

    #[test]
    fn null_pointers_and_bad_block_sizes_are_rejected() {
        let input = [0u8; 16];
        let mut out = [0u32; 16 * 16];
        let mut bytes = [0u8; 64];
        // SAFETY: every non-null pointer points at a live buffer large enough for the call.
        unsafe {
            assert_eq!(
                ryu_astc_decompress_block(ptr::null(), out.as_mut_ptr(), 4, 4),
                -1
            );
            assert_eq!(
                ryu_astc_decompress_block(input.as_ptr(), ptr::null_mut(), 4, 4),
                -1
            );
            assert_eq!(
                ryu_astc_decompress_block(input.as_ptr(), out.as_mut_ptr(), 13, 4),
                -1
            );
            assert_eq!(
                ryu_astc_decompress_block(input.as_ptr(), out.as_mut_ptr(), 4, 16),
                -1
            );
            for f in [ryu_astc_decode_to_rgba8, ryu_astc_decode_to_rgba8_parallel] {
                assert_eq!(
                    f(ptr::null(), 16, bytes.as_mut_ptr(), 64, 4, 4, 4, 4, 1, 1, 1),
                    -1
                );
                assert_eq!(
                    f(input.as_ptr(), 16, ptr::null_mut(), 64, 4, 4, 4, 4, 1, 1, 1),
                    -1
                );
                // A 16x16 footprint is not ASTC; it must fail, not overrun the texel scratch.
                let mut big = vec![0u8; 16 * 16 * 4];
                let len = big.len();
                assert_eq!(
                    f(
                        input.as_ptr(),
                        16,
                        big.as_mut_ptr(),
                        len,
                        16,
                        16,
                        16,
                        16,
                        1,
                        1,
                        1
                    ),
                    1
                );
            }
        }
    }

    #[test]
    fn fused_astc_to_bc7_aligned_and_unaligned_work() {
        // Test both 8x8 aligned (32x32) and 5x5 unaligned odd edge (17x13, 2 mips) void-extent ASTC blocks.
        let void_block = [
            0xFC, 0xFD, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60,
            0xFF, 0xFF,
        ];
        unsafe {
            assert_eq!(
                ryu_astc_transcode_bc7(ptr::null(), 16, ptr::null_mut(), 16, 8, 8, 8, 8, 1, 1, 1),
                -1
            );

            // Aligned 8x8 -> 32x32 (16 ASTC blocks -> 64 BC7 blocks)
            let astc_8x8: Vec<u8> = void_block.iter().cycle().take(16 * 16).copied().collect();
            let bc7_len_8x8 = ryu_astc_query_bc7_size(32, 32, 1, 1, 1);
            assert_eq!(bc7_len_8x8, 64 * 16);
            let mut out_8x8 = vec![0u8; bc7_len_8x8];
            assert_eq!(
                ryu_astc_transcode_bc7(
                    astc_8x8.as_ptr(),
                    astc_8x8.len(),
                    out_8x8.as_mut_ptr(),
                    out_8x8.len(),
                    8,
                    8,
                    32,
                    32,
                    1,
                    1,
                    1,
                ),
                0
            );
            assert!(out_8x8.iter().any(|&b| b != 0));

            // Unaligned 5x5 -> 17x13, 2 mips (level 0: 4x3=12 blocks, level 1 (8x6): 2x2=4 blocks -> 16 ASTC blocks)
            let astc_5x5: Vec<u8> = void_block.iter().cycle().take(16 * 16).copied().collect();
            let bc7_len_5x5 = ryu_astc_query_bc7_size(17, 13, 1, 2, 1);
            let mut out_5x5 = vec![0u8; bc7_len_5x5];
            assert_eq!(
                ryu_astc_transcode_bc7(
                    astc_5x5.as_ptr(),
                    astc_5x5.len(),
                    out_5x5.as_mut_ptr(),
                    out_5x5.len(),
                    5,
                    5,
                    17,
                    13,
                    1,
                    2,
                    1,
                ),
                0
            );
            assert!(out_5x5.iter().any(|&b| b != 0));
        }
    }
}
