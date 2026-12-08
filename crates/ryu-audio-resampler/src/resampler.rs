//! Polyphase Sinc FIR Resampler implementation matching Ryubing Audio Renderer.

use crate::lut::*;
#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::*;

#[repr(u8)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ResampleQuality {
    Default = 0,
    High = 1,
    Low = 2,
}

impl From<u8> for ResampleQuality {
    fn from(val: u8) -> Self {
        match val {
            1 => ResampleQuality::High,
            2 => ResampleQuality::Low,
            _ => ResampleQuality::Default,
        }
    }
}

#[inline(always)]
fn get_default_parameters(ratio: f32) -> &'static [f32; 512] {
    if ratio <= 1.0 {
        &NORMAL_LUT_1
    } else if ratio > 1.333313 {
        &NORMAL_LUT_0
    } else {
        &NORMAL_LUT_2
    }
}

#[inline(always)]
fn get_high_parameters(ratio: f32) -> &'static [f32; 1024] {
    if ratio <= 1.0 {
        &HIGH_LUT_1
    } else if ratio > 1.333313 {
        &HIGH_LUT_0
    } else {
        &HIGH_LUT_2
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
fn simd_max_advance(frac: f32, n: usize, ratio: f32) -> Option<usize> {
    if !frac.is_finite() || !ratio.is_finite() || frac < 0.0 || ratio < 0.0 {
        return None;
    }
    let adv = (frac as f64) + (n as f64) * (ratio as f64);
    let max_safe = (isize::MAX as usize / 2) as f64;
    if !adv.is_finite() || adv < 0.0 || adv > max_safe {
        return None;
    }
    (adv.ceil() as usize).checked_add(8)
}

/// Resamples 16-bit PCM input to 32-bit floating point output using 4-tap polyphase sinc filter.
pub fn resample_default(
    output: &mut [f32],
    input: &[i16],
    ratio: f32,
    fraction: &mut f32,
    sample_count: usize,
) {
    let parameters = get_default_parameters(ratio);
    let n = sample_count.min(output.len());
    if n == 0 {
        return;
    }

    let mut input_idx = 0usize;
    let mut frac = *fraction;
    if !frac.is_finite() || !ratio.is_finite() || frac < 0.0 || ratio <= 0.0 {
        return;
    }
    let mut i = 0usize;

    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("sse4.1") && n >= 4 {
        if ratio == 1.0 && frac == 0.0 && input.len() >= n + 4 {
            // SAFETY: SSE4.1 is verified and `input.len() >= n + 4` covers all 4-wide loads.
            unsafe {
                resample_default_unit_ratio_sse41(
                    output.as_mut_ptr(),
                    input.as_ptr(),
                    parameters.as_ptr(),
                    &mut input_idx,
                    &mut i,
                    n,
                );
            }
        } else if let Some(max_advance) = simd_max_advance(frac, n, ratio) {
            if input.len() >= max_advance {
                // SAFETY: SSE4.1 is verified, `input.len() >= max_advance` covers all `input_idx + 4` loads,
                // and `output.len() >= n`.
                unsafe {
                    resample_default_sse41(
                        output.as_mut_ptr(),
                        input.as_ptr(),
                        parameters.as_ptr(),
                        ratio,
                        &mut frac,
                        &mut input_idx,
                        &mut i,
                        n,
                    );
                }
            }
        }
    }

    while i < n {
        let base_idx = (((frac * 128.0) as usize) & 127) * 4;
        let p = &parameters[base_idx..base_idx + 4];

        let (in0, in1, in2, in3) = if input_idx + 3 < input.len() {
            (
                input[input_idx] as f32,
                input[input_idx + 1] as f32,
                input[input_idx + 2] as f32,
                input[input_idx + 3] as f32,
            )
        } else {
            (
                if input_idx < input.len() {
                    input[input_idx] as f32
                } else {
                    0.0
                },
                if input_idx + 1 < input.len() {
                    input[input_idx + 1] as f32
                } else {
                    0.0
                },
                if input_idx + 2 < input.len() {
                    input[input_idx + 2] as f32
                } else {
                    0.0
                },
                if input_idx + 3 < input.len() {
                    input[input_idx + 3] as f32
                } else {
                    0.0
                },
            )
        };

        output[i] = (in0 * p[0] + in1 * p[1] + in2 * p[2] + in3 * p[3]).round_ties_even();

        frac += ratio;
        let step_int = if frac.is_finite() && frac >= 0.0 && frac < (u32::MAX as f32) {
            frac as usize
        } else {
            0
        };
        input_idx = input_idx.saturating_add(step_int);
        frac -= step_int as f32;
        i += 1;
    }

    *fraction = frac;
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sse4.1")]
unsafe fn resample_default_unit_ratio_sse41(
    out_ptr: *mut f32,
    in_ptr: *const i16,
    param_ptr: *const f32,
    input_idx: &mut usize,
    out_idx: &mut usize,
    n: usize,
) {
    let param = _mm_loadu_ps(param_ptr);
    let mut i = *out_idx;
    while i + 4 <= n {
        let i0 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(i) as *const __m128i
        )));
        let i1 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(i + 1) as *const __m128i
        )));
        let i2 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(i + 2) as *const __m128i
        )));
        let i3 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(i + 3) as *const __m128i
        )));

        let m0 = _mm_mul_ps(i0, param);
        let m1 = _mm_mul_ps(i1, param);
        let m2 = _mm_mul_ps(i2, param);
        let m3 = _mm_mul_ps(i3, param);

        let m01 = _mm_hadd_ps(m0, m1);
        let m23 = _mm_hadd_ps(m2, m3);
        let m0123 = _mm_hadd_ps(m01, m23);

        let rounded = _mm_round_ps::<{ _MM_FROUND_TO_NEAREST_INT | _MM_FROUND_NO_EXC }>(m0123);
        _mm_storeu_ps(out_ptr.add(i), rounded);
        i += 4;
    }

    *input_idx = i;
    *out_idx = i;
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sse4.1")]
#[allow(clippy::too_many_arguments)]
unsafe fn resample_default_sse41(
    out_ptr: *mut f32,
    in_ptr: *const i16,
    param_ptr: *const f32,
    ratio: f32,
    fraction: &mut f32,
    input_idx: &mut usize,
    out_idx: &mut usize,
    n: usize,
) {
    let mut frac = *fraction;
    let mut in_i = *input_idx;
    let mut i = *out_idx;

    while i + 4 <= n {
        let base0 = (((frac * 128.0) as usize) & 127) * 4;
        let idx0 = in_i + (frac as usize);
        frac += ratio;
        in_i += frac as usize;
        frac -= (frac as u32) as f32;

        let base1 = (((frac * 128.0) as usize) & 127) * 4;
        let idx1 = in_i + (frac as usize);
        frac += ratio;
        in_i += frac as usize;
        frac -= (frac as u32) as f32;

        let base2 = (((frac * 128.0) as usize) & 127) * 4;
        let idx2 = in_i + (frac as usize);
        frac += ratio;
        in_i += frac as usize;
        frac -= (frac as u32) as f32;

        let base3 = (((frac * 128.0) as usize) & 127) * 4;
        let idx3 = in_i + (frac as usize);
        frac += ratio;
        in_i += frac as usize;
        frac -= (frac as u32) as f32;

        let p0 = _mm_loadu_ps(param_ptr.add(base0));
        let p1 = _mm_loadu_ps(param_ptr.add(base1));
        let p2 = _mm_loadu_ps(param_ptr.add(base2));
        let p3 = _mm_loadu_ps(param_ptr.add(base3));

        let i0 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(idx0) as *const __m128i
        )));
        let i1 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(idx1) as *const __m128i
        )));
        let i2 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(idx2) as *const __m128i
        )));
        let i3 = _mm_cvtepi32_ps(_mm_cvtepi16_epi32(_mm_loadl_epi64(
            in_ptr.add(idx3) as *const __m128i
        )));

        let m0 = _mm_mul_ps(i0, p0);
        let m1 = _mm_mul_ps(i1, p1);
        let m2 = _mm_mul_ps(i2, p2);
        let m3 = _mm_mul_ps(i3, p3);

        let m01 = _mm_hadd_ps(m0, m1);
        let m23 = _mm_hadd_ps(m2, m3);
        let m0123 = _mm_hadd_ps(m01, m23);

        let rounded = _mm_round_ps::<{ _MM_FROUND_TO_NEAREST_INT | _MM_FROUND_NO_EXC }>(m0123);
        _mm_storeu_ps(out_ptr.add(i), rounded);

        i += 4;
    }

    *fraction = frac;
    *input_idx = in_i;
    *out_idx = i;
}

