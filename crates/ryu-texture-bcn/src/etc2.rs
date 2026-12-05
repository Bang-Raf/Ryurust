#[cfg(feature = "parallel")]
use rayon::prelude::*;

const ALPHA_MASK: u32 = 0xff00_0000;
const BLOCK_WIDTH: usize = 4;
const BLOCK_HEIGHT: usize = 4;

const ETC1_LUT: [[i32; 4]; 8] = [
    [2, 8, -2, -8],
    [5, 17, -5, -17],
    [9, 29, -9, -29],
    [13, 42, -13, -42],
    [18, 60, -18, -60],
    [24, 80, -24, -80],
    [33, 106, -33, -106],
    [47, 183, -47, -183],
];

const ETC2_LUT: [i32; 8] = [3, 6, 11, 16, 23, 32, 41, 64];

const ETC2_ALPHA_LUT: [[i32; 8]; 16] = [
    [-3, -6, -9, -15, 2, 5, 8, 14],
    [-3, -7, -10, -13, 2, 6, 9, 12],
    [-2, -5, -8, -13, 1, 4, 7, 12],
    [-2, -4, -6, -13, 1, 3, 5, 12],
    [-3, -6, -8, -12, 2, 5, 7, 11],
    [-3, -7, -9, -11, 2, 6, 8, 10],
    [-4, -7, -8, -11, 3, 6, 7, 10],
    [-3, -5, -8, -11, 2, 4, 7, 10],
    [-2, -6, -8, -10, 1, 5, 7, 9],
    [-2, -5, -8, -10, 1, 4, 7, 9],
    [-2, -4, -8, -10, 1, 3, 7, 9],
    [-2, -5, -7, -10, 1, 4, 6, 9],
    [-3, -4, -7, -10, 2, 3, 6, 9],
    [-1, -2, -3, -10, 0, 1, 2, 9],
    [-4, -6, -8, -9, 3, 5, 7, 8],
    [-3, -5, -7, -9, 2, 4, 6, 8],
];

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Etc2Error {
    InvalidDimensions,
    BufferTooSmall,
}

#[inline(always)]
fn saturate(value: i32) -> u8 {
    value.clamp(0, 255) as u8
}

#[inline(always)]
fn pack_rgb(r: u32, g: u32, b: u32) -> u32 {
    r | (g << 8) | (b << 16)
}

#[inline(always)]
fn pack_rgb_offset(r: u32, g: u32, b: u32, offset: i32) -> u32 {
    let r = u32::from(saturate((r as i32).wrapping_add(offset)));
    let g = u32::from(saturate((g as i32).wrapping_add(offset)));
    let b = u32::from(saturate((b as i32).wrapping_add(offset)));
    pack_rgb(r, g, b)
}

#[inline(always)]
fn pack4_be(r: u32, g: u32, b: u32) -> u32 {
    (r << 8) | (g << 4) | b
}

#[inline(always)]
fn unpack_rgb555_diff_endpoints(block_low: u32) -> (u32, u32, u32, u32, u32, u32) {
    let r1 = block_low & 0x0000_00f8;
    let g1 = (block_low & 0x0000_f800) >> 8;
    let b1 = (block_low & 0x00f8_0000) >> 16;

    let dr = ((block_low as i32) << 29) >> 29;
    let dg = ((block_low as i32) << 21) >> 29;
    let db = ((block_low as i32) << 13) >> 29;

    let r2 = ((r1 >> 3) as i32).wrapping_add(dr) as u32;
    let g2 = ((g1 >> 3) as i32).wrapping_add(dg) as u32;
    let b2 = ((b1 >> 3) as i32).wrapping_add(db) as u32;

    (r1, g1, b1, r2, g2, b2)
}

