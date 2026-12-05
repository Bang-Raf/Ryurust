//! Unified multi-mip, multi-layer, 3D parallel surface decoder for BC1-BC7 (incl. BC6H).

use crate::bc1::decode_bc1_block_fast;
use crate::bc2::decode_bc2_block_fast;
use crate::bc3::decode_bc3_block_fast;
use crate::bc4::decode_bc4_block;
use crate::bc5::decode_bc5_block;
use crate::bc6h::{decode_bc6h_block, decode_bc6h_block_cropped};
use crate::bc7::decode_bc7_block;
use crate::block::{store_tile, Block};

#[cfg(feature = "parallel")]
use rayon::prelude::*;

const BLOCK_ROWS_PER_STRIP: usize = 4;
const PARALLEL_MIN_BLOCKS: usize = 256;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum BcnKind {
    Bc1 = 1,
    Bc2 = 2,
    Bc3 = 3,
    Bc4 = 4,
    Bc5 = 5,
    Bc6h = 6,
    Bc7 = 7,
}

impl BcnKind {
    pub fn from_i32(v: i32) -> Option<Self> {
        match v {
            1 => Some(Self::Bc1),
            2 => Some(Self::Bc2),
            3 => Some(Self::Bc3),
            4 => Some(Self::Bc4),
            5 => Some(Self::Bc5),
            6 => Some(Self::Bc6h),
            7 => Some(Self::Bc7),
            _ => None,
        }
    }

    #[inline(always)]
    const fn bytes_per_block(self) -> usize {
        match self {
            Self::Bc1 | Self::Bc4 => 8,
            Self::Bc2 | Self::Bc3 | Self::Bc5 | Self::Bc6h | Self::Bc7 => 16,
        }
    }

    #[inline(always)]
    const fn bytes_per_pixel(self) -> usize {
        match self {
            Self::Bc1 | Self::Bc2 | Self::Bc3 | Self::Bc7 => 4,
            Self::Bc4 => 1,
            Self::Bc5 => 2,
            Self::Bc6h => 8,
        }
    }
}

/// C-ABI descriptor matching `NativeTextureBcn.RyuBcnSurfaceDesc`.
#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct RyuBcnSurfaceDesc {
    pub kind: i32,
    pub width: i32,
    pub height: i32,
    pub depth: i32,
    pub levels: i32,
    pub layers: i32,
    pub width_align: i32,
    pub signed: i32,
}

#[inline(always)]
fn align_up(v: usize, align: usize) -> usize {
    if align <= 1 {
        return v;
    }
    let rem = v % align;
    if rem == 0 {
        v
    } else {
        v + (align - rem)
    }
}

struct StripJob<'a> {
    src: &'a [u8],
    dst: &'a mut [u8],
    w: usize,
    h: usize,
    aligned_w: usize,
    blocks_x: usize,
    by_start: usize,
    row_blocks: usize,
}

fn decode_strip(kind: BcnKind, signed: bool, has_avx2: bool, job: &mut StripJob<'_>) {
    let blocks_x = job.blocks_x;
    let w = job.w;
    let h = job.h;
    let aligned_w = job.aligned_w;
    let bpb = kind.bytes_per_block();

    for r in 0..job.row_blocks {
        let by = job.by_start + r;
        let y_base = by * 4;
        let bh = (h - y_base).min(4);
        let src_row = &job.src[r * blocks_x * bpb..(r + 1) * blocks_x * bpb];
        let band_stride_bytes = aligned_w * 4 * kind.bytes_per_pixel();
        let dst_band_off = r * band_stride_bytes;
        let dst_band_len = bh * aligned_w * kind.bytes_per_pixel();
        let dst_band = &mut job.dst[dst_band_off..dst_band_off + dst_band_len];

        match kind {
            BcnKind::Bc1 => {
                let mut tile = [0u32; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk: &[u8; 8] = src_row[bx * 8..bx * 8 + 8].try_into().unwrap();
                    decode_bc1_block_fast(blk, &mut tile, has_avx2);
                    store_tile(dst_band, &tile, aligned_w, x_base, 0, bw, bh);
                }
            }
            BcnKind::Bc2 => {
                let mut tile = [0u32; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk: &[u8; 16] = src_row[bx * 16..bx * 16 + 16].try_into().unwrap();
                    decode_bc2_block_fast(blk, &mut tile, has_avx2);
                    store_tile(dst_band, &tile, aligned_w, x_base, 0, bw, bh);
                }
            }
            BcnKind::Bc3 => {
                let mut tile = [0u32; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk: &[u8; 16] = src_row[bx * 16..bx * 16 + 16].try_into().unwrap();
                    decode_bc3_block_fast(blk, &mut tile, has_avx2);
                    store_tile(dst_band, &tile, aligned_w, x_base, 0, bw, bh);
                }
            }
            BcnKind::Bc4 => {
                let mut tile = [0u8; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk: &[u8; 8] = src_row[bx * 8..bx * 8 + 8].try_into().unwrap();
                    decode_bc4_block(blk, &mut tile, signed);
                    for ty in 0..bh {
                        let dst_row = ty * aligned_w + x_base;
                        let tile_row = ty * 4;
                        dst_band[dst_row..dst_row + bw]
                            .copy_from_slice(&tile[tile_row..tile_row + bw]);
                    }
                }
            }
            BcnKind::Bc5 => {
                let mut tile = [0u16; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk: &[u8; 16] = src_row[bx * 16..bx * 16 + 16].try_into().unwrap();
                    decode_bc5_block(blk, &mut tile, signed);
                    store_tile(dst_band, &tile, aligned_w, x_base, 0, bw, bh);
                }
            }
            BcnKind::Bc6h => {
                let mut tile = [0u64; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk = Block::from_slice(&src_row[bx * 16..bx * 16 + 16]);
                    if bw == 4 && bh == 4 {
                        decode_bc6h_block(blk, &mut tile, signed);
                    } else {
                        decode_bc6h_block_cropped(blk, &mut tile, bw, bh, signed);
                    }
                    store_tile(dst_band, &tile, aligned_w, x_base, 0, bw, bh);
                }
            }
            BcnKind::Bc7 => {
                let mut tile = [0u32; 16];
                for bx in 0..blocks_x {
                    let x_base = bx * 4;
                    let bw = (w - x_base).min(4);
                    let blk = Block::from_slice(&src_row[bx * 16..bx * 16 + 16]);
                    decode_bc7_block(blk, &mut tile);
                    store_tile(dst_band, &tile, aligned_w, x_base, 0, bw, bh);
                }
            }
        }
    }
}

