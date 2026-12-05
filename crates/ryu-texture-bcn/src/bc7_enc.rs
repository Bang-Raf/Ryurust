//! Fast parallel BC7 block encoder compatible with Ryubing `BC7Encoder.EncodeFast`.
//! Designed with zero `#[no_mangle]` exports so it compiles cleanly in both `ryu-texture-bcn`
//! and `ryu-texture-astc` (fused ASTC -> BC7 transcoding).

#[cfg(feature = "parallel")]
use rayon::prelude::*;

const MIN_COLOR_VARIANCE_FOR_MODE_CHANGE: i32 = 160;
const MOST_FREQUENT_PARTITIONS: [usize; 8] = [0, 13, 2, 1, 15, 14, 10, 23];

const WEIGHTS_2BIT: [i32; 4] = [0, 21, 43, 64];
const WEIGHTS_3BIT: [i32; 8] = [0, 9, 18, 27, 37, 46, 55, 64];
const WEIGHTS_4BIT: [i32; 16] = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64];

const FIXUP_2SUBSET: [usize; 64] = [
    15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 2, 8, 2, 2, 8, 8, 15, 2, 8,
    2, 2, 8, 8, 2, 2, 15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6, 6, 2, 6, 8, 15, 15, 2,
    2, 15, 15, 15, 15, 15, 2, 2, 15,
];

const PARTITION_2SUBSET: [[u8; 16]; 64] = [
    [0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1],
    [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1],
    [0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1],
    [0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 1],
    [0, 0, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1],
    [0, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1],
    [0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1],
    [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1],
    [0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 1],
    [0, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0],
    [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0],
    [0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0],
    [0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0],
    [0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0],
    [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0],
    [0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1],
    [0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0],
    [0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0],
    [0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0],
    [0, 0, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 0, 0],
    [0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0],
    [0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0],
    [0, 1, 1, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0],
    [0, 0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0],
    [0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1],
    [0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1],
    [0, 1, 0, 1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 1, 0],
    [0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0],
    [0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0],
    [0, 1, 0, 1, 0, 1, 0, 1, 1, 0, 1, 0, 1, 0, 1, 0],
    [0, 1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 1, 0, 0, 1],
    [0, 1, 0, 1, 1, 0, 1, 0, 1, 0, 1, 0, 0, 1, 0, 1],
    [0, 1, 1, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 1, 0],
    [0, 0, 0, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 0, 0, 0],
    [0, 0, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 1, 0, 0],
    [0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0],
    [0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0, 1, 1, 0],
    [0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 1, 1],
    [0, 1, 1, 0, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 0, 1],
    [0, 0, 0, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 0],
    [0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0],
    [0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0],
    [0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0],
    [0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0],
    [0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 1],
    [0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 1],
    [0, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 1, 0, 0],
    [0, 0, 1, 1, 1, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 0],
    [0, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 1],
    [0, 1, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 1],
    [0, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 1],
    [0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 1],
    [0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1],
    [0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0],
    [0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0],
    [0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1],
];

struct ModeParams {
    subset_count: usize,
    partition_bits: u32,
    rotation_bits: u32,
    index_mode_bits: u32,
    color_depth: usize,
    alpha_depth: usize,
    p_bits: usize,
    color_index_bits: usize,
    alpha_index_bits: usize,
}

const MODE_PARAMS: [ModeParams; 8] = [
    // Mode 0 (unused by EncodeFast, included for indexing parity)
    ModeParams {
        subset_count: 3,
        partition_bits: 4,
        rotation_bits: 0,
        index_mode_bits: 0,
        color_depth: 4,
        alpha_depth: 0,
        p_bits: 6,
        color_index_bits: 3,
        alpha_index_bits: 0,
    },
    // Mode 1
    ModeParams {
        subset_count: 2,
        partition_bits: 6,
        rotation_bits: 0,
        index_mode_bits: 0,
        color_depth: 6,
        alpha_depth: 0,
        p_bits: 2,
        color_index_bits: 3,
        alpha_index_bits: 0,
    },
    // Mode 2 (unused by EncodeFast)
    ModeParams {
        subset_count: 3,
        partition_bits: 6,
        rotation_bits: 0,
        index_mode_bits: 0,
        color_depth: 5,
        alpha_depth: 0,
        p_bits: 0,
        color_index_bits: 2,
        alpha_index_bits: 0,
    },
    // Mode 3 (unused by EncodeFast)
    ModeParams {
        subset_count: 2,
        partition_bits: 6,
        rotation_bits: 0,
        index_mode_bits: 0,
        color_depth: 7,
        alpha_depth: 0,
        p_bits: 4,
        color_index_bits: 2,
        alpha_index_bits: 0,
    },
    // Mode 4
    ModeParams {
        subset_count: 1,
        partition_bits: 0,
        rotation_bits: 2,
        index_mode_bits: 1,
        color_depth: 5,
        alpha_depth: 6,
        p_bits: 0,
        color_index_bits: 2,
        alpha_index_bits: 3,
    },
    // Mode 5
    ModeParams {
        subset_count: 1,
        partition_bits: 0,
        rotation_bits: 2,
        index_mode_bits: 0,
        color_depth: 7,
        alpha_depth: 8,
        p_bits: 0,
        color_index_bits: 2,
        alpha_index_bits: 2,
    },
    // Mode 6
    ModeParams {
        subset_count: 1,
        partition_bits: 0,
        rotation_bits: 0,
        index_mode_bits: 0,
        color_depth: 7,
        alpha_depth: 7,
        p_bits: 2,
        color_index_bits: 4,
        alpha_index_bits: 0,
    },
    // Mode 7
    ModeParams {
        subset_count: 2,
        partition_bits: 6,
        rotation_bits: 0,
        index_mode_bits: 0,
        color_depth: 5,
        alpha_depth: 5,
        p_bits: 4,
        color_index_bits: 2,
        alpha_index_bits: 0,
    },
];

const fn quantize_component_const(component: u8, bits: usize, p_bit: i32) -> u8 {
    let shift = 8 - bits;
    let c = component as i32;
    let mut fill = c >> bits;
    if p_bit >= 0 {
        fill >>= 1;
        fill |= p_bit << (shift - 1);
    }
    let q1 = c >> shift;
    let q2 = if q1 > 0 { q1 - 1 } else { 0 };
    let max_q = (1 << bits) - 1;
    let q3 = if q1 + 1 < max_q { q1 + 1 } else { max_q };

    let mut d1 = ((q1 << shift) | fill) - c;
    if d1 < 0 {
        d1 = -d1;
    }
    let d2 = c - ((q2 << shift) | fill);
    let d3 = ((q3 << shift) | fill) - c;

    if d1 < d2 && d1 < d3 {
        q1 as u8
    } else if d2 < d3 {
        q2 as u8
    } else {
        q3 as u8
    }
}

const fn build_quant_lut_pbit() -> [[u8; 512]; 4] {
    let mut table = [[0u8; 512]; 4];
    let mut b_idx = 0;
    while b_idx < 4 {
        let bits = b_idx + 4;
        let mut p = 0;
        while p < 2 {
            let mut c = 0;
            while c < 256 {
                table[b_idx][(p << 8) | c] = quantize_component_const(c as u8, bits, p as i32);
                c += 1;
            }
            p += 1;
        }
        b_idx += 1;
    }
    table
}

const fn build_quant_lut_no_pbit() -> [[u8; 256]; 4] {
    let mut table = [[0u8; 256]; 4];
    let mut b_idx = 0;
    while b_idx < 4 {
        let bits = b_idx + 4;
        let mut c = 0;
        while c < 256 {
            table[b_idx][c] = quantize_component_const(c as u8, bits, -1);
            c += 1;
        }
        b_idx += 1;
    }
    table
}

const QUANT_LUT_PBIT: [[u8; 512]; 4] = build_quant_lut_pbit();
const QUANT_LUT_NO_PBIT: [[u8; 256]; 4] = build_quant_lut_no_pbit();

#[inline(always)]
fn quantize_component(component: u8, bits: usize, p_bit: i32) -> u8 {
    if bits == 8 {
        return component;
    }
    let idx = bits - 4;
    if p_bit >= 0 {
        QUANT_LUT_PBIT[idx][(component as usize) | ((p_bit as usize) << 8)]
    } else {
        QUANT_LUT_NO_PBIT[idx][component as usize]
    }
}

#[inline(always)]
fn unquantize_component(q: u8, bits: usize, p_bit: i32) -> u8 {
    if bits == 8 {
        return q;
    }
    let shift = 8 - bits;
    let mut value = (q as u32) << shift;
    if p_bit >= 0 {
        value |= value >> (bits + 1);
        value |= (p_bit as u32) << (shift - 1);
    } else {
        value |= value >> bits;
    }
    value as u8
}

