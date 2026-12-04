//! BC1 (DXT1) texture decompression.

use crate::block::store_tile;
#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::*;

#[inline(always)]
pub fn convert_rgb565_to_rgb888(value: u32) -> u32 {
    let mut b = (value & 0x1f) << 19;
    let mut g = (value << 5) & 0xfc00;
    let mut r = (value >> 8) & 0xf8;

    b |= b >> 5;
    g |= g >> 6;
    r |= r >> 5;

    r | (g & 0xff00) | (b & 0xff0000)
}

#[inline(always)]
pub fn bc23_lerp_rgb2(color0: u32, color1: u32) -> u32 {
    let r0 = color0 & 0xff;
    let g0 = (color0 >> 8) & 0xff;
    let b0 = (color0 >> 16) & 0xff;

    let r1 = color1 & 0xff;
    let g1 = (color1 >> 8) & 0xff;
    let b1 = (color1 >> 16) & 0xff;

    let mix_r = (2 * r0 + r1) / 3;
    let mix_g = (2 * g0 + g1) / 3;
    let mix_b = (2 * b0 + b1) / 3;

    mix_r | (mix_g << 8) | (mix_b << 16)
}

#[inline(always)]
pub fn bc23_lerp_rgb3(color0: u32, color1: u32) -> u32 {
    let r0 = color0 & 0xff;
    let g0 = (color0 >> 8) & 0xff;
    let b0 = (color0 >> 16) & 0xff;

    let r1 = color1 & 0xff;
    let g1 = (color1 >> 8) & 0xff;
    let b1 = (color1 >> 16) & 0xff;

    let mix_r = (2 * r1 + r0) / 3;
    let mix_g = (2 * g1 + g0) / 3;
    let mix_b = (2 * b1 + b0) / 3;

    mix_r | (mix_g << 8) | (mix_b << 16)
}

#[inline(always)]
fn bc1_lerp_rgb2(color0: u32, color1: u32, c0: u32, c1: u32) -> u32 {
    if c0 > c1 {
        bc23_lerp_rgb2(color0, color1) | 0xff000000
    } else {
        let carry = color0 & color1;
        let add_halve = ((color0 ^ color1) >> 1) & 0x7f7f7f;
        (add_halve + carry) | 0xff000000
    }
}

#[inline(always)]
fn bc1_lerp_rgb3(color0: u32, color1: u32, c0: u32, c1: u32) -> u32 {
    if c0 > c1 {
        bc23_lerp_rgb3(color0, color1) | 0xff000000
    } else {
        0
    }
}

