//! Multi-mip, multi-layer, and 3D Tegra Block-Linear <-> Linear pitch surface conversion.

use crate::constants::{
    align_down, align_up, div_round_up, GOB_HEIGHT, GOB_STRIDE, HOST_STRIDE_ALIGNMENT,
};
use crate::layout::BlockLinearLayout;
use crate::swizzle::SwizzleError;

#[cfg(feature = "parallel")]
use rayon::prelude::*;

const PARALLEL_THRESHOLD_BYTES: usize = 2 * 1024 * 1024;
const BL2LIN_ROWS_PER_BAND: usize = 32;

/// Descriptor matching C# `NativeTegraSwizzle.RyuSwizzleSurfaceDesc` (`#[repr(C)]`).
#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct RyuSwizzleSurfaceDesc {
    pub width: i32,
    pub height: i32,
    pub depth: i32,
    pub slice_depth: i32,
    pub levels: i32,
    pub layers: i32,
    pub block_width: i32,
    pub block_height: i32,
    pub bytes_per_pixel: i32,
    pub gob_blocks_in_y: i32,
    pub gob_blocks_in_z: i32,
    pub gob_blocks_in_x: i32,
    pub layer_size: usize,
}

#[inline(always)]
unsafe fn copy_16(dst: *mut u8, src: *const u8) {
    // SAFETY: Caller guarantees non-overlapping 16-byte valid pointers.
    std::ptr::copy_nonoverlapping(src, dst, 16);
}

#[inline(always)]
unsafe fn copy_bytes(dst: *mut u8, src: *const u8, count: usize) {
    // SAFETY: Caller guarantees non-overlapping `count`-byte valid pointers.
    std::ptr::copy_nonoverlapping(src, dst, count);
}

#[derive(Clone, Copy)]
struct LevelGeometry {
    h: usize,
    sd: usize,
    stride: usize,
    stride_trunc: usize,
    stride_trunc64: usize,
    tail: usize,
    mip_gob_z: usize,
    layout: BlockLinearLayout,
    lin_base: usize,
    mip_bl_off: usize,
}

struct SurfacePlan {
    levels: Vec<LevelGeometry>,
    total_lin_bytes: usize,
}