#[inline(always)]
fn quantize_rgba(color: u32, color_bits: usize, alpha_bits: usize, p_bit: i32) -> u32 {
    let r = unquantize_component(
        quantize_component(color as u8, color_bits, p_bit),
        color_bits,
        p_bit,
    );
    let g = unquantize_component(
        quantize_component((color >> 8) as u8, color_bits, p_bit),
        color_bits,
        p_bit,
    );
    let b = unquantize_component(
        quantize_component((color >> 16) as u8, color_bits, p_bit),
        color_bits,
        p_bit,
    );
    let a = if alpha_bits == 0 {
        (color >> 24) as u8
    } else {
        unquantize_component(
            quantize_component((color >> 24) as u8, alpha_bits, p_bit),
            alpha_bits,
            p_bit,
        )
    };
    (r as u32) | ((g as u32) << 8) | ((b as u32) << 16) | ((a as u32) << 24)
}

#[inline(always)]
fn sq_diff_u32(c1: u32, c2: u32) -> i32 {
    let dr = (c1 as u8 as i32) - (c2 as u8 as i32);
    let dg = ((c1 >> 8) as u8 as i32) - ((c2 >> 8) as u8 as i32);
    let db = ((c1 >> 16) as u8 as i32) - ((c2 >> 16) as u8 as i32);
    let da = ((c1 >> 24) as u8 as i32) - ((c2 >> 24) as u8 as i32);
    dr * dr + dg * dg + db * db + da * da
}

#[inline(always)]
fn rgba_dot(c1: u32, dr: i32, dg: i32, db: i32, da: i32) -> i32 {
    (c1 as u8 as i32) * dr
        + ((c1 >> 8) as u8 as i32) * dg
        + ((c1 >> 16) as u8 as i32) * db
        + ((c1 >> 24) as u8 as i32) * da
}

#[inline(always)]
fn interpolate_rgba(c0: u32, c1: u32, w: i32) -> u32 {
    let inv = 64 - w;
    let r = (((c0 as u8 as i32) * inv + (c1 as u8 as i32) * w + 32) >> 6) as u32;
    let g = ((((c0 >> 8) as u8 as i32) * inv + ((c1 >> 8) as u8 as i32) * w + 32) >> 6) as u32;
    let b = ((((c0 >> 16) as u8 as i32) * inv + ((c1 >> 16) as u8 as i32) * w + 32) >> 6) as u32;
    let a = ((((c0 >> 24) as u8 as i32) * inv + ((c1 >> 24) as u8 as i32) * w + 32) >> 6) as u32;
    r | (g << 8) | (b << 16) | (a << 24)
}

#[inline(always)]
fn get_pbit(color: u32, color_depth: usize, alpha_depth: usize) -> i32 {
    let mut mask = 0x0080_8080u32 >> color_depth;
    if alpha_depth != 0 {
        if (color >> 24) == 0 {
            return 0;
        }
        mask |= 0x8000_0000u32 >> alpha_depth;
    }
    let adjusted = (color & 0x7f7f_7f7f).wrapping_add(mask >> 1);
    i32::from((adjusted & mask).count_ones() >= 2)
}

#[inline(always)]
fn min_max_1subset(tile: &[u32], count: usize) -> (u32, u32) {
    let mut r_min = 255u32;
    let mut g_min = 255u32;
    let mut b_min = 255u32;
    let mut a_min = 255u32;
    let mut r_max = 0u32;
    let mut g_max = 0u32;
    let mut b_max = 0u32;
    let mut a_max = 0u32;
    for &c in &tile[..count] {
        let r = c & 0xff;
        let g = (c >> 8) & 0xff;
        let b = (c >> 16) & 0xff;
        let a = (c >> 24) & 0xff;
        r_min = r_min.min(r);
        g_min = g_min.min(g);
        b_min = b_min.min(b);
        a_min = a_min.min(a);
        r_max = r_max.max(r);
        g_max = g_max.max(g);
        b_max = b_max.max(b);
        a_max = a_max.max(a);
    }
    (
        r_min | (g_min << 8) | (b_min << 16) | (a_min << 24),
        r_max | (g_max << 8) | (b_max << 16) | (a_max << 24),
    )
}

#[inline(always)]
fn min_max_2subset(partition: usize, tile: &[u32; 16], w: usize, h: usize) -> ([u32; 2], [u32; 2]) {
    let part = &PARTITION_2SUBSET[partition];
    let mut min_c = [u32::MAX; 2];
    let mut max_c = [0u32; 2];
    let mut i = 0;
    for ty in 0..h {
        for tx in 0..w {
            let s = part[ty * 4 + tx] as usize;
            let c = tile[i];
            i += 1;
            let mut r_min = min_c[s] & 0xff;
            let mut g_min = (min_c[s] >> 8) & 0xff;
            let mut b_min = (min_c[s] >> 16) & 0xff;
            let mut a_min = (min_c[s] >> 24) & 0xff;
            let mut r_max = max_c[s] & 0xff;
            let mut g_max = (max_c[s] >> 8) & 0xff;
            let mut b_max = (max_c[s] >> 16) & 0xff;
            let mut a_max = (max_c[s] >> 24) & 0xff;

            let r = c & 0xff;
            let g = (c >> 8) & 0xff;
            let b = (c >> 16) & 0xff;
            let a = (c >> 24) & 0xff;

            r_min = r_min.min(r);
            g_min = g_min.min(g);
            b_min = b_min.min(b);
            a_min = a_min.min(a);
            r_max = r_max.max(r);
            g_max = g_max.max(g);
            b_max = b_max.max(b);
            a_max = a_max.max(a);

            min_c[s] = r_min | (g_min << 8) | (b_min << 16) | (a_min << 24);
            max_c[s] = r_max | (g_max << 8) | (b_max << 16) | (a_max << 24);
        }
    }
    (min_c, max_c)
}

#[inline(always)]
fn block_direction(min_c: u32, max_c: u32) -> (i32, i32, i32, i32) {
    let dr = (max_c as u8 as i32) - (min_c as u8 as i32);
    let dg = ((max_c >> 8) as u8 as i32) - ((min_c >> 8) as u8 as i32);
    let db = ((max_c >> 16) as u8 as i32) - ((min_c >> 16) as u8 as i32);
    let da = ((max_c >> 24) as u8 as i32) - ((min_c >> 24) as u8 as i32);
    let sum = dr + dg + db + da;
    if sum != 0 {
        // One integer division for exact 1..=1020 denominator equivalence to (c << 6) / sum.
        let recip = (64u32 << 20).div_ceil(sum as u32);
        (
            ((dr as u32 * recip) >> 20) as i32,
            ((dg as u32 * recip) >> 20) as i32,
            ((db as u32 * recip) >> 20) as i32,
            ((da as u32 * recip) >> 20) as i32,
        )
    } else {
        (0, 0, 0, 0)
    }
}

const fn build_part_masks_32_lo() -> [[u32; 8]; 8] {
    let mut out = [[0u32; 8]; 8];
    let mut s = 0;
    while s < 8 {
        let p = PARTITION_2SUBSET[MOST_FREQUENT_PARTITIONS[s]];
        let mut i = 0;
        while i < 8 {
            out[s][i] = if p[i] != 0 { u32::MAX } else { 0 };
            i += 1;
        }
        s += 1;
    }
    out
}

const fn build_part_masks_32_hi() -> [[u32; 8]; 8] {
    let mut out = [[0u32; 8]; 8];
    let mut s = 0;
    while s < 8 {
        let p = PARTITION_2SUBSET[MOST_FREQUENT_PARTITIONS[s]];
        let mut i = 0;
        while i < 8 {
            out[s][i] = if p[i + 8] != 0 { u32::MAX } else { 0 };
            i += 1;
        }
        s += 1;
    }
    out
}

const HADD16_PIX_LO: [usize; 8] = [0, 1, 2, 3, 8, 9, 10, 11];
const HADD16_PIX_HI: [usize; 8] = [4, 5, 6, 7, 12, 13, 14, 15];

const fn build_part_hadd_masks(pix_map: [usize; 8]) -> [[u16; 8]; 8] {
    let mut out = [[0u16; 8]; 8];
    let mut s = 0;
    while s < 8 {
        let p = PARTITION_2SUBSET[MOST_FREQUENT_PARTITIONS[s]];
        let mut k = 0;
        while k < 8 {
            out[s][k] = if p[pix_map[k]] != 0 { u16::MAX } else { 0 };
            k += 1;
        }
        s += 1;
    }
    out
}

