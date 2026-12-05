#[allow(dead_code)]
#[path = "../../ryu-texture-bcn/src/bc7_enc.rs"]
pub mod bc7_enc;

use crate::decoder::decompress_block;
use bc7_enc::{encode_bc7_tile_fast_with_isa, query_bc7_encoded_size, Bc7Extent, Bc7Isa};
#[cfg(feature = "parallel")]
use rayon::prelude::*;
use std::sync::atomic::{AtomicBool, Ordering};

pub fn query_bc7_size(
    width: usize,
    height: usize,
    depth: usize,
    levels: usize,
    layers: usize,
) -> Option<usize> {
    query_bc7_encoded_size(Bc7Extent {
        width,
        height,
        depth,
        levels,
        layers,
    })
}

enum StripKind<'a> {
    Aligned {
        src_row: &'a [u8],
        dst_strip: &'a mut [u8],
        ay: usize,
        rows_in_strip: usize,
        astc_bx: usize,
        bc7_bx: usize,
        img_w: usize,
        img_h: usize,
        bw: usize,
        bh: usize,
    },
    Unaligned {
        src_slice: &'a [u8],
        dst_row: &'a mut [u8],
        by: usize,
        astc_bx: usize,
        bc7_bx: usize,
        img_w: usize,
        img_h: usize,
        bw: usize,
        bh: usize,
    },
}

fn transcode_aligned_strip(
    src_row: &[u8],
    dst_strip: &mut [u8],
    ay: usize,
    rows_in_strip: usize,
    dims: (usize, usize, usize, usize, usize, usize),
    isa: Bc7Isa,
) -> bool {
    let (astc_bx, bc7_bx, img_w, img_h, bw, bh) = dims;
    let mut all_valid = true;
    let sub_x_count = bw / 4;
    let sub_y_base = ay * (bh / 4);
    let mut astc_tile = [0u32; 144];

    for ax in 0..astc_bx {
        let block_off = ax * 16;
        let block: &[u8; 16] = src_row[block_off..block_off + 16].try_into().unwrap();
        all_valid &= decompress_block(block, &mut astc_tile[..bw * bh], bw, bh);

        for sy in 0..rows_in_strip {
            let by = sub_y_base + sy;
            let y0 = by * 4;
            let th = (img_h - y0).min(4);

            for sx in 0..sub_x_count {
                let bx = ax * sub_x_count + sx;
                if bx >= bc7_bx {
                    break;
                }
                let x0 = bx * 4;
                let tw = (img_w - x0).min(4);
                let mut bc7_tile = [0u32; 16];
                for ty in 0..th {
                    let src_y = sy * 4 + ty;
                    for tx in 0..tw {
                        bc7_tile[ty * tw + tx] = astc_tile[src_y * bw + sx * 4 + tx];
                    }
                }
                let encoded = encode_bc7_tile_fast_with_isa(&bc7_tile, tw, th, isa);
                let dst_off = (sy * bc7_bx + bx) * 16;
                dst_strip[dst_off..dst_off + 16].copy_from_slice(&encoded);
            }
        }
    }

    all_valid
}

fn transcode_unaligned_row(
    src_slice: &[u8],
    dst_row: &mut [u8],
    by: usize,
    dims: (usize, usize, usize, usize, usize, usize),
    isa: Bc7Isa,
) -> bool {
    let (astc_bx, bc7_bx, img_w, img_h, bw, bh) = dims;
    let y0 = by * 4;
    let th = (img_h - y0).min(4);
    let y1 = y0 + th;
    let ay_start = y0 / bh;
    let ay_end = (y1 - 1) / bh;

    let mut band = vec![0u32; img_w * th];
    let mut astc_tile = [0u32; 144];
    let mut all_valid = true;

    for ay in ay_start..=ay_end {
        let block_y0 = ay * bh;
        let row_in_band_start = y0.saturating_sub(block_y0);
        let row_in_band_end = (y1 - block_y0).min(bh);

        for ax in 0..astc_bx {
            let block_off = (ay * astc_bx + ax) * 16;
            let block: &[u8; 16] = src_slice[block_off..block_off + 16].try_into().unwrap();
            all_valid &= decompress_block(block, &mut astc_tile[..bw * bh], bw, bh);

            let block_x0 = ax * bw;
            let copy_w = (img_w - block_x0).min(bw);
            for py in row_in_band_start..row_in_band_end {
                let band_row = block_y0 + py - y0;
                band[band_row * img_w + block_x0..band_row * img_w + block_x0 + copy_w]
                    .copy_from_slice(&astc_tile[py * bw..py * bw + copy_w]);
            }
        }
    }

    for bx in 0..bc7_bx {
        let x0 = bx * 4;
        let tw = (img_w - x0).min(4);
        let mut bc7_tile = [0u32; 16];
        for ty in 0..th {
            for tx in 0..tw {
                bc7_tile[ty * tw + tx] = band[ty * img_w + x0 + tx];
            }
        }
        let encoded = encode_bc7_tile_fast_with_isa(&bc7_tile, tw, th, isa);
        dst_row[bx * 16..bx * 16 + 16].copy_from_slice(&encoded);
    }

    all_valid
}