#[inline(always)]
fn decode_block_59t(tile: &mut [u32; 16], block_low: u32, block_high: u32, alpha_mask: u32) {
    let mut r1 = (block_low & 3) | ((block_low >> 1) & 0xc);
    let mut g1 = (block_low >> 12) & 0xf;
    let mut b1 = (block_low >> 8) & 0xf;

    let mut r2 = (block_low >> 20) & 0xf;
    let mut g2 = (block_low >> 16) & 0xf;
    let mut b2 = (block_low >> 28) & 0xf;

    r1 |= r1 << 4;
    g1 |= g1 << 4;
    b1 |= b1 << 4;

    r2 |= r2 << 4;
    g2 |= g2 << 4;
    b2 |= b2 << 4;

    let dist = ETC2_LUT[(((block_low >> 24) & 1) | ((block_low >> 25) & 6)) as usize];

    let palette = [
        pack_rgb(r1, g1, b1),
        pack_rgb_offset(r2, g2, b2, dist),
        pack_rgb(r2, g2, b2),
        pack_rgb_offset(r2, g2, b2, -dist),
    ];

    let block_high = block_high.swap_bytes();
    for y in 0..BLOCK_HEIGHT {
        for x in 0..BLOCK_WIDTH {
            let offset = y * 4 + x;
            let index = x * 4 + y;
            let palette_index =
                (((block_high >> index) & 1) | ((block_high >> (index + 15)) & 2)) as usize;
            let mut px = palette[palette_index];
            if alpha_mask != 0 {
                px = if palette_index == 2 {
                    0
                } else {
                    px | alpha_mask
                };
            }
            tile[offset] = px;
        }
    }
}

#[inline(always)]
fn decode_block_58h(tile: &mut [u32; 16], block_low: u32, block_high: u32, alpha_mask: u32) {
    let mut r1 = (block_low >> 3) & 0xf;
    let mut g1 = ((block_low << 1) & 0xe) | ((block_low >> 12) & 1);
    let mut b1 = ((block_low >> 23) & 1) | ((block_low >> 7) & 6) | ((block_low >> 8) & 8);

    let mut r2 = (block_low >> 19) & 0xf;
    let mut g2 = ((block_low >> 31) & 1) | ((block_low >> 15) & 0xe);
    let mut b2 = (block_low >> 27) & 0xf;

    let rgb1 = pack4_be(r1, g1, b1);
    let rgb2 = pack4_be(r2, g2, b2);

    r1 |= r1 << 4;
    g1 |= g1 << 4;
    b1 |= b1 << 4;

    r2 |= r2 << 4;
    g2 |= g2 << 4;
    b2 |= b2 << 4;

    let dist = ETC2_LUT
        [((u32::from(rgb1 >= rgb2)) | ((block_low >> 23) & 2) | ((block_low >> 24) & 4)) as usize];

    let palette = [
        pack_rgb_offset(r1, g1, b1, dist),
        pack_rgb_offset(r1, g1, b1, -dist),
        pack_rgb_offset(r2, g2, b2, dist),
        pack_rgb_offset(r2, g2, b2, -dist),
    ];

    let block_high = block_high.swap_bytes();
    for y in 0..BLOCK_HEIGHT {
        for x in 0..BLOCK_WIDTH {
            let offset = y * 4 + x;
            let index = x * 4 + y;
            let palette_index =
                (((block_high >> index) & 1) | ((block_high >> (index + 15)) & 2)) as usize;
            let mut px = palette[palette_index];
            if alpha_mask != 0 {
                px = if palette_index == 2 {
                    0
                } else {
                    px | alpha_mask
                };
            }
            tile[offset] = px;
        }
    }
}