const fn build_part_bitmasks() -> [u16; 8] {
    let mut out = [0u16; 8];
    let mut s = 0;
    while s < 8 {
        let p = PARTITION_2SUBSET[MOST_FREQUENT_PARTITIONS[s]];
        let mut mask = 0u16;
        let mut k = 0;
        while k < 16 {
            if p[k] == 0 {
                mask |= 1u16 << k;
            }
            k += 1;
        }
        out[s] = mask;
        s += 1;
    }
    out
}

const PART_MASK32_01: [[u32; 8]; 8] = build_part_masks_32_lo();
const PART_MASK32_23: [[u32; 8]; 8] = build_part_masks_32_hi();
const PART_HADD_MASK_LO: [[u16; 8]; 8] = build_part_hadd_masks(HADD16_PIX_LO);
const PART_HADD_MASK_HI: [[u16; 8]; 8] = build_part_hadd_masks(HADD16_PIX_HI);
const PART_SUB0_BITMASK: [u16; 8] = build_part_bitmasks();

#[inline(always)]
fn select_endpoints_fast_1subset(
    tile: &[u32; 16],
    count: usize,
    min_c: u32,
    max_c: u32,
) -> (u32, u32) {
    let (dr, dg, db, da) = block_direction(min_c, max_c);
    let mut min_dist = i32::MAX;
    let mut max_dist = i32::MIN;
    let mut e0 = min_c;
    let mut e1 = max_c;
    for &c in &tile[..count] {
        let dist = rgba_dot(c, dr, dg, db, da);
        if dist < min_dist {
            min_dist = dist;
            e0 = c;
        }
        if dist > max_dist {
            max_dist = dist;
            e1 = c;
        }
    }
    (e0, e1)
}

#[inline(always)]
fn select_endpoints_fast_2subset(
    tile: &[u32; 16],
    w: usize,
    h: usize,
    partition: usize,
    min_c: &[u32; 2],
    max_c: &[u32; 2],
) -> ([u32; 2], [u32; 2]) {
    let part = &PARTITION_2SUBSET[partition];
    let dirs = [
        block_direction(min_c[0], max_c[0]),
        block_direction(min_c[1], max_c[1]),
    ];
    let mut min_dist = [i32::MAX; 2];
    let mut max_dist = [i32::MIN; 2];
    let mut e0 = [0u32; 2];
    let mut e1 = [0u32; 2];

    let mut i = 0;
    for ty in 0..h {
        for tx in 0..w {
            let s = part[ty * 4 + tx] as usize;
            let c = tile[i];
            i += 1;
            let (dr, dg, db, da) = dirs[s];
            let dist = rgba_dot(c, dr, dg, db, da);
            if dist < min_dist[s] {
                min_dist[s] = dist;
                e0[s] = c;
            }
            if dist > max_dist[s] {
                max_dist[s] = dist;
                e1[s] = c;
            }
        }
    }
    (e0, e1)
}

#[inline(always)]
fn build_palette_masked(
    endpoints: (u32, u32),
    pbits: (i32, i32),
    depths: (usize, usize),
    alpha_mask: u32,
    weights: &[i32],
    out_pal: &mut [u32],
) {
    let (e0, e1) = endpoints;
    let (pbit0, pbit1) = pbits;
    let (color_depth, alpha_depth) = depths;
    let q0 = quantize_rgba(e0, color_depth, alpha_depth, pbit0);
    let q1 = quantize_rgba(e1, color_depth, alpha_depth, pbit1);
    let keep_mask = if alpha_depth == 0 {
        0x00ff_ffff
    } else {
        !alpha_mask
    };
    let n = weights.len();
    out_pal[0] = q0 & keep_mask;
    out_pal[n - 1] = q1 & keep_mask;
    for j in 1..(n - 1) {
        out_pal[j] = interpolate_rgba(q0, q1, weights[j]) & keep_mask;
    }
}

#[inline(always)]
fn find_best_index_scalar(pixel: u32, pal: &[u32], pal_len: usize) -> (u8, i32) {
    let mut best_idx = 0usize;
    let mut best_err = sq_diff_u32(pixel, pal[0]);
    for (j, &cand) in pal[1..pal_len].iter().enumerate() {
        let err = sq_diff_u32(pixel, cand);
        if err < best_err {
            best_err = err;
            best_idx = j + 1;
        }
    }
    (best_idx as u8, best_err)
}

#[inline(always)]
fn get_partition_error_fast_scalar(
    tile: &[u32; 16],
    w: usize,
    h: usize,
    partition: usize,
    best_err: i32,
) -> (i32, [u32; 2], [u32; 2]) {
    let (mut min_c, mut max_c) = min_max_2subset(partition, tile, w, h);
    min_c[0] |= 0xff00_0000;
    min_c[1] |= 0xff00_0000;
    max_c[0] |= 0xff00_0000;
    max_c[1] |= 0xff00_0000;
    let (e0, e1) = select_endpoints_fast_2subset(tile, w, h, partition, &min_c, &max_c);
    let part = &PARTITION_2SUBSET[partition];

    let mut err = 0i32;
    for s in 0..2 {
        let mut pal = [0u32; 8];
        let p0 = get_pbit(e0[s], 6, 0);
        let p1 = get_pbit(e1[s], 6, 0);
        let q0 = quantize_rgba(e0[s], 6, 0, p0) & 0x00ff_ffff;
        let q1 = quantize_rgba(e1[s], 6, 0, p1) & 0x00ff_ffff;
        pal[0] = q0;
        pal[7] = q1;
        for j in 1..7 {
            pal[j] = interpolate_rgba(q0, q1, WEIGHTS_3BIT[j]) & 0x00ff_ffff;
        }
        let mut i = 0;
        for ty in 0..h {
            for tx in 0..w {
                let c = tile[i] & 0x00ff_ffff;
                i += 1;
                if part[ty * 4 + tx] as usize == s {
                    err += find_best_index_scalar(c, &pal, 8).1;
                }
            }
        }
        if err >= best_err {
            return (i32::MAX, e0, e1);
        }
    }
    (err, e0, e1)
}

#[cfg(target_arch = "x86_64")]
mod simd_avx2 {
    use super::*;
    use std::arch::x86_64::*;

    const HADD32_PAL8_IDX: [u8; 8] = [0, 1, 4, 5, 2, 3, 6, 7];

