//! BC3 (DXT5) texture decompression: 8-bit interpolated alpha + BC1 RGB.

use crate::bc1::{bc23_lerp_rgb2, bc23_lerp_rgb3, convert_rgb565_to_rgb888};
#[cfg(target_arch = "x86_64")]
use crate::bc1::decode_rgb_indices_avx2;
use crate::block::store_tile;
#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::*;

#[inline(always)]
pub fn bcn_lerp_alpha_unorm(a0: u8, a1: u8, pal: &mut [u8; 8]) {
    pal[0] = a0;
    pal[1] = a1;
    let a0_32 = a0 as u32;
    let a1_32 = a1 as u32;
    if a0 > a1 {
        pal[2] = ((6 * a0_32 + a1_32) / 7) as u8;
        pal[3] = ((5 * a0_32 + 2 * a1_32) / 7) as u8;
        pal[4] = ((4 * a0_32 + 3 * a1_32) / 7) as u8;
        pal[5] = ((3 * a0_32 + 4 * a1_32) / 7) as u8;
        pal[6] = ((2 * a0_32 + 5 * a1_32) / 7) as u8;
        pal[7] = ((a0_32 + 6 * a1_32) / 7) as u8;
    } else {
        pal[2] = ((4 * a0_32 + a1_32) / 5) as u8;
        pal[3] = ((3 * a0_32 + 2 * a1_32) / 5) as u8;
        pal[4] = ((2 * a0_32 + 3 * a1_32) / 5) as u8;
        pal[5] = ((a0_32 + 4 * a1_32) / 5) as u8;
        pal[6] = 0;
        pal[7] = 0xff;
    }
}

#[inline(always)]
pub fn decode_bc3_block(input: &[u8; 16], output: &mut [u32; 16]) {
    let rgb_input: &[u8; 8] = input[8..16].try_into().unwrap();
    let c0c1 = u32::from_le_bytes(rgb_input[0..4].try_into().unwrap());
    let c0 = c0c1 & 0xffff;
    let c1 = c0c1 >> 16;

    let mut clut = [0u32; 4];
    clut[0] = convert_rgb565_to_rgb888(c0);
    clut[1] = convert_rgb565_to_rgb888(c1);
    clut[2] = bc23_lerp_rgb2(clut[0], clut[1]);
    clut[3] = bc23_lerp_rgb3(clut[0], clut[1]);

    let mut rgb_indices = u32::from_le_bytes(rgb_input[4..8].try_into().unwrap());
    let mut rgb_tile = [0u32; 16];
    for texel in rgb_tile.iter_mut() {
        *texel = clut[(rgb_indices & 3) as usize];
        rgb_indices >>= 2;
    }

    let a0 = input[0];
    let a1 = input[1];
    let mut alpha_pal = [0u8; 8];
    bcn_lerp_alpha_unorm(a0, a1, &mut alpha_pal);

    let alpha_word = u64::from_le_bytes(input[0..8].try_into().unwrap());
    let mut alpha_indices = alpha_word >> 16;
    for i in 0..16 {
        let alpha = alpha_pal[(alpha_indices & 7) as usize] as u32;
        output[i] = rgb_tile[i] | (alpha << 24);
        alpha_indices >>= 3;
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn decode_bc3_alpha_avx2(alpha_pal: &[u8; 8], alpha_word: u64, output: &mut [u32; 16]) {
    let ri = alpha_word >> 16;
    let shifts = _mm256_set_epi32(21, 18, 15, 12, 9, 6, 3, 0);
    let pal64 = u64::from_le_bytes(*alpha_pal);
    let v_clut128 = _mm_cvtsi64_si128(pal64 as i64);
    let v_clut = _mm256_slli_epi32::<24>(_mm256_cvtepu8_epi32(v_clut128));
    let idx0 = _mm256_srlv_epi32(_mm256_set1_epi32(ri as u32 as i32), shifts);
    let idx1 = _mm256_srlv_epi32(_mm256_set1_epi32((ri >> 24) as u32 as i32), shifts);
    let out0 = _mm256_loadu_si256(output.as_ptr() as *const __m256i);
    let out1 = _mm256_loadu_si256(output.as_ptr().add(8) as *const __m256i);
    _mm256_storeu_si256(
        output.as_mut_ptr() as *mut __m256i,
        _mm256_or_si256(out0, _mm256_permutevar8x32_epi32(v_clut, idx0)),
    );
    _mm256_storeu_si256(
        output.as_mut_ptr().add(8) as *mut __m256i,
        _mm256_or_si256(out1, _mm256_permutevar8x32_epi32(v_clut, idx1)),
    );
}

#[inline(always)]
pub(crate) fn decode_bc3_block_fast(input: &[u8; 16], output: &mut [u32; 16], has_avx2: bool) {
    let rgb_input: &[u8; 8] = input[8..16].try_into().unwrap();
    let c0c1 = u32::from_le_bytes(rgb_input[0..4].try_into().unwrap());
    let c0 = c0c1 & 0xffff;
    let c1 = c0c1 >> 16;

    let mut clut = [0u32; 4];
    clut[0] = convert_rgb565_to_rgb888(c0);
    clut[1] = convert_rgb565_to_rgb888(c1);
    clut[2] = bc23_lerp_rgb2(clut[0], clut[1]);
    clut[3] = bc23_lerp_rgb3(clut[0], clut[1]);

    let indices = u32::from_le_bytes(rgb_input[4..8].try_into().unwrap());
    let a0 = input[0];
    let a1 = input[1];
    let mut alpha_pal = [0u8; 8];
    bcn_lerp_alpha_unorm(a0, a1, &mut alpha_pal);
    let alpha_word = u64::from_le_bytes(input[0..8].try_into().unwrap());

    #[cfg(target_arch = "x86_64")]
    if has_avx2 {
        unsafe {
            decode_rgb_indices_avx2(&clut, indices, output);
            decode_bc3_alpha_avx2(&alpha_pal, alpha_word, output);
        }
        return;
    }
    let _ = has_avx2;
    let mut rgb_indices = indices;
    for texel in output.iter_mut() {
        *texel = clut[(rgb_indices & 3) as usize];
        rgb_indices >>= 2;
    }
    let mut alpha_indices = alpha_word >> 16;
    for texel in output.iter_mut() {
        let alpha = alpha_pal[(alpha_indices & 7) as usize] as u32;
        *texel |= alpha << 24;
        alpha_indices >>= 3;
    }
}

pub fn decode_bc3_surface(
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
        .and_then(|b| b.checked_mul(16))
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

            let block_bytes: &[u8; 16] = src[src_offset..src_offset + 16].try_into().unwrap();
            src_offset += 16;

            decode_bc3_block_fast(block_bytes, &mut tile, has_avx2);

            store_tile(dst, &tile, width, x_base, y_base, bw, bh);
        }
    }
    Ok(())
}

pub fn decode_bc3_surface_parallel(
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
            return decode_bc3_surface(src, dst, width, height);
        }
        let expected_src = blocks_x
            .checked_mul(blocks_y)
            .and_then(|b| b.checked_mul(16))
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
        let row_src_bytes = blocks_x * 16;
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
                    let block_bytes: &[u8; 16] = src_row[bx * 16..bx * 16 + 16].try_into().unwrap();
                    decode_bc3_block_fast(block_bytes, &mut tile, has_avx2);
                    store_tile(dst_band, &tile, width, x_base, 0, bw, bh);
                }
            });
        Ok(())
    }
    #[cfg(not(feature = "parallel"))]
    decode_bc3_surface(src, dst, width, height)
}
