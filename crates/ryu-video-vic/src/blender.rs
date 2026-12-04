use crate::ffi::VIC_STATUS_INVALID_ARGUMENT;
use crate::types::{VicColorMatrix, VicPixel, VicRectangle};
#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::*;

#[inline(always)]
fn transform_pixel(src_px: VicPixel, matrix: &VicColorMatrix) -> VicPixel {
    if matrix.matrix_enable != 0 {
        let in_r = src_px.r as i32;
        let in_g = src_px.g as i32;
        let in_b = src_px.b as i32;
        let r_shift = (matrix.r_shift as u32) & 31;

        let mut r = in_r * matrix.coeff00 + in_g * matrix.coeff01 + in_b * matrix.coeff02;
        let mut g = in_r * matrix.coeff10 + in_g * matrix.coeff11 + in_b * matrix.coeff12;
        let mut b = in_r * matrix.coeff20 + in_g * matrix.coeff21 + in_b * matrix.coeff22;

        r >>= r_shift;
        g >>= r_shift;
        b >>= r_shift;

        r += matrix.coeff03;
        g += matrix.coeff13;
        b += matrix.coeff23;

        r >>= 8;
        g >>= 8;
        b >>= 8;

        let cl_r = r.clamp(matrix.clamp_low, matrix.clamp_high);
        let cl_g = g.clamp(matrix.clamp_low, matrix.clamp_high);
        let cl_b = b.clamp(matrix.clamp_low, matrix.clamp_high);

        VicPixel {
            r: cl_r as u16,
            g: cl_g as u16,
            b: cl_b as u16,
            a: src_px.a,
        }
    } else {
        let cl_r = (src_px.r as i32).clamp(matrix.clamp_low, matrix.clamp_high);
        let cl_g = (src_px.g as i32).clamp(matrix.clamp_low, matrix.clamp_high);
        let cl_b = (src_px.b as i32).clamp(matrix.clamp_low, matrix.clamp_high);

        VicPixel {
            r: cl_r as u16,
            g: cl_g as u16,
            b: cl_b as u16,
            a: src_px.a,
        }
    }
}

/// Blends a source surface into destination surface using the specified color matrix and target rectangle.
/// Matches `Blender.BlendOne(dst, src, ref slot, targetRect)`.
///
/// `dst` must hold at least `dst_width * dst_height` pixels and `src` at least
/// `src_width * src_height`; otherwise nothing is written and
/// `Err(VIC_STATUS_INVALID_ARGUMENT)` is returned. The check is done up front, so the serial
/// and the `parallel` path can never index outside the buffers.
#[allow(clippy::too_many_arguments)] // backs the `ryu_vic_blend_surface` C ABI parameter list
pub fn blend_surface(
    dst: &mut [VicPixel],
    dst_width: usize,
    dst_height: usize,
    src: &[VicPixel],
    src_width: usize,
    src_height: usize,
    rect: &VicRectangle,
    matrix: &VicColorMatrix,
) -> Result<(), i32> {
    if dst_width == 0 || dst_height == 0 || src_width == 0 || src_height == 0 {
        return Ok(());
    }

    let dst_needed = dst_width.checked_mul(dst_height);
    let src_needed = src_width.checked_mul(src_height);
    match (dst_needed, src_needed) {
        (Some(d), Some(s)) if dst.len() >= d && src.len() >= s => {}
        _ => return Err(VIC_STATUS_INVALID_ARGUMENT),
    }

    let x1 = rect.x.max(0) as usize;
    let y1 = rect.y.max(0) as usize;
    // Widths/heights larger than i32::MAX clamp to i32::MAX here; that only matters for
    // the min() below, which is bounded by the rectangle anyway.
    let src_w = i32::try_from(src_width).unwrap_or(i32::MAX);
    let src_h = i32::try_from(src_height).unwrap_or(i32::MAX);
    let dst_w = i32::try_from(dst_width).unwrap_or(i32::MAX);
    let dst_h = i32::try_from(dst_height).unwrap_or(i32::MAX);
    let x2 = rect
        .x
        .saturating_add(rect.width)
        .min(src_w)
        .min(dst_w)
        .max(0) as usize;
    let y2 = rect
        .y
        .saturating_add(rect.height)
        .min(src_h)
        .min(dst_h)
        .max(0) as usize;

    if x1 >= x2 || y1 >= y2 {
        return Ok(());
    }

    // Validated above: y2 <= min(src_height, dst_height) and x2 <= min(src_width, dst_width),
    // so every row slice below is in bounds.
    let dst_rows = &mut dst[y1 * dst_width..y2 * dst_width];
    let src_rows = &src[y1 * src_width..y2 * src_width];

    #[cfg(feature = "parallel")]
    {
        if (y2 - y1) >= 64 {
            use rayon::prelude::*;

            dst_rows
                .par_chunks_mut(dst_width)
                .zip(src_rows.par_chunks(src_width))
                .for_each(|(d_row, s_row)| blend_row(&mut d_row[x1..x2], &s_row[x1..x2], matrix));
            return Ok(());
        }
    }

    for (d_row, s_row) in dst_rows
        .chunks_mut(dst_width)
        .zip(src_rows.chunks(src_width))
    {
        blend_row(&mut d_row[x1..x2], &s_row[x1..x2], matrix);
    }

    Ok(())
}