    #[target_feature(enable = "avx2")]
    pub(super) unsafe fn min_max_1subset_4x4(tile: &[u32; 16]) -> (u32, u32) {
        let p01 = _mm256_loadu_si256(tile.as_ptr().cast());
        let p23 = _mm256_loadu_si256(tile.as_ptr().add(8).cast());
        let vmin = _mm256_min_epu8(p01, p23);
        let vmax = _mm256_max_epu8(p01, p23);

        let min128 = _mm_min_epu8(
            _mm256_castsi256_si128(vmin),
            _mm256_extracti128_si256::<1>(vmin),
        );
        let min64 = _mm_min_epu8(min128, _mm_shuffle_epi32::<0x4E>(min128));
        let min32 = _mm_min_epu8(min64, _mm_shuffle_epi32::<0xB1>(min64));

        let max128 = _mm_max_epu8(
            _mm256_castsi256_si128(vmax),
            _mm256_extracti128_si256::<1>(vmax),
        );
        let max64 = _mm_max_epu8(max128, _mm_shuffle_epi32::<0x4E>(max128));
        let max32 = _mm_max_epu8(max64, _mm_shuffle_epi32::<0xB1>(max64));

        (
            _mm_cvtsi128_si32(min32) as u32,
            _mm_cvtsi128_si32(max32) as u32,
        )
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    unsafe fn hmin_max_4x4_pair(vmin: __m256i, vmax: __m256i) -> (u32, u32) {
        let min128 = _mm_min_epu8(
            _mm256_castsi256_si128(vmin),
            _mm256_extracti128_si256::<1>(vmin),
        );
        let min64 = _mm_min_epu8(min128, _mm_shuffle_epi32::<0x4E>(min128));
        let min32 = _mm_min_epu8(min64, _mm_shuffle_epi32::<0xB1>(min64));

        let max128 = _mm_max_epu8(
            _mm256_castsi256_si128(vmax),
            _mm256_extracti128_si256::<1>(vmax),
        );
        let max64 = _mm_max_epu8(max128, _mm_shuffle_epi32::<0x4E>(max128));
        let max32 = _mm_max_epu8(max64, _mm_shuffle_epi32::<0xB1>(max64));

        (
            _mm_cvtsi128_si32(min32) as u32,
            _mm_cvtsi128_si32(max32) as u32,
        )
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    unsafe fn select_endpoints_2subset_4x4(
        tile: &[u32; 16],
        p01: __m256i,
        p23: __m256i,
        slot: usize,
        min_c: [u32; 2],
        max_c: [u32; 2],
    ) -> ([u32; 2], [u32; 2]) {
        let mask_lo = _mm_loadu_si128(PART_HADD_MASK_LO[slot].as_ptr().cast());
        let mask_hi = _mm_loadu_si128(PART_HADD_MASK_HI[slot].as_ptr().cast());
        let ones128 = _mm_set1_epi16(-1);
        let bias_max = _mm_set1_epi16(0x7FFE);
        let inv_mask_lo = _mm_xor_si128(mask_lo, ones128);
        let inv_mask_hi = _mm_xor_si128(mask_hi, ones128);

        let mut e0 = [0u32; 2];
        let mut e1 = [0u32; 2];

        for s in 0..2 {
            let (dr, dg, db, da) = block_direction(min_c[s], max_c[s]);
            let bd32 =
                ((dr as u32) | ((dg as u32) << 8) | ((db as u32) << 16) | ((da as u32) << 24))
                    as i32;
            let bd = _mm256_set1_epi32(bd32);
            let d01 = _mm256_maddubs_epi16(p01, bd);
            let d23 = _mm256_maddubs_epi16(p23, bd);
            let h = _mm256_hadd_epi16(d01, d23);
            let h_lo = _mm256_castsi256_si128(h);
            let h_hi = _mm256_extracti128_si256::<1>(h);

            let (mlo, mhi) = if s == 0 {
                (mask_lo, mask_hi)
            } else {
                (inv_mask_lo, inv_mask_hi)
            };

            let min_pos_lo = _mm_cvtsi128_si32(_mm_minpos_epu16(_mm_or_si128(h_lo, mlo))) as u32;
            let min_pos_hi = _mm_cvtsi128_si32(_mm_minpos_epu16(_mm_or_si128(h_hi, mhi))) as u32;
            e0[s] = if (min_pos_hi & 0xFFFF) < (min_pos_lo & 0xFFFF) {
                tile[HADD16_PIX_HI[(min_pos_hi >> 16) as usize]]
            } else {
                tile[HADD16_PIX_LO[(min_pos_lo >> 16) as usize]]
            };

            let inv_dot_lo = _mm_sub_epi16(bias_max, h_lo);
            let inv_dot_hi = _mm_sub_epi16(bias_max, h_hi);
            let max_pos_lo =
                _mm_cvtsi128_si32(_mm_minpos_epu16(_mm_or_si128(inv_dot_lo, mlo))) as u32;
            let max_pos_hi =
                _mm_cvtsi128_si32(_mm_minpos_epu16(_mm_or_si128(inv_dot_hi, mhi))) as u32;
            e1[s] = if (max_pos_hi & 0xFFFF) < (max_pos_lo & 0xFFFF) {
                tile[HADD16_PIX_HI[(max_pos_hi >> 16) as usize]]
            } else {
                tile[HADD16_PIX_LO[(max_pos_lo >> 16) as usize]]
            };
        }

        (e0, e1)
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    unsafe fn min_pal8_dist_and_idx(pixel: u32, pal0123: __m256i, pal4567: __m256i) -> (u8, i32) {
        let c128 = _mm_cvtepu8_epi16(_mm_cvtsi32_si128(pixel as i32));
        let cv = _mm256_set1_epi64x(_mm_cvtsi128_si64(c128));
        let d0 = _mm256_sub_epi16(cv, pal0123);
        let d1 = _mm256_sub_epi16(cv, pal4567);
        let s0 = _mm256_madd_epi16(d0, d0);
        let s1 = _mm256_madd_epi16(d1, d1);
        let h = _mm256_hadd_epi32(s0, s1);
        let packed = _mm_packus_epi32(_mm256_castsi256_si128(h), _mm256_extracti128_si256::<1>(h));
        let mp = _mm_cvtsi128_si32(_mm_minpos_epu16(packed)) as u32;
        let idx = HADD32_PAL8_IDX[(mp >> 16) as usize];
        (idx, (mp & 0xFFFF) as i32)
    }

    #[target_feature(enable = "avx2")]
    #[inline]
    unsafe fn min_pal4_idx(pixel: u32, pal0123: __m256i) -> u8 {
        let c128 = _mm_cvtepu8_epi16(_mm_cvtsi32_si128(pixel as i32));
        let cv = _mm256_set1_epi64x(_mm_cvtsi128_si64(c128));
        let d0 = _mm256_sub_epi16(cv, pal0123);
        let s0 = _mm256_madd_epi16(d0, d0);
        let h = _mm256_hadd_epi32(s0, s0);
        let packed = _mm_packus_epi32(_mm256_castsi256_si128(h), _mm256_extracti128_si256::<1>(h));
        let mp = _mm_cvtsi128_si32(_mm_minpos_epu16(packed)) as u32;
        const IDX4: [u8; 8] = [0, 1, 0, 1, 2, 3, 2, 3];
        IDX4[(mp >> 16) as usize]
    }

    #[target_feature(enable = "avx2")]
    pub(super) unsafe fn find_best_index(pixel: u32, pal: &[u32], pal_len: usize) -> u8 {
        if pal_len == 4 {
            let p128 = _mm_loadu_si128(pal.as_ptr().cast());
            let pal0123 = _mm256_cvtepu8_epi16(p128);
            return min_pal4_idx(pixel, pal0123);
        }
        if pal_len == 8 {
            let p0 = _mm_loadu_si128(pal.as_ptr().cast());
            let p1 = _mm_loadu_si128(pal.as_ptr().add(4).cast());
            return min_pal8_dist_and_idx(
                pixel,
                _mm256_cvtepu8_epi16(p0),
                _mm256_cvtepu8_epi16(p1),
            )
            .0;
        }
        let mut best_idx = 0usize;
        let mut best_err = i32::MAX;
        let p0 = _mm_loadu_si128(pal.as_ptr().cast());
        let p1 = _mm_loadu_si128(pal.as_ptr().add(4).cast());
        let (i0, e0) =
            min_pal8_dist_and_idx(pixel, _mm256_cvtepu8_epi16(p0), _mm256_cvtepu8_epi16(p1));
        if e0 < best_err {
            best_err = e0;
            best_idx = i0 as usize;
        }
        let p2 = _mm_loadu_si128(pal.as_ptr().add(8).cast());
        let p3 = _mm_loadu_si128(pal.as_ptr().add(12).cast());
        let (i1, e1) =
            min_pal8_dist_and_idx(pixel, _mm256_cvtepu8_epi16(p2), _mm256_cvtepu8_epi16(p3));
        if e1 < best_err {
            best_idx = 8 + i1 as usize;
        }
        best_idx as u8
    }

    #[target_feature(enable = "avx2")]
    pub(super) unsafe fn get_best_partition_and_endpoints_4x4(
        tile: &[u32; 16],
    ) -> (usize, [u32; 2], [u32; 2]) {
        let p01 = _mm256_loadu_si256(tile.as_ptr().cast());
        let p23 = _mm256_loadu_si256(tile.as_ptr().add(8).cast());
        let alpha_msb = _mm256_set1_epi32(0xff00_0000u32 as i32);

        let mut best_err = i32::MAX;
        let mut best_p = 0usize;
        let mut best_e0 = [0u32; 2];
        let mut best_e1 = [0u32; 2];

        for (slot, &partition) in MOST_FREQUENT_PARTITIONS.iter().enumerate() {
            let m01 = _mm256_loadu_si256(PART_MASK32_01[slot].as_ptr().cast());
            let m23 = _mm256_loadu_si256(PART_MASK32_23[slot].as_ptr().cast());

            let min0 = _mm256_min_epu8(_mm256_or_si256(p01, m01), _mm256_or_si256(p23, m23));
            let max0 =
                _mm256_max_epu8(_mm256_andnot_si256(m01, p01), _mm256_andnot_si256(m23, p23));
            let (min0_c, max0_c) = hmin_max_4x4_pair(min0, max0);

            let min1 = _mm256_min_epu8(_mm256_andnot_si256(m01, _mm256_setzero_si256()), p01);
            let _ = min1; // unused placeholder avoided below
            let im01 = _mm256_andnot_si256(m01, _mm256_set1_epi32(-1));
            let im23 = _mm256_andnot_si256(m23, _mm256_set1_epi32(-1));
            let min1_v = _mm256_min_epu8(_mm256_or_si256(p01, im01), _mm256_or_si256(p23, im23));
            let max1_v = _mm256_max_epu8(_mm256_and_si256(p01, m01), _mm256_and_si256(p23, m23));
            let (min1_c, max1_c) = hmin_max_4x4_pair(min1_v, max1_v);

            let min_c = [min0_c | 0xff00_0000, min1_c | 0xff00_0000];
            let max_c = [max0_c | 0xff00_0000, max1_c | 0xff00_0000];

            let (e0, e1) = select_endpoints_2subset_4x4(tile, p01, p23, slot, min_c, max_c);
            let _ = alpha_msb;

            let mut err = 0i32;
            let sub_masks = [PART_SUB0_BITMASK[slot], !PART_SUB0_BITMASK[slot]];
            let mut aborted = false;
            for s in 0..2 {
                let mut pal = [0u32; 8];
                let p0 = get_pbit(e0[s], 6, 0);
                let p1 = get_pbit(e1[s], 6, 0);
                let q0 = quantize_rgba(e0[s], 6, 0, p0) & 0x00ff_ffff;
                let q1 = quantize_rgba(e1[s], 6, 0, p1) & 0x00ff_ffff;
                pal[0] = q0;
                pal[7] = q1;
                for j in 1..7 {
                    pal[j] = interpolate_rgba(q0, q1, WEIGHTS_3BIT[j]) & 0x00ff_ffff;
                }
                let pal0123 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal.as_ptr().cast()));
                let pal4567 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal.as_ptr().add(4).cast()));
                let mut m = sub_masks[s];
                while m != 0 {
                    let k = m.trailing_zeros() as usize;
                    m &= m - 1;
                    let c = tile[k] & 0x00ff_ffff;
                    err += min_pal8_dist_and_idx(c, pal0123, pal4567).1;
                }
                if err >= best_err {
                    aborted = true;
                    break;
                }
                let _ = sub_masks[s];
            }

            if !aborted && err < best_err {
                best_err = err;
                best_p = partition;
                best_e0 = e0;
                best_e1 = e1;
            }
        }