fn validate_surface_plan(
    desc: &RyuSwizzleSurfaceDesc,
    mip_offsets: &[usize],
    lin_len: usize,
    bl_len: usize,
) -> Result<SurfacePlan, SwizzleError> {
    if desc.width <= 0
        || desc.height <= 0
        || desc.depth <= 0
        || desc.slice_depth <= 0
        || desc.levels <= 0
        || desc.layers <= 0
        || desc.block_width <= 0
        || desc.block_height <= 0
        || desc.gob_blocks_in_x <= 0
    {
        return Err(SwizzleError::InvalidDimensions);
    }

    let levels = desc.levels as usize;
    if mip_offsets.len() < levels {
        return Err(SwizzleError::InvalidDimensions);
    }

    // `slice_depth != depth` with multiple levels aliases linear mip offsets in C#; restrict to safe uniform/single-level forms.
    if levels > 1 && desc.depth != desc.slice_depth {
        return Err(SwizzleError::InvalidDimensions);
    }

    let bpp = desc.bytes_per_pixel as usize;
    if bpp == 0 || bpp > 16 || bpp == 12 || !bpp.is_power_of_two() {
        return Err(SwizzleError::InvalidBytesPerPixel);
    }

    let gob_y = desc.gob_blocks_in_y as usize;
    let gob_z = desc.gob_blocks_in_z as usize;
    let gob_x = desc.gob_blocks_in_x as usize;
    if desc.gob_blocks_in_y <= 0
        || desc.gob_blocks_in_z <= 0
        || !gob_y.is_power_of_two()
        || !gob_z.is_power_of_two()
        || !gob_x.is_power_of_two()
    {
        return Err(SwizzleError::InvalidGobBlocks);
    }

    let base_w = desc.width as usize;
    let base_h = desc.height as usize;
    let base_d = desc.depth as usize;
    let base_sd = desc.slice_depth as usize;
    let layers = desc.layers as usize;
    let bw = desc.block_width as usize;
    let bh = desc.block_height as usize;

    let mut mip_gob_y = gob_y;
    let mut mip_gob_z = gob_z;
    let gob_width = (GOB_STRIDE / bpp) * gob_x;
    let gob_height = gob_y * GOB_HEIGHT;

    let mut lin_base = 0usize;
    let mut total_lin_bytes = 0usize;
    let mut plan_levels = Vec::with_capacity(levels);

    for (level, &mip_bl_off) in mip_offsets[..levels].iter().enumerate() {
        let w = div_round_up((base_w >> level).max(1), bw);
        let h = div_round_up((base_h >> level).max(1), bh);
        let d = (base_d >> level).max(1);
        let sd = (base_sd >> level).max(1);

        while h <= (mip_gob_y >> 1) * GOB_HEIGHT && mip_gob_y != 1 {
            mip_gob_y >>= 1;
        }
        if level > 0 && d <= (mip_gob_z >> 1) && mip_gob_z != 1 {
            mip_gob_z >>= 1;
        }

        let row_bytes = w * bpp;
        let stride_trunc = align_down(row_bytes, 16);
        let stride_trunc64 = align_down(row_bytes, 64);
        let tail = row_bytes - stride_trunc;
        let stride = align_up(row_bytes, HOST_STRIDE_ALIGNMENT);

        let alignment = if d < gob_z || w <= gob_width || h <= gob_height {
            GOB_STRIDE / bpp
        } else {
            gob_width
        };
        let w_aligned = align_up(w, alignment);
        let layout = BlockLinearLayout::new(w_aligned, h, mip_gob_y, mip_gob_z, bpp);

        let slice_lin_bytes = stride
            .checked_mul(h)
            .ok_or(SwizzleError::InvalidDimensions)?;
        let level_sd_bytes = slice_lin_bytes
            .checked_mul(sd)
            .and_then(|v| v.checked_mul(layers))
            .ok_or(SwizzleError::InvalidDimensions)?;
        let lin_end = lin_base
            .checked_add(level_sd_bytes)
            .ok_or(SwizzleError::InvalidDimensions)?;
        if lin_end > lin_len {
            return Err(SwizzleError::BufferTooSmall);
        }

        let z_groups = div_round_up(sd, mip_gob_z);
        let bl_slice_bytes = layout
            .slice_size
            .checked_mul(z_groups)
            .ok_or(SwizzleError::InvalidDimensions)?;
        for layer in 0..layers {
            let bl_off = layer
                .checked_mul(desc.layer_size)
                .and_then(|v| v.checked_add(mip_bl_off))
                .ok_or(SwizzleError::InvalidDimensions)?;
            let bl_end = bl_off
                .checked_add(bl_slice_bytes)
                .ok_or(SwizzleError::InvalidDimensions)?;
            if bl_end > bl_len {
                return Err(SwizzleError::BufferTooSmall);
            }
        }

        total_lin_bytes = total_lin_bytes.saturating_add(level_sd_bytes);
        plan_levels.push(LevelGeometry {
            h,
            sd,
            stride,
            stride_trunc,
            stride_trunc64,
            tail,
            mip_gob_z,
            layout,
            lin_base,
            mip_bl_off,
        });

        let level_adv = slice_lin_bytes
            .checked_mul(d)
            .and_then(|v| v.checked_mul(layers))
            .ok_or(SwizzleError::InvalidDimensions)?;
        lin_base = lin_base
            .checked_add(level_adv)
            .ok_or(SwizzleError::InvalidDimensions)?;
    }

    Ok(SurfacePlan {
        levels: plan_levels,
        total_lin_bytes,
    })
}