#[inline(always)]
fn decode_block_57p(tile: &mut [u32; 16], block: u64) {
    let mut r0 = ((block >> 1) & 0x3f) as i32;
    let mut g0 = (((block >> 9) & 0x3f) | ((block & 1) << 6)) as i32;
    let mut b0 = (((block >> 31) & 1)
        | ((block >> 15) & 6)
        | ((block >> 16) & 0x18)
        | ((block >> 3) & 0x20)) as i32;

    let mut rh = (((block >> 24) & 1) | ((block >> 25) & 0x3e)) as i32;
    let mut gh = ((block >> 33) & 0x7f) as i32;
    let mut bh = (((block >> 43) & 0x1f) | ((block >> 27) & 0x20)) as i32;

    let mut rv = (((block >> 53) & 7) | ((block >> 37) & 0x38)) as i32;
    let mut gv = (((block >> 62) & 3) | ((block >> 46) & 0x7c)) as i32;
    let mut bv = ((block >> 56) & 0x3f) as i32;

    r0 = (r0 << 2) | (r0 >> 4);
    g0 = (g0 << 1) | (g0 >> 6);
    b0 = (b0 << 2) | (b0 >> 4);

    rh = (rh << 2) | (rh >> 4);
    gh = (gh << 1) | (gh >> 6);
    bh = (bh << 2) | (bh >> 4);

    rv = (rv << 2) | (rv >> 4);
    gv = (gv << 1) | (gv >> 6);
    bv = (bv << 2) | (bv >> 4);

    for y in 0..BLOCK_HEIGHT as i32 {
        for x in 0..BLOCK_WIDTH as i32 {
            let offset = (y as usize) * BLOCK_WIDTH + (x as usize);
            let r = u32::from(saturate(
                ((x * (rh - r0)) + (y * (rv - r0)) + (r0 * 4) + 2) >> 2,
            ));
            let g = u32::from(saturate(
                ((x * (gh - g0)) + (y * (gv - g0)) + (g0 * 4) + 2) >> 2,
            ));
            let b = u32::from(saturate(
                ((x * (bh - b0)) + (y * (bv - b0)) + (b0 * 4) + 2) >> 2,
            ));
            tile[offset] = pack_rgb(r, g, b);
        }
    }
}

#[inline(always)]
fn calculate_pixel(
    rgb: [u32; 3],
    x: usize,
    y: usize,
    block: u32,
    table: &[i32; 4],
    alpha_mask: u32,
) -> u32 {
    let [r, g, b] = rgb;
    let index = x * BLOCK_HEIGHT + y;
    let msb = block << 1;
    let table_index = if index < 8 {
        ((block >> (index + 24)) & 1) + ((msb >> (index + 8)) & 2)
    } else {
        ((block >> (index + 8)) & 1) + ((msb >> (index - 8)) & 2)
    } as usize;

    if alpha_mask != 0 {
        if table_index == 0 {
            pack_rgb(r, g, b) | alpha_mask
        } else if table_index == 2 {
            0
        } else {
            pack_rgb_offset(r, g, b, table[table_index]) | alpha_mask
        }
    } else {
        pack_rgb_offset(r, g, b, table[table_index])
    }
}

#[inline(always)]
fn decode_block_etc1(
    tile: &mut [u32; 16],
    block_low: u32,
    block_high: u32,
    rgb1: [u32; 3],
    rgb2: [u32; 3],
    alpha_mask: u32,
) {
    let table1 = &ETC1_LUT[((block_low >> 29) & 7) as usize];
    let table2 = &ETC1_LUT[((block_low >> 26) & 7) as usize];
    let flip = (block_low & 0x0100_0000) != 0;

    if !flip {
        for y in 0..BLOCK_HEIGHT {
            for x in 0..(BLOCK_WIDTH / 2) {
                tile[y * BLOCK_WIDTH + x] =
                    calculate_pixel(rgb1, x, y, block_high, table1, alpha_mask);
                tile[y * BLOCK_WIDTH + x + 2] =
                    calculate_pixel(rgb2, x + 2, y, block_high, table2, alpha_mask);
            }
        }
    } else {
        for y in 0..(BLOCK_HEIGHT / 2) {
            for x in 0..BLOCK_WIDTH {
                tile[y * BLOCK_WIDTH + x] =
                    calculate_pixel(rgb1, x, y, block_high, table1, alpha_mask);
                tile[(y + 2) * BLOCK_WIDTH + x] =
                    calculate_pixel(rgb2, x, y + 2, block_high, table2, alpha_mask);
            }
        }
    }
}