/// Decodes an entire multi-mip, multi-layer, 3D BCn surface in one parallel/sequential pass,
/// matching `BCnDecoder.TryDecodeNativeSlices`.
pub fn decode_bcn_surface_multi(
    src: &[u8],
    dst: &mut [u8],
    desc: &RyuBcnSurfaceDesc,
) -> Result<(), &'static str> {
    let kind = BcnKind::from_i32(desc.kind).ok_or("Invalid BCn format")?;
    if desc.width <= 0
        || desc.height <= 0
        || desc.depth <= 0
        || desc.levels <= 0
        || desc.layers <= 0
    {
        return Err("Invalid dimensions");
    }

    let layers = desc.layers as usize;
    let width_align = if desc.width_align > 1 {
        desc.width_align as usize
    } else {
        1
    };
    let bpb = kind.bytes_per_block();
    let bpp = kind.bytes_per_pixel();
    let signed = desc.signed != 0;

    let mut req_src = 0usize;
    let mut req_dst = 0usize;
    let mut total_blocks = 0usize;
    let mut w = desc.width as usize;
    let mut h = desc.height as usize;
    let mut d = desc.depth as usize;
    for _ in 0..desc.levels {
        let bx = w.div_ceil(4);
        let by = h.div_ceil(4);
        let aligned_w = align_up(w, width_align);
        let slice_cnt = d.checked_mul(layers).ok_or("Dimension overflow")?;
        let slice_in = bx
            .checked_mul(by)
            .and_then(|v| v.checked_mul(bpb))
            .ok_or("Dimension overflow")?;
        let slice_out = aligned_w
            .checked_mul(h)
            .and_then(|v| v.checked_mul(bpp))
            .ok_or("Dimension overflow")?;
        req_src = req_src
            .checked_add(
                slice_in
                    .checked_mul(slice_cnt)
                    .ok_or("Dimension overflow")?,
            )
            .ok_or("Dimension overflow")?;
        req_dst = req_dst
            .checked_add(
                slice_out
                    .checked_mul(slice_cnt)
                    .ok_or("Dimension overflow")?,
            )
            .ok_or("Dimension overflow")?;
        total_blocks = total_blocks.saturating_add(bx * by * slice_cnt);
        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    if src.len() < req_src {
        return Err("Source buffer too small");
    }
    if dst.len() < req_dst {
        return Err("Destination buffer too small");
    }

    let mut jobs: Vec<StripJob<'_>> = Vec::new();
    let mut s_rest = &src[..req_src];
    let mut d_rest = &mut dst[..req_dst];

    w = desc.width as usize;
    h = desc.height as usize;
    d = desc.depth as usize;
    for _ in 0..desc.levels {
        let blocks_x = w.div_ceil(4);
        let blocks_y = h.div_ceil(4);
        let aligned_w = align_up(w, width_align);
        let slice_in = blocks_x * blocks_y * bpb;
        let slice_out = aligned_w * h * bpp;
        let src_row_bytes = blocks_x * bpb;
        let dst_band_row_bytes = aligned_w * 4 * bpp;

        for _ in 0..(layers * d) {
            let (s_slice, s_next) = s_rest.split_at(slice_in);
            let (mut d_slice, d_next) = d_rest.split_at_mut(slice_out);
            s_rest = s_next;
            d_rest = d_next;

            let mut by = 0usize;
            while by < blocks_y {
                let row_blocks = (blocks_y - by).min(BLOCK_ROWS_PER_STRIP);
                let pix_rows = (h - by * 4).min(row_blocks * 4);
                let s_bytes = row_blocks * src_row_bytes;
                let s_off = by * src_row_bytes;
                let d_bytes = pix_rows * aligned_w * bpp;
                let _ = dst_band_row_bytes;
                let (d_strip, d_tail) = d_slice.split_at_mut(d_bytes);
                d_slice = d_tail;
                jobs.push(StripJob {
                    src: &s_slice[s_off..s_off + s_bytes],
                    dst: d_strip,
                    w,
                    h,
                    aligned_w,
                    blocks_x,
                    by_start: by,
                    row_blocks,
                });
                by += row_blocks;
            }
        }

        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    #[cfg(target_arch = "x86_64")]
    let has_avx2 = is_x86_feature_detected!("avx2");
    #[cfg(not(target_arch = "x86_64"))]
    let has_avx2 = false;

    #[cfg(feature = "parallel")]
    if total_blocks >= PARALLEL_MIN_BLOCKS && jobs.len() > 1 {
        jobs.par_iter_mut()
            .for_each(|j| decode_strip(kind, signed, has_avx2, j));
        return Ok(());
    }

    for j in &mut jobs {
        decode_strip(kind, signed, has_avx2, j);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bc6h::decode_bc6h_surface_compat;
    use crate::{
        decode_bc1_surface, decode_bc3_surface, decode_bc4_surface_stride,
        decode_bc5_surface_stride, decode_bc7_surface,
    };

    fn make_pattern(len: usize, seed: u8) -> Vec<u8> {
        (0..len)
            .map(|i| seed.wrapping_add(((i * 37) ^ (i >> 4)) as u8))
            .collect()
    }

    #[test]
    fn multi_surface_matches_single_slice_decoders() {
        for (kind, align, signed) in [
            (BcnKind::Bc1, 1usize, false),
            (BcnKind::Bc3, 1, false),
            (BcnKind::Bc4, 4, true),
            (BcnKind::Bc5, 2, true),
            (BcnKind::Bc6h, 1, false),
            (BcnKind::Bc7, 1, false),
        ] {
            let desc = RyuBcnSurfaceDesc {
                kind: kind as i32,
                width: 67,
                height: 53,
                depth: 1,
                levels: 4,
                layers: 3,
                width_align: align as i32,
                signed: i32::from(signed),
            };
            let bpb = kind.bytes_per_block();
            let bpp = kind.bytes_per_pixel();
            let mut in_len = 0;
            let mut out_len = 0;
            for l in 0..4usize {
                let lw = (67usize >> l).max(1);
                let lh = (53usize >> l).max(1);
                in_len += lw.div_ceil(4) * lh.div_ceil(4) * bpb * 3;
                out_len += align_up(lw, align) * lh * bpp * 3;
            }
            let src = make_pattern(in_len, 0x2B);
            let mut multi_dst = vec![0u8; out_len];
            decode_bcn_surface_multi(&src, &mut multi_dst, &desc).unwrap();

            let mut ref_dst = vec![0u8; out_len];
            let mut si = 0;
            let mut di = 0;
            for l in 0..4usize {
                let lw = (67usize >> l).max(1);
                let lh = (53usize >> l).max(1);
                let aw = align_up(lw, align);
                let sin = lw.div_ceil(4) * lh.div_ceil(4) * bpb;
                let sout = aw * lh * bpp;
                for _ in 0..3 {
                    let s = &src[si..si + sin];
                    let d = &mut ref_dst[di..di + sout];
                    match kind {
                        BcnKind::Bc1 => decode_bc1_surface(s, d, lw, lh).unwrap(),
                        BcnKind::Bc3 => decode_bc3_surface(s, d, lw, lh).unwrap(),
                        BcnKind::Bc4 => {
                            decode_bc4_surface_stride(s, d, lw, lh, aw, signed).unwrap()
                        }
                        BcnKind::Bc5 => {
                            decode_bc5_surface_stride(s, d, lw, lh, aw, signed).unwrap()
                        }
                        BcnKind::Bc6h => decode_bc6h_surface_compat(s, d, lw, lh, signed).unwrap(),
                        BcnKind::Bc7 => decode_bc7_surface(s, d, lw, lh).unwrap(),
                        BcnKind::Bc2 => {}
                    }
                    si += sin;
                    di += sout;
                }
            }
            assert_eq!(multi_dst, ref_dst, "mismatch for kind {kind:?}");
        }
    }
}