#[inline(always)]
unsafe fn bl_to_linear_rows(
    src_slice_ptr: *const u8,
    dst_slice_ptr: *mut u8,
    geom: &LevelGeometry,
    z: usize,
    y_start: usize,
    y_end: usize,
) {
    let layout = &geom.layout;
    let stride = geom.stride;
    let stride_trunc64 = geom.stride_trunc64;
    let stride_trunc = geom.stride_trunc;
    let tail = geom.tail;

    for y in y_start..y_end {
        let yz_part = layout.compute_yz_part(y, z);
        // SAFETY: Validated by `validate_surface_plan` that linear rows `[0..h]` stay inside `dst_len`
        // and BL GOB offsets for `y < h, z < sd` stay inside `bl_slice_bytes`.
        let mut out_ptr = unsafe { dst_slice_ptr.add(y * stride) };

        let mut x = 0usize;
        while x < stride_trunc64 {
            let base = layout.get_offset_64(x, yz_part);
            unsafe {
                copy_16(out_ptr, src_slice_ptr.add(base));
                copy_16(out_ptr.add(16), src_slice_ptr.add(base + 0x20));
                copy_16(out_ptr.add(32), src_slice_ptr.add(base + 0x100));
                copy_16(out_ptr.add(48), src_slice_ptr.add(base + 0x120));
                out_ptr = out_ptr.add(64);
            }
            x += 64;
        }

        while x < stride_trunc {
            let off = layout.get_offset_16(x, yz_part);
            unsafe {
                copy_16(out_ptr, src_slice_ptr.add(off));
                out_ptr = out_ptr.add(16);
            }
            x += 16;
        }

        if tail != 0 {
            let off = layout.get_offset_16(stride_trunc, yz_part);
            unsafe {
                copy_bytes(out_ptr, src_slice_ptr.add(off), tail);
            }
        }
    }
}

#[inline(always)]
unsafe fn linear_to_bl_rows(
    dst_slice_ptr: *mut u8,
    src_slice_ptr: *const u8,
    geom: &LevelGeometry,
    z_start: usize,
    z_end: usize,
    y_start: usize,
    y_end: usize,
) {
    let layout = &geom.layout;
    let stride = geom.stride;
    let slice_lin_bytes = stride * geom.h;
    let stride_trunc64 = geom.stride_trunc64;
    let stride_trunc = geom.stride_trunc;
    let tail = geom.tail;

    for z in z_start..z_end {
        let slice_src = unsafe { src_slice_ptr.add(z * slice_lin_bytes) };
        for y in y_start..y_end {
            let yz_part = layout.compute_yz_part(y, z);
            let mut in_ptr = unsafe { slice_src.add(y * stride) };

            let mut x = 0usize;
            while x < stride_trunc64 {
                let base = layout.get_offset_64(x, yz_part);
                unsafe {
                    copy_16(dst_slice_ptr.add(base), in_ptr);
                    copy_16(dst_slice_ptr.add(base + 0x20), in_ptr.add(16));
                    copy_16(dst_slice_ptr.add(base + 0x100), in_ptr.add(32));
                    copy_16(dst_slice_ptr.add(base + 0x120), in_ptr.add(48));
                    in_ptr = in_ptr.add(64);
                }
                x += 64;
            }

            while x < stride_trunc {
                let off = layout.get_offset_16(x, yz_part);
                unsafe {
                    copy_16(dst_slice_ptr.add(off), in_ptr);
                    in_ptr = in_ptr.add(16);
                }
                x += 16;
            }

            if tail != 0 {
                let off = layout.get_offset_16(stride_trunc, yz_part);
                unsafe {
                    copy_bytes(dst_slice_ptr.add(off), in_ptr, tail);
                }
            }
        }
    }
}

struct BlToLinJob {
    src_bl_off: usize,
    dst_lin_off: usize,
    level_idx: usize,
    z: usize,
    y_start: usize,
    y_end: usize,
}