#[inline(always)]
pub fn decode_block_rgb(block: u64) -> [u32; 16] {
    let mut tile = [0u32; 16];
    let block_low = block as u32;
    let block_high = (block >> 32) as u32;

    if (block_low & 0x0200_0000) != 0 {
        let (mut r1, mut g1, mut b1, mut r2, mut g2, mut b2) =
            unpack_rgb555_diff_endpoints(block_low);

        if r2 > 31 {
            decode_block_59t(&mut tile, block_low, block_high, 0);
        } else if g2 > 31 {
            decode_block_58h(&mut tile, block_low, block_high, 0);
        } else if b2 > 31 {
            decode_block_57p(&mut tile, block);
        } else {
            r1 |= r1 >> 5;
            g1 |= g1 >> 5;
            b1 |= b1 >> 5;

            r2 = (r2 << 3) | (r2 >> 2);
            g2 = (g2 << 3) | (g2 >> 2);
            b2 = (b2 << 3) | (b2 >> 2);

            decode_block_etc1(
                &mut tile,
                block_low,
                block_high,
                [r1, g1, b1],
                [r2, g2, b2],
                0,
            );
        }
    } else {
        let mut r1 = block_low & 0x0000_00f0;
        let mut g1 = (block_low & 0x0000_f000) >> 8;
        let mut b1 = (block_low & 0x00f0_0000) >> 16;

        let mut r2 = (block_low & 0x0000_000f) << 4;
        let mut g2 = (block_low & 0x0000_0f00) >> 4;
        let mut b2 = (block_low & 0x000f_0000) >> 12;

        r1 |= r1 >> 4;
        g1 |= g1 >> 4;
        b1 |= b1 >> 4;

        r2 |= r2 >> 4;
        g2 |= g2 >> 4;
        b2 |= b2 >> 4;

        decode_block_etc1(
            &mut tile,
            block_low,
            block_high,
            [r1, g1, b1],
            [r2, g2, b2],
            0,
        );
    }

    tile
}

#[inline(always)]
pub fn decode_block_pta(block: u64) -> [u32; 16] {
    let mut tile = [0u32; 16];
    let block_low = block as u32;
    let block_high = (block >> 32) as u32;

    let (mut r1, mut g1, mut b1, mut r2, mut g2, mut b2) = unpack_rgb555_diff_endpoints(block_low);
    let fully_opaque = (block_low & 0x0200_0000) != 0;

    if fully_opaque {
        if r2 > 31 {
            decode_block_59t(&mut tile, block_low, block_high, 0);
        } else if g2 > 31 {
            decode_block_58h(&mut tile, block_low, block_high, 0);
        } else if b2 > 31 {
            decode_block_57p(&mut tile, block);
        } else {
            r1 |= r1 >> 5;
            g1 |= g1 >> 5;
            b1 |= b1 >> 5;

            r2 = (r2 << 3) | (r2 >> 2);
            g2 = (g2 << 3) | (g2 >> 2);
            b2 = (b2 << 3) | (b2 >> 2);

            decode_block_etc1(
                &mut tile,
                block_low,
                block_high,
                [r1, g1, b1],
                [r2, g2, b2],
                0,
            );
        }

        for px in &mut tile {
            *px |= ALPHA_MASK;
        }
    } else if r2 > 31 {
        decode_block_59t(&mut tile, block_low, block_high, ALPHA_MASK);
    } else if g2 > 31 {
        decode_block_58h(&mut tile, block_low, block_high, ALPHA_MASK);
    } else if b2 > 31 {
        decode_block_57p(&mut tile, block);
        for px in &mut tile {
            *px |= ALPHA_MASK;
        }
    } else {
        r1 |= r1 >> 5;
        g1 |= g1 >> 5;
        b1 |= b1 >> 5;

        r2 = (r2 << 3) | (r2 >> 2);
        g2 = (g2 << 3) | (g2 >> 2);
        b2 = (b2 << 3) | (b2 >> 2);

        decode_block_etc1(
            &mut tile,
            block_low,
            block_high,
            [r1, g1, b1],
            [r2, g2, b2],
            ALPHA_MASK,
        );
    }

    tile
}

#[derive(Clone, Copy)]
pub enum Etc2Format {
    Rgb,
    Pta,
    Rgba,
}

#[derive(Clone, Copy)]
pub struct Etc2Extent {
    pub width: usize,
    pub height: usize,
    pub depth: usize,
    pub levels: usize,
    pub layers: usize,
}