        (best_p, best_e0, best_e1)
    }

    #[target_feature(enable = "avx2")]
    pub(super) unsafe fn encode_mode_indices_4x4(
        color_indices: &mut [u8; 16],
        tile: &[u32; 16],
        keep_c: u32,
        pal_c: &[[u32; 16]; 2],
        color_idx_count: usize,
        subset_count: usize,
        partition: usize,
    ) {
        if subset_count == 1 {
            if color_idx_count == 4 {
                let pal0123 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().cast()));
                for i in 0..16 {
                    color_indices[i] = min_pal4_idx(tile[i] & keep_c, pal0123);
                }
            } else if color_idx_count == 8 {
                let pal0123 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().cast()));
                let pal4567 =
                    _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().add(4).cast()));
                for i in 0..16 {
                    color_indices[i] = min_pal8_dist_and_idx(tile[i] & keep_c, pal0123, pal4567).0;
                }
            } else {
                let p0 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().cast()));
                let p1 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().add(4).cast()));
                let p2 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().add(8).cast()));
                let p3 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().add(12).cast()));
                for i in 0..16 {
                    let c = tile[i] & keep_c;
                    let (i0, e0) = min_pal8_dist_and_idx(c, p0, p1);
                    let (i1, e1) = min_pal8_dist_and_idx(c, p2, p3);
                    color_indices[i] = if e1 < e0 { 8 + i1 } else { i0 };
                }
            }
            return;
        }

        let part = &PARTITION_2SUBSET[partition];
        if color_idx_count == 4 {
            let p0 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().cast()));
            let p1 = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[1].as_ptr().cast()));
            for i in 0..16 {
                let s = part[i] as usize;
                color_indices[i] = min_pal4_idx(tile[i] & keep_c, if s == 0 { p0 } else { p1 });
            }
        } else {
            let p0a = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().cast()));
            let p0b = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[0].as_ptr().add(4).cast()));
            let p1a = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[1].as_ptr().cast()));
            let p1b = _mm256_cvtepu8_epi16(_mm_loadu_si128(pal_c[1].as_ptr().add(4).cast()));
            for i in 0..16 {
                let s = part[i] as usize;
                color_indices[i] = if s == 0 {
                    min_pal8_dist_and_idx(tile[i] & keep_c, p0a, p0b).0
                } else {
                    min_pal8_dist_and_idx(tile[i] & keep_c, p1a, p1b).0
                };
            }
        }
    }
}

#[inline(always)]
fn has_avx2() -> bool {
    #[cfg(target_arch = "x86_64")]
    {
        std::arch::is_x86_feature_detected!("avx2")
    }
    #[cfg(not(target_arch = "x86_64"))]
    {
        false
    }
}

#[derive(Default)]
struct BitWriter128 {
    bits: u128,
    offset: u32,
}

impl BitWriter128 {
    #[inline(always)]
    fn push(&mut self, value: u64, count: u32) {
        if count > 0 {
            let mask = (1u128 << count) - 1;
            self.bits |= ((value as u128) & mask) << self.offset;
            self.offset += count;
        }
    }
}