/// Fused ASTC decode -> BC7 encode without intermediate full-image RGBA8 allocation.
/// Returns `Ok(true)` when all blocks valid, `Ok(false)` when invalid ASTC blocks zero-filled
/// and transcoded, or `Err(())` when input/output buffers are too small or dims invalid.
pub fn transcode_astc_to_bc7(
    src: &[u8],
    dst: &mut [u8],
    block_width: usize,
    block_height: usize,
    extent: Bc7Extent,
) -> Option<bool> {
    if !(1..=12).contains(&block_width) || !(1..=12).contains(&block_height) {
        return None;
    }
    let req_dst = query_bc7_encoded_size(extent)?;

    let mut total_blocks = 0usize;
    let mut w = extent.width;
    let mut h = extent.height;
    let mut d = extent.depth;
    for _ in 0..extent.levels {
        let abx = w.div_ceil(block_width);
        let aby = h.div_ceil(block_height);
        total_blocks = total_blocks.checked_add(
            abx.checked_mul(aby)?
                .checked_mul(d)?
                .checked_mul(extent.layers)?,
        )?;
        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    let req_src = total_blocks.checked_mul(16)?;
    if src.len() < req_src || dst.len() < req_dst {
        return None;
    }

    let aligned = block_width.is_multiple_of(4) && block_height.is_multiple_of(4);
    let mut jobs: Vec<StripKind<'_>> = Vec::new();
    let mut s_rest = &src[..req_src];
    let mut d_rest = &mut dst[..req_dst];

    w = extent.width;
    h = extent.height;
    d = extent.depth;
    for _ in 0..extent.levels {
        let astc_bx = w.div_ceil(block_width);
        let astc_by = h.div_ceil(block_height);
        let bc7_bx = w.div_ceil(4);
        let bc7_by = h.div_ceil(4);
        let slice_src_bytes = astc_bx * astc_by * 16;
        let slice_dst_bytes = bc7_bx * bc7_by * 16;

        for _ in 0..(extent.layers * d) {
            let (s_slice, s_next) = s_rest.split_at(slice_src_bytes);
            let (d_slice, d_next) = d_rest.split_at_mut(slice_dst_bytes);
            s_rest = s_next;
            d_rest = d_next;

            if aligned {
                let rows_per_block = block_height / 4;
                let astc_row_bytes = astc_bx * 16;
                let mut d_strip_rest = d_slice;
                for ay in 0..astc_by {
                    let sub_y_base = ay * rows_per_block;
                    if sub_y_base >= bc7_by {
                        break;
                    }
                    let rows_in_strip = (bc7_by - sub_y_base).min(rows_per_block);
                    let strip_bytes = rows_in_strip * bc7_bx * 16;
                    let (dst_strip, d_tail) = d_strip_rest.split_at_mut(strip_bytes);
                    d_strip_rest = d_tail;
                    let src_row = &s_slice[ay * astc_row_bytes..(ay + 1) * astc_row_bytes];
                    jobs.push(StripKind::Aligned {
                        src_row,
                        dst_strip,
                        ay,
                        rows_in_strip,
                        astc_bx,
                        bc7_bx,
                        img_w: w,
                        img_h: h,
                        bw: block_width,
                        bh: block_height,
                    });
                }
            } else {
                let row_dst_bytes = bc7_bx * 16;
                for (by, dst_row) in d_slice.chunks_mut(row_dst_bytes).enumerate() {
                    jobs.push(StripKind::Unaligned {
                        src_slice: s_slice,
                        dst_row,
                        by,
                        astc_bx,
                        bc7_bx,
                        img_w: w,
                        img_h: h,
                        bw: block_width,
                        bh: block_height,
                    });
                }
            }
        }

        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    let isa = Bc7Isa::detect();
    let all_valid = AtomicBool::new(true);
    let run_job = |job: StripKind<'_>| {
        let ok = match job {
            StripKind::Aligned {
                src_row,
                dst_strip,
                ay,
                rows_in_strip,
                astc_bx,
                bc7_bx,
                img_w,
                img_h,
                bw,
                bh,
            } => transcode_aligned_strip(
                src_row,
                dst_strip,
                ay,
                rows_in_strip,
                (astc_bx, bc7_bx, img_w, img_h, bw, bh),
                isa,
            ),
            StripKind::Unaligned {
                src_slice,
                dst_row,
                by,
                astc_bx,
                bc7_bx,
                img_w,
                img_h,
                bw,
                bh,
            } => transcode_unaligned_row(
                src_slice,
                dst_row,
                by,
                (astc_bx, bc7_bx, img_w, img_h, bw, bh),
                isa,
            ),
        };
        if !ok {
            all_valid.store(false, Ordering::Relaxed);
        }
    };

    #[cfg(feature = "parallel")]
    if total_blocks >= 32 {
        jobs.into_par_iter().for_each(run_job);
        return Some(all_valid.load(Ordering::Relaxed));
    }

    for job in jobs {
        run_job(job);
    }
    Some(all_valid.load(Ordering::Relaxed))
}