/// Resamples 16-bit PCM input using 8-tap high quality polyphase sinc filter.
pub fn resample_high(
    output: &mut [f32],
    input: &[i16],
    ratio: f32,
    fraction: &mut f32,
    sample_count: usize,
) {
    let parameters = get_high_parameters(ratio);
    let n = sample_count.min(output.len());
    if n == 0 {
        return;
    }

    let mut input_idx = 0usize;
    let mut frac = *fraction;
    if !frac.is_finite() || !ratio.is_finite() || frac < 0.0 || ratio <= 0.0 {
        return;
    }
    let mut i = 0usize;

    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") {
        if let Some(max_advance) = simd_max_advance(frac, n, ratio) {
            if input.len() >= max_advance {
                // SAFETY: AVX2 is verified and `input.len() >= max_advance` covers all 8-sample loads.
                unsafe {
                    resample_high_avx2(
                        output.as_mut_ptr(),
                        input.as_ptr(),
                        parameters.as_ptr(),
                        ratio,
                        &mut frac,
                        &mut input_idx,
                        &mut i,
                        n,
                    );
                }
            }
        }
    }

    while i < n {
        let base_idx = (((frac * 128.0) as usize) & 127) * 8;
        let p = &parameters[base_idx..base_idx + 8];

        let mut sum = 0.0f32;
        if input_idx + 7 < input.len() {
            for k in 0..8 {
                sum += (input[input_idx + k] as f32) * p[k];
            }
        } else {
            for k in 0..8 {
                let in_val = if input_idx + k < input.len() {
                    input[input_idx + k] as f32
                } else {
                    0.0
                };
                sum += in_val * p[k];
            }
        }

        output[i] = sum.round_ties_even();

        frac += ratio;
        let step_int = if frac.is_finite() && frac >= 0.0 && frac < (u32::MAX as f32) {
            frac as usize
        } else {
            0
        };
        input_idx = input_idx.saturating_add(step_int);
        frac -= step_int as f32;
        i += 1;
    }

    *fraction = frac;
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
#[allow(clippy::too_many_arguments)]
unsafe fn resample_high_avx2(
    out_ptr: *mut f32,
    in_ptr: *const i16,
    param_ptr: *const f32,
    ratio: f32,
    fraction: &mut f32,
    input_idx: &mut usize,
    out_idx: &mut usize,
    n: usize,
) {
    let mut frac = *fraction;
    let mut in_i = *input_idx;

    for i in 0..n {
        let base_idx = (((frac * 128.0) as usize) & 127) * 8;
        let int_in = _mm256_cvtepi16_epi32(_mm_loadu_si128(in_ptr.add(in_i) as *const __m128i));
        let float_in = _mm256_cvtepi32_ps(int_in);
        let param = _mm256_loadu_ps(param_ptr.add(base_idx));
        let dp = _mm256_dp_ps::<0xFF>(float_in, param);
        let mut tmp = [0.0f32; 8];
        _mm256_storeu_ps(tmp.as_mut_ptr(), dp);
        *out_ptr.add(i) = (tmp[0] + tmp[4]).round_ties_even();

        frac += ratio;
        in_i += frac as usize;
        frac -= (frac as u32) as f32;
    }

    *fraction = frac;
    *input_idx = in_i;
    *out_idx = n;
}