fn encode_mode_fast_with_endpoints(
    cfg: (usize, usize, usize),
    tile: &[u32; 16],
    dims: (usize, usize),
    pre_min_max: (u32, u32),
    pre_2subset: Option<([u32; 2], [u32; 2])>,
    use_avx2: bool,
) -> [u8; 16] {
    let (mode, partition, index_mode) = cfg;
    let (w, h) = dims;
    let mp = &MODE_PARAMS[mode];
    let subset_count = mp.subset_count;
    let separate_alpha = mp.alpha_index_bits != 0;
    let mut alpha_mask = if separate_alpha { 0xff00_0000u32 } else { 0u32 };
    if index_mode != 0 {
        alpha_mask = !alpha_mask;
    }

    let mut e0 = [0u32; 2];
    let mut e1 = [0u32; 2];
    let tile_count = w * h;

    if subset_count == 1 {
        let (min_c, max_c) = pre_min_max;
        let mask1 = !alpha_mask;
        let inv1 = !mask1;
        let (c0, c1) = select_endpoints_fast_1subset(tile, tile_count, min_c | inv1, max_c | inv1);
        e0[0] = (e0[0] & inv1) | (c0 & mask1);
        e1[0] = (e1[0] & inv1) | (c1 & mask1);

        if separate_alpha {
            let mask2 = alpha_mask;
            let inv2 = !mask2;
            let (a0, a1) =
                select_endpoints_fast_1subset(tile, tile_count, min_c | inv2, max_c | inv2);
            e0[0] = (e0[0] & inv2) | (a0 & mask2);
            e1[0] = (e1[0] & inv2) | (a1 & mask2);
        }
    } else {
        let inv = if mp.alpha_depth == 0 { 0xff00_0000 } else { 0 };
        let write_mask = !inv;
        let (c0, c1) = if let Some(pair) = pre_2subset {
            pair
        } else {
            let (mut min_c, mut max_c) = min_max_2subset(partition, tile, w, h);
            min_c[0] |= inv;
            min_c[1] |= inv;
            max_c[0] |= inv;
            max_c[1] |= inv;
            select_endpoints_fast_2subset(tile, w, h, partition, &min_c, &max_c)
        };
        e0[0] = (e0[0] & inv) | (c0[0] & write_mask);
        e0[1] = (e0[1] & inv) | (c0[1] & write_mask);
        e1[0] = (e1[0] & inv) | (c1[0] & write_mask);
        e1[1] = (e1[1] & inv) | (c1[1] & write_mask);
    }

    let mut pbits = [0i32; 4];
    for (i, pb) in pbits[..mp.p_bits].iter_mut().enumerate() {
        *pb = if mp.p_bits == subset_count {
            get_pbit(e0[i], mp.color_depth, mp.alpha_depth)
        } else {
            let sub = i >> 1;
            let color = if (i & 1) == 0 { e0[sub] } else { e1[sub] };
            get_pbit(color, mp.color_depth, mp.alpha_depth)
        };
    }

    let weights_for = |bits: usize| -> &'static [i32] {
        match bits {
            2 => &WEIGHTS_2BIT,
            3 => &WEIGHTS_3BIT,
            _ => &WEIGHTS_4BIT,
        }
    };

    let color_weights = weights_for(mp.color_index_bits);
    let color_idx_count = 1usize << mp.color_index_bits;
    let keep_c = if mp.alpha_depth == 0 {
        0x00ff_ffff
    } else {
        !alpha_mask
    };

    let mut color_indices = [0u8; 16];
    let mut pal_c = [[0u32; 16]; 2];
    for s in 0..subset_count {
        let (pb0, pb1) = if mp.p_bits == 0 {
            (-1, -1)
        } else if mp.p_bits == subset_count {
            (pbits[s], pbits[s])
        } else {
            (pbits[s * 2], pbits[s * 2 + 1])
        };
        build_palette_masked(
            (e0[s], e1[s]),
            (pb0, pb1),
            (mp.color_depth, mp.alpha_depth),
            alpha_mask,
            color_weights,
            &mut pal_c[s][..color_idx_count],
        );
    }

    #[cfg(target_arch = "x86_64")]
    if use_avx2 && w == 4 && h == 4 {
        // SAFETY: `use_avx2` checked `is_x86_feature_detected!("avx2")`, and w == 4, h == 4.
        unsafe {
            simd_avx2::encode_mode_indices_4x4(
                &mut color_indices,
                tile,
                keep_c,
                &pal_c,
                color_idx_count,
                subset_count,
                partition,
            );
        }
    } else {
        let mut i = 0;
        for ty in 0..h {
            for tx in 0..w {
                let off = ty * 4 + tx;
                let s = if subset_count == 1 {
                    0
                } else {
                    PARTITION_2SUBSET[partition][off] as usize
                };
                color_indices[off] =
                    find_best_index_scalar(tile[i] & keep_c, &pal_c[s], color_idx_count).0;
                i += 1;
            }
        }
    }
    #[cfg(not(target_arch = "x86_64"))]
    {
        let _ = use_avx2;
        let mut i = 0;
        for ty in 0..h {
            for tx in 0..w {
                let off = ty * 4 + tx;
                let s = if subset_count == 1 {
                    0
                } else {
                    PARTITION_2SUBSET[partition][off] as usize
                };
                color_indices[off] =
                    find_best_index_scalar(tile[i] & keep_c, &pal_c[s], color_idx_count).0;
                i += 1;
            }
        }
    }

    let mut alpha_indices = [0u8; 16];
    let alpha_idx_count = 1usize << mp.alpha_index_bits;
    if separate_alpha {
        let alpha_weights = weights_for(mp.alpha_index_bits);
        let keep_a = if mp.alpha_depth == 0 {
            0x00ff_ffff
        } else {
            alpha_mask
        };
        let mut pal_a = [0u32; 16];
        build_palette_masked(
            (e0[0], e1[0]),
            (-1, -1),
            (mp.color_depth, mp.alpha_depth),
            !alpha_mask,
            alpha_weights,
            &mut pal_a[..alpha_idx_count],
        );
        #[cfg(target_arch = "x86_64")]
        if use_avx2 && w == 4 && h == 4 {
            // SAFETY: `use_avx2` guarantees AVX2 support on x86_64.
            unsafe {
                for off in 0..16 {
                    alpha_indices[off] =
                        simd_avx2::find_best_index(tile[off] & keep_a, &pal_a, alpha_idx_count);
                }
            }
        } else {
            for ty in 0..h {
                for tx in 0..w {
                    let off = ty * 4 + tx;
                    alpha_indices[off] =
                        find_best_index_scalar(tile[ty * w + tx] & keep_a, &pal_a, alpha_idx_count)
                            .0;
                }
            }
        }
        #[cfg(not(target_arch = "x86_64"))]
        for ty in 0..h {
            for tx in 0..w {
                let off = ty * 4 + tx;
                alpha_indices[off] =
                    find_best_index_scalar(tile[ty * w + tx] & keep_a, &pal_a, alpha_idx_count).0;
            }
        }
    }

    let fixup = if subset_count == 1 {
        0
    } else {
        FIXUP_2SUBSET[partition]
    };
    let mut color_swap = [false; 2];
    color_swap[0] = color_indices[0] >= (color_idx_count as u8 >> 1);
    if subset_count == 2 {
        color_swap[1] = color_indices[fixup] >= (color_idx_count as u8 >> 1);
    }
    let alpha_swap = separate_alpha && alpha_indices[0] >= (alpha_idx_count as u8 >> 1);

    let mut bw = BitWriter128::default();
    bw.push(1u64 << mode, (mode + 1) as u32);
    bw.push(partition as u64, mp.partition_bits);
    bw.push(0, mp.rotation_bits);
    bw.push(index_mode as u64, mp.index_mode_bits);

    for comp in 0..3usize {
        for s in 0..subset_count {
            let c0 = ((e0[s] >> (comp * 8)) & 0xff) as u8;
            let c1 = ((e1[s] >> (comp * 8)) & 0xff) as u8;
            let (pb0, pb1) = if mp.p_bits == 0 {
                (-1, -1)
            } else if mp.p_bits == subset_count {
                (pbits[s], pbits[s])
            } else {
                (pbits[s * 2], pbits[s * 2 + 1])
            };
            let swap = if index_mode == 0 {
                color_swap[s]
            } else {
                alpha_swap
            };
            if swap {
                bw.push(
                    quantize_component(c1, mp.color_depth, pb1) as u64,
                    mp.color_depth as u32,
                );
                bw.push(
                    quantize_component(c0, mp.color_depth, pb0) as u64,
                    mp.color_depth as u32,
                );
            } else {
                bw.push(
                    quantize_component(c0, mp.color_depth, pb0) as u64,
                    mp.color_depth as u32,
                );
                bw.push(
                    quantize_component(c1, mp.color_depth, pb1) as u64,
                    mp.color_depth as u32,
                );
            }
        }
    }

    if mp.alpha_depth != 0 {
        for s in 0..subset_count {
            let a0 = (e0[s] >> 24) as u8;
            let a1 = (e1[s] >> 24) as u8;
            let (pb0, pb1) = if mp.p_bits == 0 {
                (-1, -1)
            } else if mp.p_bits == subset_count {
                (pbits[s], pbits[s])
            } else {
                (pbits[s * 2], pbits[s * 2 + 1])
            };
            let swap = if separate_alpha && index_mode == 0 {
                alpha_swap
            } else {
                color_swap[s]
            };
            if swap {
                bw.push(
                    quantize_component(a1, mp.alpha_depth, pb1) as u64,
                    mp.alpha_depth as u32,
                );
                bw.push(
                    quantize_component(a0, mp.alpha_depth, pb0) as u64,
                    mp.alpha_depth as u32,
                );
            } else {
                bw.push(
                    quantize_component(a0, mp.alpha_depth, pb0) as u64,
                    mp.alpha_depth as u32,
                );
                bw.push(
                    quantize_component(a1, mp.alpha_depth, pb1) as u64,
                    mp.alpha_depth as u32,
                );
            }
        }
    }

    for &pb in &pbits[..mp.p_bits] {
        bw.push(pb as u64, 1);
    }

    for off in 0..16usize {
        let s = if subset_count == 1 {
            0
        } else {
            PARTITION_2SUBSET[partition][off] as usize
        };
        let mut idx = color_indices[off];
        if color_swap[s] {
            idx ^= (color_idx_count - 1) as u8;
        }
        let fix = if s == 0 { 0 } else { fixup };
        let bits = if off == fix {
            mp.color_index_bits - 1
        } else {
            mp.color_index_bits
        };
        bw.push(idx as u64, bits as u32);
    }

    if separate_alpha {
        for (off, &raw_idx) in alpha_indices.iter().enumerate() {
            let mut idx = raw_idx;
            if alpha_swap {
                idx ^= (alpha_idx_count - 1) as u8;
            }
            let bits = if off == 0 {
                mp.alpha_index_bits - 1
            } else {
                mp.alpha_index_bits
            };
            bw.push(idx as u64, bits as u32);
        }
    }

    bw.bits.to_le_bytes()
}

/// Opaque runtime ISA token proving verified CPU feature support for BC7 encoding.
#[derive(Clone, Copy)]
pub struct Bc7Isa {
    avx2: bool,
}

impl Bc7Isa {
    /// Detects runtime CPU ISA support for BC7 tile encoding.
    #[inline]
    pub fn detect() -> Self {
        Self { avx2: has_avx2() }
    }
}

/// Encodes one packed `w x h` tile (`1 <= w <= 4`, `1 <= h <= 4`) using `EncodeFast` heuristics.
#[inline]
pub fn encode_bc7_tile_fast(tile: &[u32; 16], w: usize, h: usize) -> [u8; 16] {
    encode_bc7_tile_fast_with_isa(tile, w, h, Bc7Isa::detect())
}

/// Encodes one packed `w x h` tile using a runtime-verified ISA capability token.
#[inline(always)]
pub fn encode_bc7_tile_fast_with_isa(
    tile: &[u32; 16],
    w: usize,
    h: usize,
    isa: Bc7Isa,
) -> [u8; 16] {
    encode_bc7_tile_fast_inner(tile, w, h, isa.avx2)
}