/// Converts a full multi-mip / multi-layer / 3D Block-Linear surface to Linear pitch layout.
pub fn convert_surface_bl_to_linear(
    dst: &mut [u8],
    src: &[u8],
    desc: &RyuSwizzleSurfaceDesc,
    mip_offsets: &[usize],
) -> Result<(), SwizzleError> {
    let plan = validate_surface_plan(desc, mip_offsets, dst.len(), src.len())?;
    let layers = desc.layers as usize;
    let layer_size = desc.layer_size;

    let mut jobs = Vec::new();
    for (level_idx, geom) in plan.levels.iter().enumerate() {
        let slice_lin_bytes = geom.stride * geom.h;
        for layer in 0..layers {
            let src_bl_off = layer * layer_size + geom.mip_bl_off;
            let layer_lin_off = geom.lin_base + layer * geom.sd * slice_lin_bytes;
            for z in 0..geom.sd {
                let dst_lin_off = layer_lin_off + z * slice_lin_bytes;
                let mut y = 0;
                while y < geom.h {
                    let y_end = (y + BL2LIN_ROWS_PER_BAND).min(geom.h);
                    jobs.push(BlToLinJob {
                        src_bl_off,
                        dst_lin_off,
                        level_idx,
                        z,
                        y_start: y,
                        y_end,
                    });
                    y = y_end;
                }
            }
        }
    }

    let src_ptr_val = src.as_ptr() as usize;
    let dst_ptr_val = dst.as_mut_ptr() as usize;
    let run_job = |job: &BlToLinJob| {
        let geom = &plan.levels[job.level_idx];
        // SAFETY: Every job writes exclusively to `dst[dst_lin_off + y * stride ..]` for
        // disjoint `(level, layer, z, y)` bands, all validated by `validate_surface_plan`.
        unsafe {
            let s_ptr = (src_ptr_val as *const u8).add(job.src_bl_off);
            let d_ptr = (dst_ptr_val as *mut u8).add(job.dst_lin_off);
            bl_to_linear_rows(s_ptr, d_ptr, geom, job.z, job.y_start, job.y_end);
        }
    };

    #[cfg(feature = "parallel")]
    if plan.total_lin_bytes >= PARALLEL_THRESHOLD_BYTES
        && jobs.len() > 1
        && rayon::current_num_threads() > 2
    {
        jobs.par_iter().for_each(run_job);
        return Ok(());
    }

    for job in &jobs {
        run_job(job);
    }
    Ok(())
}

struct LinToBlJob {
    dst_bl_off: usize,
    src_lin_layer_off: usize,
    level_idx: usize,
    z_start: usize,
    z_end: usize,
    y_start: usize,
    y_end: usize,
}