#[inline(always)]
fn blend_row(dst: &mut [VicPixel], src: &[VicPixel], matrix: &VicColorMatrix) {
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") && dst.len() >= 8 && src.len() >= 8 {
        let len = dst.len().min(src.len());
        // SAFETY: AVX2 is detected and both slices contain at least `len` valid `VicPixel`s.
        unsafe {
            blend_row_avx2(dst.as_mut_ptr(), src.as_ptr(), len, matrix);
        }
        return;
    }

    for (d, &s) in dst.iter_mut().zip(src) {
        *d = transform_pixel(s, matrix);
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn blend_row_avx2(
    dst_ptr: *mut VicPixel,
    src_ptr: *const VicPixel,
    len: usize,
    matrix: &VicColorMatrix,
) {
    let v_low = _mm256_set1_epi32(matrix.clamp_low);
    let v_high = _mm256_set1_epi32(matrix.clamp_high);
    let mut i = 0usize;

    if matrix.matrix_enable != 0 {
        let v_c00 = _mm256_set1_epi32(matrix.coeff00);
        let v_c01 = _mm256_set1_epi32(matrix.coeff01);
        let v_c02 = _mm256_set1_epi32(matrix.coeff02);
        let v_c03 = _mm256_set1_epi32(matrix.coeff03);

        let v_c10 = _mm256_set1_epi32(matrix.coeff10);
        let v_c11 = _mm256_set1_epi32(matrix.coeff11);
        let v_c12 = _mm256_set1_epi32(matrix.coeff12);
        let v_c13 = _mm256_set1_epi32(matrix.coeff13);

        let v_c20 = _mm256_set1_epi32(matrix.coeff20);
        let v_c21 = _mm256_set1_epi32(matrix.coeff21);
        let v_c22 = _mm256_set1_epi32(matrix.coeff22);
        let v_c23 = _mm256_set1_epi32(matrix.coeff23);

        let v_rshift = _mm_cvtsi32_si128(((matrix.r_shift as u32) & 31) as i32);

        while i + 8 <= len {
            let mut r_arr = [0i32; 8];
            let mut g_arr = [0i32; 8];
            let mut b_arr = [0i32; 8];
            for k in 0..8 {
                let p = *src_ptr.add(i + k);
                r_arr[k] = p.r as i32;
                g_arr[k] = p.g as i32;
                b_arr[k] = p.b as i32;
            }
            let vr = _mm256_loadu_si256(r_arr.as_ptr() as *const __m256i);
            let vg = _mm256_loadu_si256(g_arr.as_ptr() as *const __m256i);
            let vb = _mm256_loadu_si256(b_arr.as_ptr() as *const __m256i);

            let mut out_r = _mm256_add_epi32(
                _mm256_add_epi32(_mm256_mullo_epi32(vr, v_c00), _mm256_mullo_epi32(vg, v_c01)),
                _mm256_mullo_epi32(vb, v_c02),
            );
            let mut out_g = _mm256_add_epi32(
                _mm256_add_epi32(_mm256_mullo_epi32(vr, v_c10), _mm256_mullo_epi32(vg, v_c11)),
                _mm256_mullo_epi32(vb, v_c12),
            );
            let mut out_b = _mm256_add_epi32(
                _mm256_add_epi32(_mm256_mullo_epi32(vr, v_c20), _mm256_mullo_epi32(vg, v_c21)),
                _mm256_mullo_epi32(vb, v_c22),
            );

            out_r =
                _mm256_srai_epi32::<8>(_mm256_add_epi32(_mm256_sra_epi32(out_r, v_rshift), v_c03));
            out_g =
                _mm256_srai_epi32::<8>(_mm256_add_epi32(_mm256_sra_epi32(out_g, v_rshift), v_c13));
            out_b =
                _mm256_srai_epi32::<8>(_mm256_add_epi32(_mm256_sra_epi32(out_b, v_rshift), v_c23));

            out_r = _mm256_min_epi32(_mm256_max_epi32(out_r, v_low), v_high);
            out_g = _mm256_min_epi32(_mm256_max_epi32(out_g, v_low), v_high);
            out_b = _mm256_min_epi32(_mm256_max_epi32(out_b, v_low), v_high);

            _mm256_storeu_si256(r_arr.as_mut_ptr() as *mut __m256i, out_r);
            _mm256_storeu_si256(g_arr.as_mut_ptr() as *mut __m256i, out_g);
            _mm256_storeu_si256(b_arr.as_mut_ptr() as *mut __m256i, out_b);

            for k in 0..8 {
                let a = (*src_ptr.add(i + k)).a;
                *dst_ptr.add(i + k) = VicPixel {
                    r: r_arr[k] as u16,
                    g: g_arr[k] as u16,
                    b: b_arr[k] as u16,
                    a,
                };
            }
            i += 8;
        }
    }

    while i < len {
        *dst_ptr.add(i) = transform_pixel(*src_ptr.add(i), matrix);
        i += 1;
    }
}