#[inline(always)]
fn encode_bc7_tile_fast_inner(tile: &[u32; 16], w: usize, h: usize, use_avx2: bool) -> [u8; 16] {
    let count = w * h;
    #[cfg(target_arch = "x86_64")]
    let (min_c, max_c) = if use_avx2 && w == 4 && h == 4 {
        // SAFETY: `use_avx2` checked `is_x86_feature_detected!("avx2")`.
        unsafe { simd_avx2::min_max_1subset_4x4(tile) }
    } else {
        min_max_1subset(tile, count)
    };
    #[cfg(not(target_arch = "x86_64"))]
    let (min_c, max_c) = min_max_1subset(tile, count);

    let min_a = (min_c >> 24) as u8;
    let max_a = (max_c >> 24) as u8;
    let variance = sq_diff_u32(min_c, max_c);

    let alpha_not_one = min_a != 255 || max_a != 255;
    let selected_mode;
    let mut index_mode = 0usize;

    if alpha_not_one {
        if min_a == max_a {
            selected_mode = if variance > MIN_COLOR_VARIANCE_FOR_MODE_CHANGE {
                7
            } else {
                6
            };
        } else if variance > MIN_COLOR_VARIANCE_FOR_MODE_CHANGE {
            let mut unique_rgb = [0u32; 16];
            let mut unique_a = [0u32; 16];
            let mut rgb_cnt = 0usize;
            let mut a_cnt = 0usize;
            for &c in &tile[..count] {
                let rgb = c & 0x00ff_ffff;
                if !unique_rgb[..rgb_cnt].contains(&rgb) {
                    unique_rgb[rgb_cnt] = rgb;
                    rgb_cnt += 1;
                }
                let a = c & 0xff00_0000;
                if !unique_a[..a_cnt].contains(&a) {
                    unique_a[a_cnt] = a;
                    a_cnt += 1;
                }
            }
            selected_mode = 4;
            index_mode = usize::from(rgb_cnt > a_cnt);
        } else {
            selected_mode = 5;
        }
    } else if variance > MIN_COLOR_VARIANCE_FOR_MODE_CHANGE {
        selected_mode = 1;
    } else {
        selected_mode = 6;
    }

    let mut selected_partition = 0usize;
    let mut pre_2subset = None;
    if selected_mode == 1 || selected_mode == 7 {
        #[cfg(target_arch = "x86_64")]
        if use_avx2 && w == 4 && h == 4 {
            // SAFETY: `use_avx2` guarantees AVX2 support and tile has 16 pixels.
            let (p, e0, e1) = unsafe { simd_avx2::get_best_partition_and_endpoints_4x4(tile) };
            selected_partition = p;
            if selected_mode == 1 {
                pre_2subset = Some((e0, e1));
            }
        } else {
            let mut best_err = i32::MAX;
            let mut best_pair = ([0u32; 2], [0u32; 2]);
            for &p in &MOST_FREQUENT_PARTITIONS {
                let (err, e0, e1) = get_partition_error_fast_scalar(tile, w, h, p, best_err);
                if err < best_err {
                    best_err = err;
                    selected_partition = p;
                    best_pair = (e0, e1);
                }
            }
            if selected_mode == 1 {
                pre_2subset = Some(best_pair);
            }
        }
        #[cfg(not(target_arch = "x86_64"))]
        {
            let mut best_err = i32::MAX;
            let mut best_pair = ([0u32; 2], [0u32; 2]);
            for &p in &MOST_FREQUENT_PARTITIONS {
                let (err, e0, e1) = get_partition_error_fast_scalar(tile, w, h, p, best_err);
                if err < best_err {
                    best_err = err;
                    selected_partition = p;
                    best_pair = (e0, e1);
                }
            }
            if selected_mode == 1 {
                pre_2subset = Some(best_pair);
            }
        }
    }

    encode_mode_fast_with_endpoints(
        (selected_mode, selected_partition, index_mode),
        tile,
        (w, h),
        (min_c, max_c),
        pre_2subset,
        use_avx2,
    )
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Bc7EncError {
    InvalidDimensions,
    BufferTooSmall,
}

#[derive(Clone, Copy)]
pub struct Bc7Extent {
    pub width: usize,
    pub height: usize,
    pub depth: usize,
    pub levels: usize,
    pub layers: usize,
}

pub fn query_bc7_encoded_size(extent: Bc7Extent) -> Option<usize> {
    if extent.width == 0
        || extent.height == 0
        || extent.depth == 0
        || extent.levels == 0
        || extent.layers == 0
    {
        return None;
    }
    let mut size = 0usize;
    let mut w = extent.width;
    let mut h = extent.height;
    let mut d = extent.depth;
    for _ in 0..extent.levels {
        let wb = w.div_ceil(4);
        let hb = h.div_ceil(4);
        size = size.checked_add(
            wb.checked_mul(hb)?
                .checked_mul(16)?
                .checked_mul(d)?
                .checked_mul(extent.layers)?,
        )?;
        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }
    Some(size)
}

pub fn query_rgba8_input_size(extent: Bc7Extent) -> Option<usize> {
    if extent.width == 0
        || extent.height == 0
        || extent.depth == 0
        || extent.levels == 0
        || extent.layers == 0
    {
        return None;
    }
    let mut size = 0usize;
    let mut w = extent.width;
    let mut h = extent.height;
    let mut d = extent.depth;
    for _ in 0..extent.levels {
        size = size.checked_add(
            w.checked_mul(h)?
                .checked_mul(4)?
                .checked_mul(d)?
                .checked_mul(extent.layers)?,
        )?;
        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }
    Some(size)
}

fn encode_bc7_block_rows(
    src_slice: &[u8],
    dst_rows: &mut [u8],
    dims: (usize, usize),
    y_block_start: usize,
    row_count: usize,
    w_blocks: usize,
    use_avx2: bool,
) {
    let (width, height) = dims;
    let row_dst_bytes = w_blocks * 16;
    let src_stride = width * 4;
    let full_row_blocks = width / 4;

    for r in 0..row_count {
        let y_block = y_block_start + r;
        let y0 = y_block * 4;
        let bh = (height - y0).min(4);
        let dst_row = &mut dst_rows[r * row_dst_bytes..(r + 1) * row_dst_bytes];

        if bh == 4 {
            let row0 = y0 * src_stride;
            let row1 = row0 + src_stride;
            let row2 = row1 + src_stride;
            let row3 = row2 + src_stride;

            for xb in 0..full_row_blocks {
                let x_byte = xb * 16;
                let mut tile = [0u32; 16];
                // SAFETY: `tile` is `[u32; 16]` (64 bytes, 4-byte aligned); copying 4 16-byte spans
                // from `src_slice` is in-bounds because `xb < width / 4` and `y0 + 3 < height`.
                unsafe {
                    let dst_bytes = tile.as_mut_ptr().cast::<u8>();
                    std::ptr::copy_nonoverlapping(
                        src_slice.as_ptr().add(row0 + x_byte),
                        dst_bytes,
                        16,
                    );
                    std::ptr::copy_nonoverlapping(
                        src_slice.as_ptr().add(row1 + x_byte),
                        dst_bytes.add(16),
                        16,
                    );
                    std::ptr::copy_nonoverlapping(
                        src_slice.as_ptr().add(row2 + x_byte),
                        dst_bytes.add(32),
                        16,
                    );
                    std::ptr::copy_nonoverlapping(
                        src_slice.as_ptr().add(row3 + x_byte),
                        dst_bytes.add(48),
                        16,
                    );
                }
                #[cfg(target_endian = "big")]
                for px in &mut tile {
                    *px = px.to_le();
                }
                let block = encode_bc7_tile_fast_inner(&tile, 4, 4, use_avx2);
                dst_row[xb * 16..xb * 16 + 16].copy_from_slice(&block);
            }

            if full_row_blocks < w_blocks {
                let xb = full_row_blocks;
                let bw = width - xb * 4;
                let mut tile = [0u32; 16];
                for ty in 0..4 {
                    let row_base = (y0 + ty) * src_stride + xb * 16;
                    for tx in 0..bw {
                        let p = row_base + tx * 4;
                        tile[ty * bw + tx] = u32::from_le_bytes([
                            src_slice[p],
                            src_slice[p + 1],
                            src_slice[p + 2],
                            src_slice[p + 3],
                        ]);
                    }
                }
                let block = encode_bc7_tile_fast_inner(&tile, bw, 4, use_avx2);
                dst_row[xb * 16..xb * 16 + 16].copy_from_slice(&block);
            }
        } else {
            for xb in 0..w_blocks {
                let x0 = xb * 4;
                let bw = (width - x0).min(4);
                let mut tile = [0u32; 16];
                for ty in 0..bh {
                    let row_base = (y0 + ty) * src_stride + x0 * 4;
                    for tx in 0..bw {
                        let p = row_base + tx * 4;
                        tile[ty * bw + tx] = u32::from_le_bytes([
                            src_slice[p],
                            src_slice[p + 1],
                            src_slice[p + 2],
                            src_slice[p + 3],
                        ]);
                    }
                }
                let block = encode_bc7_tile_fast_inner(&tile, bw, bh, use_avx2);
                dst_row[xb * 16..xb * 16 + 16].copy_from_slice(&block);
            }
        }
    }
}

struct Bc7ChunkJob<'a> {
    src_slice: &'a [u8],
    dst_rows: &'a mut [u8],
    width: usize,
    height: usize,
    y_block_start: usize,
    row_count: usize,
    w_blocks: usize,
}