/// Converts a Linear pitch surface to a full multi-mip / multi-layer / 3D Block-Linear surface.
pub fn convert_surface_linear_to_bl(
    dst: &mut [u8],
    src: &[u8],
    desc: &RyuSwizzleSurfaceDesc,
    mip_offsets: &[usize],
) -> Result<(), SwizzleError> {
    let plan = validate_surface_plan(desc, mip_offsets, src.len(), dst.len())?;
    let layers = desc.layers as usize;
    let layer_size = desc.layer_size;

    let mut jobs = Vec::new();
    for (level_idx, geom) in plan.levels.iter().enumerate() {
        let slice_lin_bytes = geom.stride * geom.h;
        let gob_y = geom.layout.bh_mask + 1;
        let rob_height = gob_y * GOB_HEIGHT;
        let gob_z = geom.mip_gob_z;
        for layer in 0..layers {
            let dst_bl_off = layer * layer_size + geom.mip_bl_off;
            let src_lin_layer_off = geom.lin_base + layer * geom.sd * slice_lin_bytes;
            let mut z_start = 0;
            while z_start < geom.sd {
                let z_end = (z_start + gob_z).min(geom.sd);
                let mut y_start = 0;
                while y_start < geom.h {
                    let y_end = (y_start + rob_height).min(geom.h);
                    jobs.push(LinToBlJob {
                        dst_bl_off,
                        src_lin_layer_off,
                        level_idx,
                        z_start,
                        z_end,
                        y_start,
                        y_end,
                    });
                    y_start = y_end;
                }
                z_start = z_end;
            }
        }
    }

    let src_ptr_val = src.as_ptr() as usize;
    let dst_ptr_val = dst.as_mut_ptr() as usize;
    let run_job = |job: &LinToBlJob| {
        let geom = &plan.levels[job.level_idx];
        // SAFETY: Distinct `(level, layer)` have disjoint `[bl_off .. +bl_slice_bytes]`, and
        // within a slice, `(z_blk, rob_y)` address strictly disjoint `(z >> bd_shift, yh >> bh_shift)`
        // ROB regions of `layout.rob_size` bytes.
        unsafe {
            let d_ptr = (dst_ptr_val as *mut u8).add(job.dst_bl_off);
            let s_ptr = (src_ptr_val as *const u8).add(job.src_lin_layer_off);
            linear_to_bl_rows(
                d_ptr,
                s_ptr,
                geom,
                job.z_start,
                job.z_end,
                job.y_start,
                job.y_end,
            );
        }
    };

    #[cfg(feature = "parallel")]
    if plan.total_lin_bytes >= PARALLEL_THRESHOLD_BYTES
        && jobs.len() > 1
        && rayon::current_num_threads() > 2
    {
        jobs.par_iter().for_each(run_job);
        return Ok(());
    }

    for job in &jobs {
        run_job(job);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn make_pattern(len: usize, seed: u8) -> Vec<u8> {
        (0..len)
            .map(|i| seed.wrapping_add(((i * 17) ^ (i >> 5)) as u8))
            .collect()
    }

    #[test]
    fn surface_roundtrip_gobx2_multimip_array() {
        // Simulated 256x256 3-mip 4-layer surface with gob_blocks_in_x = 2, gob_y = 2, bpp = 4
        let mut mip_offsets = [0usize; 3];
        let mut layer_size = 0usize;
        let gob_width = (GOB_STRIDE / 4) * 2;
        let gob_height = 2 * GOB_HEIGHT;
        let mut mip_gob_y = 2usize;

        let mut total_lin = 0usize;
        for (l, off) in mip_offsets.iter_mut().enumerate() {
            let w = 256usize >> l;
            let h = 256usize >> l;
            while h <= (mip_gob_y >> 1) * GOB_HEIGHT && mip_gob_y != 1 {
                mip_gob_y >>= 1;
            }
            let align = if w <= gob_width || h <= gob_height {
                GOB_STRIDE / 4
            } else {
                gob_width
            };
            let layout = BlockLinearLayout::new(align_up(w, align), h, mip_gob_y, 1, 4);
            *off = layer_size;
            layer_size += layout.slice_size;
            total_lin += align_up(w * 4, HOST_STRIDE_ALIGNMENT) * h * 4;
        }

        let desc = RyuSwizzleSurfaceDesc {
            width: 256,
            height: 256,
            depth: 1,
            slice_depth: 1,
            levels: 3,
            layers: 4,
            block_width: 1,
            block_height: 1,
            bytes_per_pixel: 4,
            gob_blocks_in_y: 2,
            gob_blocks_in_z: 1,
            gob_blocks_in_x: 2,
            layer_size,
        };

        let linear_in = make_pattern(total_lin, 0x3A);
        let mut bl = vec![0u8; layer_size * 4];
        let mut linear_out = vec![0u8; total_lin];

        convert_surface_linear_to_bl(&mut bl, &linear_in, &desc, &mip_offsets).unwrap();
        convert_surface_bl_to_linear(&mut linear_out, &bl, &desc, &mip_offsets).unwrap();
        assert_eq!(linear_in, linear_out);
    }

    #[test]
    fn surface_3d_z_blocks_and_unaligned_tail_roundtrip() {
        let layout = BlockLinearLayout::new(align_up(37, GOB_STRIDE / 4), 19, 2, 2, 4);
        let desc = RyuSwizzleSurfaceDesc {
            width: 37,
            height: 19,
            depth: 5,
            slice_depth: 5,
            levels: 1,
            layers: 1,
            block_width: 1,
            block_height: 1,
            bytes_per_pixel: 4,
            gob_blocks_in_y: 2,
            gob_blocks_in_z: 2,
            gob_blocks_in_x: 1,
            layer_size: layout.slice_size * 3,
        };

        let stride = align_up(37 * 4, HOST_STRIDE_ALIGNMENT);
        let lin_in = make_pattern(stride * 19 * 5, 0x71);
        let mut bl = vec![0u8; layout.slice_size * 3];
        let mut lin_out = vec![0u8; lin_in.len()];

        convert_surface_linear_to_bl(&mut bl, &lin_in, &desc, &[0]).unwrap();
        convert_surface_bl_to_linear(&mut lin_out, &bl, &desc, &[0]).unwrap();
        assert_eq!(lin_in, lin_out);
    }

    #[test]
    fn surface_rejects_short_buffers() {
        let desc = RyuSwizzleSurfaceDesc {
            width: 64,
            height: 64,
            depth: 1,
            slice_depth: 1,
            levels: 1,
            layers: 1,
            block_width: 1,
            block_height: 1,
            bytes_per_pixel: 4,
            gob_blocks_in_y: 1,
            gob_blocks_in_z: 1,
            gob_blocks_in_x: 1,
            layer_size: 4096,
        };
        let src = vec![0u8; 4096];
        let mut dst = vec![0u8; 1024];
        assert_eq!(
            convert_surface_bl_to_linear(&mut dst, &src, &desc, &[0]),
            Err(SwizzleError::BufferTooSmall)
        );
    }
}