#[inline(always)]
pub fn decode_bc1_block(input: &[u8; 8], output: &mut [u32; 16]) {
    let c0c1 = u32::from_le_bytes(input[0..4].try_into().unwrap());
    let c0 = c0c1 & 0xffff;
    let c1 = c0c1 >> 16;

    let mut clut = [0u32; 4];
    clut[0] = convert_rgb565_to_rgb888(c0) | 0xff000000;
    clut[1] = convert_rgb565_to_rgb888(c1) | 0xff000000;
    clut[2] = bc1_lerp_rgb2(clut[0], clut[1], c0, c1);
    clut[3] = bc1_lerp_rgb3(clut[0], clut[1], c0, c1);

    let mut indices = u32::from_le_bytes(input[4..8].try_into().unwrap());
    for out in output.iter_mut() {
        *out = clut[(indices & 3) as usize];
        indices >>= 2;
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
#[inline]
pub(crate) unsafe fn decode_rgb_indices_avx2(
    clut: &[u32; 4],
    indices_u32: u32,
    output: &mut [u32; 16],
) {
    let v_clut = _mm256_castsi128_si256(_mm_loadu_si128(clut.as_ptr() as *const __m128i));
    let shifts0 = _mm256_set_epi32(14, 12, 10, 8, 6, 4, 2, 0);
    let shifts1 = _mm256_set_epi32(30, 28, 26, 24, 22, 20, 18, 16);
    let masks = _mm256_set1_epi32(3);
    let v_idx = _mm256_set1_epi32(indices_u32 as i32);
    let idx0 = _mm256_and_si256(_mm256_srlv_epi32(v_idx, shifts0), masks);
    let idx1 = _mm256_and_si256(_mm256_srlv_epi32(v_idx, shifts1), masks);
    let out0 = _mm256_permutevar8x32_epi32(v_clut, idx0);
    let out1 = _mm256_permutevar8x32_epi32(v_clut, idx1);
    _mm256_storeu_si256(output.as_mut_ptr() as *mut __m256i, out0);
    _mm256_storeu_si256(output.as_mut_ptr().add(8) as *mut __m256i, out1);
}

#[inline(always)]
pub(crate) fn decode_bc1_block_fast(input: &[u8; 8], output: &mut [u32; 16], has_avx2: bool) {
    let c0c1 = u32::from_le_bytes(input[0..4].try_into().unwrap());
    let c0 = c0c1 & 0xffff;
    let c1 = c0c1 >> 16;

    let mut clut = [0u32; 4];
    clut[0] = convert_rgb565_to_rgb888(c0) | 0xff000000;
    clut[1] = convert_rgb565_to_rgb888(c1) | 0xff000000;
    clut[2] = bc1_lerp_rgb2(clut[0], clut[1], c0, c1);
    clut[3] = bc1_lerp_rgb3(clut[0], clut[1], c0, c1);

    let indices = u32::from_le_bytes(input[4..8].try_into().unwrap());
    #[cfg(target_arch = "x86_64")]
    if has_avx2 {
        unsafe {
            decode_rgb_indices_avx2(&clut, indices, output);
        }
        return;
    }
    let _ = has_avx2;
    let mut idx = indices;
    for out in output.iter_mut() {
        *out = clut[(idx & 3) as usize];
        idx >>= 2;
    }
}

pub fn decode_bc1_surface(
    src: &[u8],
    dst: &mut [u8],
    width: usize,
    height: usize,
) -> Result<(), &'static str> {
    if width == 0 || height == 0 {
        return Ok(());
    }
    let blocks_x = width.div_ceil(4);
    let blocks_y = height.div_ceil(4);
    let expected_src = blocks_x
        .checked_mul(blocks_y)
        .and_then(|b| b.checked_mul(8))
        .ok_or("Dimension overflow")?;
    let expected_dst = width
        .checked_mul(height)
        .and_then(|p| p.checked_mul(4))
        .ok_or("Dimension overflow")?;
    if src.len() < expected_src {
        return Err("Source buffer too small");
    }
    if dst.len() < expected_dst {
        return Err("Destination buffer too small");
    }

    #[cfg(target_arch = "x86_64")]
    let has_avx2 = is_x86_feature_detected!("avx2");
    #[cfg(not(target_arch = "x86_64"))]
    let has_avx2 = false;

    let mut tile = [0u32; 16];

    let mut src_offset = 0;
    for by in 0..blocks_y {
        let y_base = by * 4;
        let bh = (height - y_base).min(4);
        for bx in 0..blocks_x {
            let x_base = bx * 4;
            let bw = (width - x_base).min(4);

            let block_bytes: &[u8; 8] = src[src_offset..src_offset + 8].try_into().unwrap();
            src_offset += 8;

            decode_bc1_block_fast(block_bytes, &mut tile, has_avx2);

            store_tile(dst, &tile, width, x_base, y_base, bw, bh);
        }
    }
    Ok(())
}

pub fn decode_bc1_surface_parallel(
    src: &[u8],
    dst: &mut [u8],
    width: usize,
    height: usize,
) -> Result<(), &'static str> {
    #[cfg(feature = "parallel")]
    {
        if width == 0 || height == 0 {
            return Ok(());
        }
        let blocks_x = width.div_ceil(4);
        let blocks_y = height.div_ceil(4);
        if blocks_x * blocks_y < 4096 {
            return decode_bc1_surface(src, dst, width, height);
        }
        let expected_src = blocks_x
            .checked_mul(blocks_y)
            .and_then(|b| b.checked_mul(8))
            .ok_or("Dimension overflow")?;
        let expected_dst = width
            .checked_mul(height)
            .and_then(|p| p.checked_mul(4))
            .ok_or("Dimension overflow")?;
        if src.len() < expected_src {
            return Err("Source buffer too small");
        }
        if dst.len() < expected_dst {
            return Err("Destination buffer too small");
        }
        #[cfg(target_arch = "x86_64")]
        let has_avx2 = is_x86_feature_detected!("avx2");
        #[cfg(not(target_arch = "x86_64"))]
        let has_avx2 = false;

        use rayon::prelude::*;
        let row_src_bytes = blocks_x * 8;
        let row_dst_bytes = width * 4 * 4;
        dst[..expected_dst]
            .par_chunks_mut(row_dst_bytes)
            .enumerate()
            .for_each(|(by, dst_band)| {
                let y_base = by * 4;
                let bh = (height - y_base).min(4);
                let src_row = &src[by * row_src_bytes..(by + 1) * row_src_bytes];
                let mut tile = [0u32; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (width - x_base).min(4);
                    let block_bytes: &[u8; 8] = src_row[bx * 8..bx * 8 + 8].try_into().unwrap();
                    decode_bc1_block_fast(block_bytes, &mut tile, has_avx2);
                    store_tile(dst_band, &tile, width, x_base, 0, bw, bh);
                }
            });
        Ok(())
    }
    #[cfg(not(feature = "parallel"))]
    decode_bc1_surface(src, dst, width, height)
}