pub fn encode_bc7_surface(
    src: &[u8],
    dst: &mut [u8],
    extent: Bc7Extent,
) -> Result<(), Bc7EncError> {
    let req_src = query_rgba8_input_size(extent).ok_or(Bc7EncError::InvalidDimensions)?;
    let req_dst = query_bc7_encoded_size(extent).ok_or(Bc7EncError::InvalidDimensions)?;
    if src.len() < req_src || dst.len() < req_dst {
        return Err(Bc7EncError::BufferTooSmall);
    }

    let use_avx2 = has_avx2();
    const ROWS_PER_JOB: usize = 4;

    if extent.levels == 1 && extent.layers == 1 && extent.depth == 1 {
        let wb = extent.width.div_ceil(4);
        let hb = extent.height.div_ceil(4);
        let row_dst_bytes = wb * 16;
        let chunk_dst_bytes = row_dst_bytes * ROWS_PER_JOB;
        let total_blocks = wb * hb;
        let s_slice = &src[..req_src];
        let d_slice = &mut dst[..req_dst];

        #[cfg(feature = "parallel")]
        if total_blocks >= 64 {
            d_slice
                .par_chunks_mut(chunk_dst_bytes)
                .enumerate()
                .for_each(|(c_idx, d_chunk)| {
                    let yb = c_idx * ROWS_PER_JOB;
                    let row_count = (hb - yb).min(ROWS_PER_JOB);
                    encode_bc7_block_rows(
                        s_slice,
                        d_chunk,
                        (extent.width, extent.height),
                        yb,
                        row_count,
                        wb,
                        use_avx2,
                    );
                });
            return Ok(());
        }

        for (c_idx, d_chunk) in d_slice.chunks_mut(chunk_dst_bytes).enumerate() {
            let yb = c_idx * ROWS_PER_JOB;
            let row_count = (hb - yb).min(ROWS_PER_JOB);
            encode_bc7_block_rows(
                s_slice,
                d_chunk,
                (extent.width, extent.height),
                yb,
                row_count,
                wb,
                use_avx2,
            );
        }
        return Ok(());
    }

    let mut jobs: Vec<Bc7ChunkJob<'_>> = Vec::new();
    let mut s_rest = &src[..req_src];
    let mut d_rest = &mut dst[..req_dst];

    let mut w = extent.width;
    let mut h = extent.height;
    let mut d = extent.depth;
    for _ in 0..extent.levels {
        let wb = w.div_ceil(4);
        let hb = h.div_ceil(4);
        let slice_src_bytes = w * h * 4;
        let row_dst_bytes = wb * 16;
        let slice_dst_bytes = hb * row_dst_bytes;
        let chunk_dst_bytes = row_dst_bytes * ROWS_PER_JOB;

        for _ in 0..(extent.layers * d) {
            let (s_slice, s_next) = s_rest.split_at(slice_src_bytes);
            let (d_slice, d_next) = d_rest.split_at_mut(slice_dst_bytes);
            s_rest = s_next;
            d_rest = d_next;

            for (c_idx, d_chunk) in d_slice.chunks_mut(chunk_dst_bytes).enumerate() {
                let yb = c_idx * ROWS_PER_JOB;
                let row_count = (hb - yb).min(ROWS_PER_JOB);
                jobs.push(Bc7ChunkJob {
                    src_slice: s_slice,
                    dst_rows: d_chunk,
                    width: w,
                    height: h,
                    y_block_start: yb,
                    row_count,
                    w_blocks: wb,
                });
            }
        }

        w = (w >> 1).max(1);
        h = (h >> 1).max(1);
        d = (d >> 1).max(1);
    }

    let total_blocks: usize = jobs.iter().map(|j| j.w_blocks * j.row_count).sum();
    #[cfg(feature = "parallel")]
    if total_blocks >= 64 {
        jobs.into_par_iter().for_each(|j| {
            encode_bc7_block_rows(
                j.src_slice,
                j.dst_rows,
                (j.width, j.height),
                j.y_block_start,
                j.row_count,
                j.w_blocks,
                use_avx2,
            );
        });
        return Ok(());
    }

    for j in jobs {
        encode_bc7_block_rows(
            j.src_slice,
            j.dst_rows,
            (j.width, j.height),
            j.y_block_start,
            j.row_count,
            j.w_blocks,
            use_avx2,
        );
    }
    Ok(())
}

#[cfg(test)]
mod bc7_enc_simd_tests {
    use super::*;

    #[test]
    fn avx2_matches_scalar_across_modes_1_4_5_6_7() {
        let cases: [(&str, [u32; 16]); 5] = [
            // Mode 1: high variance, opaque
            (
                "mode1",
                [
                    0xff10_2030,
                    0xff40_5060,
                    0xffd0_e0f0,
                    0xff90_8070,
                    0xff11_2233,
                    0xff44_5566,
                    0xffcc_ddee,
                    0xff88_99aa,
                    0xff05_1525,
                    0xff35_4555,
                    0xffe5_d5c5,
                    0xff75_6555,
                    0xff22_1100,
                    0xff66_5544,
                    0xffff_eeff,
                    0xffaa_bbcc,
                ],
            ),
            // Mode 4: high variance, varying alpha
            (
                "mode4",
                [
                    0x1010_2030,
                    0x2040_5060,
                    0x30d0_e0f0,
                    0x4090_8070,
                    0x5011_2233,
                    0x6044_5566,
                    0x70cc_ddee,
                    0x8088_99aa,
                    0x9005_1525,
                    0xa035_4555,
                    0xb0e5_d5c5,
                    0xc075_6555,
                    0xd022_1100,
                    0xe066_5544,
                    0xf0ff_eeff,
                    0xffaa_bbcc,
                ],
            ),
            // Mode 5: low color variance, varying alpha
            (
                "mode5",
                [
                    0x1080_8080,
                    0x3082_8180,
                    0x5084_8281,
                    0x7081_8082,
                    0x9080_8181,
                    0xb083_8280,
                    0xd081_8382,
                    0xff82_8081,
                    0x2080_8280,
                    0x4081_8181,
                    0x6083_8082,
                    0x8082_8280,
                    0xa080_8182,
                    0xc081_8080,
                    0xe082_8182,
                    0xf880_8281,
                ],
            ),
            // Mode 6: low variance (<160 across 4x4), opaque (2 distinct colors -> no index tie)
            (
                "mode6",
                [
                    0xff80_8080,
                    0xff85_8483,
                    0xff80_8080,
                    0xff85_8483,
                    0xff85_8483,
                    0xff80_8080,
                    0xff85_8483,
                    0xff80_8080,
                    0xff80_8080,
                    0xff85_8483,
                    0xff80_8080,
                    0xff85_8483,
                    0xff85_8483,
                    0xff80_8080,
                    0xff85_8483,
                    0xff80_8080,
                ],
            ),
            // Mode 7: high variance, constant non-255 alpha
            (
                "mode7",
                [
                    0x8010_2030,
                    0x8040_5060,
                    0x80d0_e0f0,
                    0x8090_8070,
                    0x8011_2233,
                    0x8044_5566,
                    0x80cc_ddee,
                    0x8088_99aa,
                    0x8005_1525,
                    0x8035_4555,
                    0x80e5_d5c5,
                    0x8075_6555,
                    0x8022_1100,
                    0x8066_5544,
                    0x80ff_eeff,
                    0x80aa_bbcc,
                ],
            ),
        ];

        for (label, tile) in cases {
            let scalar = encode_bc7_tile_fast_inner(&tile, 4, 4, false);
            let simd = encode_bc7_tile_fast_inner(&tile, 4, 4, has_avx2());
            assert_eq!(scalar, simd, "SIMD mismatch for {label}");
        }
    }
}