/// Fast low-quality nearest-neighbor resampling.
pub fn resample_low(
    output: &mut [f32],
    input: &[i16],
    ratio: f32,
    fraction: &mut f32,
    sample_count: usize,
) {
    let mut input_idx = 0usize;
    let mut frac = *fraction;
    if !frac.is_finite() || !ratio.is_finite() || frac < 0.0 || ratio <= 0.0 {
        return;
    }

    for out in output.iter_mut().take(sample_count) {
        let val = if frac > 1.0 {
            if input_idx + 1 < input.len() {
                input[input_idx + 1]
            } else {
                0
            }
        } else if input_idx < input.len() {
            input[input_idx]
        } else {
            0
        };

        *out = val as f32;

        frac += ratio;
        let step_int = if frac.is_finite() && frac >= 0.0 && frac < (u32::MAX as f32) {
            frac as usize
        } else {
            0
        };
        input_idx = input_idx.saturating_add(step_int);
        frac -= step_int as f32;
    }

    *fraction = frac;
}

/// Unified entry point for audio resampling.
pub fn resample(
    output: &mut [f32],
    input: &[i16],
    ratio: f32,
    fraction: &mut f32,
    sample_count: usize,
    quality: ResampleQuality,
) {
    match quality {
        ResampleQuality::Default => resample_default(output, input, ratio, fraction, sample_count),
        ResampleQuality::High => resample_high(output, input, ratio, fraction, sample_count),
        ResampleQuality::Low => resample_low(output, input, ratio, fraction, sample_count),
    }
}