fn validate_and_calc_sizes(
    extent: Etc2Extent,
    bytes_per_block: usize,
) -> Result<(usize, usize), Etc2Error> {
    let Etc2Extent {
        width,
        height,
        depth,
        levels,
        layers,
    } = extent;
    if width == 0 || height == 0 || depth == 0 || levels == 0 || layers == 0 {
        return Err(Etc2Error::InvalidDimensions);
    }

    let mut total_blocks = 0usize;
    let mut total_pixels = 0usize;
    let mut w = width;
    let mut h = height;
    let mut d = depth;

    for _ in 0..levels {
        let w_blocks = w.div_ceil(BLOCK_WIDTH);
        let h_blocks = h.div_ceil(BLOCK_HEIGHT);
        let slice_blocks = w_blocks
            .checked_mul(h_blocks)
            .ok_or(Etc2Error::InvalidDimensions)?;
        let slices = layers.checked_mul(d).ok_or(Etc2Error::InvalidDimensions)?;
        total_blocks = total_blocks
            .checked_add(
                slice_blocks
                    .checked_mul(slices)
                    .ok_or(Etc2Error::InvalidDimensions)?,
            )
            .ok_or(Etc2Error::InvalidDimensions)?;
        total_pixels = total_pixels
            .checked_add(
                w.checked_mul(h)
                    .and_then(|wh| wh.checked_mul(slices))
                    .ok_or(Etc2Error::InvalidDimensions)?,
            )
            .ok_or(Etc2Error::InvalidDimensions)?;

        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    let req_src = total_blocks
        .checked_mul(bytes_per_block)
        .ok_or(Etc2Error::InvalidDimensions)?;
    let req_dst = total_pixels
        .checked_mul(4)
        .ok_or(Etc2Error::InvalidDimensions)?;
    Ok((req_src, req_dst))
}

#[inline(always)]
fn read_le_u64(src: &[u8], idx: usize) -> u64 {
    let off = idx * 8;
    u64::from_le_bytes(src[off..off + 8].try_into().unwrap())
}

#[inline(always)]
fn write_le_u32(dst: &mut [u8], pixel_idx: usize, val: u32) {
    let off = pixel_idx * 4;
    dst[off..off + 4].copy_from_slice(&val.to_le_bytes());
}

fn decode_row_rgb(src_row: &[u8], dst_row: &mut [u8], w_in_blocks: usize, width: usize, bh: usize) {
    for x in 0..w_in_blocks {
        let tx = x * BLOCK_WIDTH;
        let bw = (width - tx).min(BLOCK_WIDTH);
        let tile = decode_block_rgb(read_le_u64(src_row, x));
        for py in 0..bh {
            let row_base = py * width + tx;
            for px in 0..bw {
                write_le_u32(
                    dst_row,
                    row_base + px,
                    tile[py * BLOCK_WIDTH + px] | ALPHA_MASK,
                );
            }
        }
    }
}

fn decode_row_pta(src_row: &[u8], dst_row: &mut [u8], w_in_blocks: usize, width: usize, bh: usize) {
    for x in 0..w_in_blocks {
        let tx = x * BLOCK_WIDTH;
        let bw = (width - tx).min(BLOCK_WIDTH);
        let tile = decode_block_pta(read_le_u64(src_row, x));
        for py in 0..bh {
            let row_base = py * width + tx;
            for px in 0..bw {
                write_le_u32(dst_row, row_base + px, tile[py * BLOCK_WIDTH + px]);
            }
        }
    }
}

fn decode_row_rgba(
    src_row: &[u8],
    dst_row: &mut [u8],
    w_in_blocks: usize,
    width: usize,
    bh: usize,
) {
    for x in 0..w_in_blocks {
        let tx = x * BLOCK_WIDTH;
        let bw = (width - tx).min(BLOCK_WIDTH);
        let alpha_block = read_le_u64(src_row, x * 2);
        let color_block = read_le_u64(src_row, x * 2 + 1);
        let tile = decode_block_rgb(color_block);

        let alpha_base = (alpha_block & 0xff) as i32;
        let alpha_table = &ETC2_ALPHA_LUT[((alpha_block >> 8) & 0xf) as usize];
        let alpha_multiplier = ((alpha_block >> 12) & 0xf) as i32;
        let alpha_indices = alpha_block.swap_bytes();

        if alpha_multiplier != 0 {
            for py in 0..bh {
                let row_base = py * width + tx;
                for px in 0..bw {
                    let alpha_index =
                        ((alpha_indices >> (((px * BLOCK_HEIGHT + py) ^ 0xf) * 3)) & 7) as usize;
                    let a = saturate(alpha_base + alpha_table[alpha_index] * alpha_multiplier);
                    write_le_u32(
                        dst_row,
                        row_base + px,
                        tile[py * BLOCK_WIDTH + px] | (u32::from(a) << 24),
                    );
                }
            }
        } else {
            let a_mask = (alpha_base as u32) << 24;
            for py in 0..bh {
                let row_base = py * width + tx;
                for px in 0..bw {
                    write_le_u32(dst_row, row_base + px, tile[py * BLOCK_WIDTH + px] | a_mask);
                }
            }
        }
    }
}

pub fn decode_etc2_surface(
    src: &[u8],
    dst: &mut [u8],
    format: Etc2Format,
    extent: Etc2Extent,
) -> Result<(), Etc2Error> {
    let Etc2Extent {
        width,
        height,
        depth,
        levels,
        layers,
    } = extent;
    let bytes_per_block = match format {
        Etc2Format::Rgb | Etc2Format::Pta => 8,
        Etc2Format::Rgba => 16,
    };

    let (req_src, req_dst) = validate_and_calc_sizes(extent, bytes_per_block)?;
    if src.len() < req_src || dst.len() < req_dst {
        return Err(Etc2Error::BufferTooSmall);
    }

    let mut w = width;
    let mut h = height;
    let mut d = depth;
    let mut src_off = 0usize;
    let mut dst_off = 0usize;

    for _ in 0..levels {
        let w_in_blocks = w.div_ceil(BLOCK_WIDTH);
        let h_in_blocks = h.div_ceil(BLOCK_HEIGHT);
        let slice_src_bytes = w_in_blocks * h_in_blocks * bytes_per_block;
        let slice_dst_bytes = w * h * 4;
        let row_src_bytes = w_in_blocks * bytes_per_block;
        let row_dst_stride = BLOCK_HEIGHT * w * 4;

        let slices = layers * d;
        for _ in 0..slices {
            let slice_src = &src[src_off..src_off + slice_src_bytes];
            let slice_dst = &mut dst[dst_off..dst_off + slice_dst_bytes];

            #[cfg(feature = "parallel")]
            let use_parallel = w_in_blocks * h_in_blocks >= 256 && h_in_blocks >= 4;
            #[cfg(not(feature = "parallel"))]
            let use_parallel = false;

            if use_parallel {
                #[cfg(feature = "parallel")]
                slice_dst
                    .par_chunks_mut(row_dst_stride)
                    .enumerate()
                    .for_each(|(y, dst_row)| {
                        let ty = y * BLOCK_HEIGHT;
                        let bh = (h - ty).min(BLOCK_HEIGHT);
                        let src_row = &slice_src[y * row_src_bytes..(y + 1) * row_src_bytes];
                        match format {
                            Etc2Format::Rgb => decode_row_rgb(src_row, dst_row, w_in_blocks, w, bh),
                            Etc2Format::Pta => decode_row_pta(src_row, dst_row, w_in_blocks, w, bh),
                            Etc2Format::Rgba => {
                                decode_row_rgba(src_row, dst_row, w_in_blocks, w, bh)
                            }
                        }
                    });
            } else {
                for (y, dst_row) in slice_dst.chunks_mut(row_dst_stride).enumerate() {
                    let ty = y * BLOCK_HEIGHT;
                    let bh = (h - ty).min(BLOCK_HEIGHT);
                    let src_row = &slice_src[y * row_src_bytes..(y + 1) * row_src_bytes];
                    match format {
                        Etc2Format::Rgb => decode_row_rgb(src_row, dst_row, w_in_blocks, w, bh),
                        Etc2Format::Pta => decode_row_pta(src_row, dst_row, w_in_blocks, w, bh),
                        Etc2Format::Rgba => decode_row_rgba(src_row, dst_row, w_in_blocks, w, bh),
                    }
                }
            }

            src_off += slice_src_bytes;
            dst_off += slice_dst_bytes;
        }

        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    Ok(())
}
