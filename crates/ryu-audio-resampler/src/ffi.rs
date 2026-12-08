//! C-ABI Foreign Function Interface for Audio Resampling and Hardware ADPCM Decoding.

use crate::adpcm::{
    decode_adpcm, decode_adpcm_sliced, get_adpcm_data_size, get_nibbles_from_sample_count,
    AdpcmLoopContext,
};
use crate::resampler::{resample, ResampleQuality};

pub const AUDIO_STATUS_SUCCESS: i32 = 0;
pub const AUDIO_STATUS_NULL_POINTER: i32 = -1;
pub const AUDIO_STATUS_INVALID_ARGUMENT: i32 = -2;

const TEMP_VOICE_BUFFER_LEN: usize = 0x3F00;
const MAX_COEFF_COUNT: usize = 64;

pub const RYU_AUDIO_RESAMPLER_VERSION: u32 = 0x0001_0001;

const MAX_SAMPLE_RATE_RATIO: f32 = 65536.0;
const MAX_FRACTION: f32 = 1_000_000.0;

/// FFI descriptor for one ADPCM decode-and-resample voice channel in a batched audio quantum.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct RyuAdpcmVoiceJob {
    pub adpcm_offset: u32,
    pub adpcm_len: u32,
    pub coeff_offset: u32,
    pub coeff_count: u32,
    pub initial_nibbles: u32,
    pub sample_count_to_decode: i32,
    pub sample_rate_ratio: f32,
    pub fraction: f32,
    pub out_decoded: i32,
    pub output_buffer_index: u16,
    pub src_quality: u8,
    pub pitch_len: u8,
    pub pitch: [i16; 8],
    pub loop_context: AdpcmLoopContext,
    pub _pad: u16,
}

const _: () = {
    assert!(std::mem::size_of::<RyuAdpcmVoiceJob>() == 64);
    assert!(std::mem::align_of::<RyuAdpcmVoiceJob>() == 4);
    assert!(std::mem::offset_of!(RyuAdpcmVoiceJob, output_buffer_index) == 36);
    assert!(std::mem::offset_of!(RyuAdpcmVoiceJob, pitch) == 40);
    assert!(std::mem::offset_of!(RyuAdpcmVoiceJob, loop_context) == 56);
    assert!(std::mem::offset_of!(RyuAdpcmVoiceJob, _pad) == 62);
};

#[no_mangle]
pub extern "C" fn ryu_audio_resampler_version() -> u32 {
    RYU_AUDIO_RESAMPLER_VERSION
}

/// # Safety
/// This function takes no pointers and has no requirements; it is `unsafe` only because it
/// was originally exported that way.
#[no_mangle]
pub unsafe extern "C" fn ryu_adpcm_get_nibbles_from_sample_count(sample_count: usize) -> usize {
    get_nibbles_from_sample_count(sample_count)
}

/// # Safety
/// This function takes no pointers and has no requirements; it is `unsafe` only because it
/// was originally exported that way.
#[no_mangle]
pub unsafe extern "C" fn ryu_adpcm_get_data_size(sample_count: usize) -> usize {
    get_adpcm_data_size(sample_count)
}

/// # Safety
/// `output` must be valid for writes of `output_len` floats and `input` for reads of
/// `input_len` samples, without overlapping. `fraction_ptr` must point to a valid float that
/// is read and written.
#[no_mangle]
pub unsafe extern "C" fn ryu_audio_resample(
    output: *mut f32,
    output_len: usize,
    input: *const i16,
    input_len: usize,
    ratio: f32,
    fraction_ptr: *mut f32,
    sample_count: i32,
    quality: u8,
) -> i32 {
    if output.is_null() || input.is_null() || fraction_ptr.is_null() {
        return AUDIO_STATUS_NULL_POINTER;
    }
    if sample_count <= 0 || !ratio.is_finite() || ratio <= 0.0 || ratio > MAX_SAMPLE_RATE_RATIO {
        return AUDIO_STATUS_INVALID_ARGUMENT;
    }
    let count = sample_count as usize;
    if output_len < count
        || output_len > (isize::MAX as usize) / std::mem::size_of::<f32>()
        || input_len > (isize::MAX as usize) / std::mem::size_of::<i16>()
    {
        return AUDIO_STATUS_INVALID_ARGUMENT;
    }

    let mut fraction = *fraction_ptr;
    if !fraction.is_finite() || fraction < 0.0 || fraction >= MAX_FRACTION {
        return AUDIO_STATUS_INVALID_ARGUMENT;
    }

    let out_slice = std::slice::from_raw_parts_mut(output, output_len);
    let in_slice = std::slice::from_raw_parts(input, input_len);

    resample(
        out_slice,
        in_slice,
        ratio,
        &mut fraction,
        count,
        ResampleQuality::from(quality),
    );
    *fraction_ptr = fraction;

    AUDIO_STATUS_SUCCESS
}

/// # Safety
/// `output` must be valid for writes of `output_len` samples, `input` for reads of `input_len`
/// bytes and `coefficients` for reads of `coeff_len` values, with `output` overlapping neither
/// of the others. `loop_context` must point to a valid `AdpcmLoopContext` not accessed by
/// anything else during the call.
#[no_mangle]
pub unsafe extern "C" fn ryu_adpcm_decode(
    output: *mut i16,
    output_len: usize,
    input: *const u8,
    input_len: usize,
    start_sample_offset: i32,
    end_sample_offset: i32,
    offset: i32,
    count: i32,
    coefficients: *const i16,
    coeff_len: usize,
    loop_context: *mut AdpcmLoopContext,
) -> i32 {
    if output.is_null() || input.is_null() || coefficients.is_null() || loop_context.is_null() {
        return AUDIO_STATUS_NULL_POINTER;
    }
    if count <= 0 || output_len == 0 || input_len == 0 {
        return 0;
    }
    if output_len > (isize::MAX as usize) / std::mem::size_of::<i16>()
        || input_len > isize::MAX as usize
        || coeff_len > (isize::MAX as usize) / std::mem::size_of::<i16>()
    {
        return AUDIO_STATUS_INVALID_ARGUMENT;
    }

    let out_slice = std::slice::from_raw_parts_mut(output, output_len);
    let in_slice = std::slice::from_raw_parts(input, input_len);
    let coeff_slice = std::slice::from_raw_parts(coefficients, coeff_len);

    decode_adpcm(
        out_slice,
        in_slice,
        start_sample_offset,
        end_sample_offset,
        offset,
        count,
        coeff_slice,
        &mut *loop_context,
    )
}

/// Decodes and resamples a batch of single-wavebuffer ADPCM voice channels into `mix_buffers`
/// in one FFI transition.
///
/// # Safety
/// `mix_buffers` must be valid for reads/writes of `buffer_count * sample_count` floats,
/// `staging_bytes` for reads of `staging_len` bytes, and `jobs` for reads/writes of
/// `job_count` entries, with none of the three ranges overlapping.
#[no_mangle]
pub unsafe extern "C" fn ryu_adpcm_decode_and_resample_batch(
    mix_buffers: *mut f32,
    buffer_count: usize,
    sample_count: usize,
    staging_bytes: *const u8,
    staging_len: usize,
    jobs: *mut RyuAdpcmVoiceJob,
    job_count: usize,
) -> i32 {
    if mix_buffers.is_null() || staging_bytes.is_null() || jobs.is_null() {
        return AUDIO_STATUS_NULL_POINTER;
    }
    if job_count == 0 {
        return AUDIO_STATUS_SUCCESS;
    }
    let Some(total_floats) = buffer_count.checked_mul(sample_count) else {
        return AUDIO_STATUS_INVALID_ARGUMENT;
    };
    if buffer_count == 0
        || sample_count == 0
        || total_floats > (isize::MAX as usize) / std::mem::size_of::<f32>()
        || staging_len > isize::MAX as usize
        || job_count > (isize::MAX as usize) / std::mem::size_of::<RyuAdpcmVoiceJob>()
    {
        return AUDIO_STATUS_INVALID_ARGUMENT;
    }

    let mix_slice = std::slice::from_raw_parts_mut(mix_buffers, total_floats);
    let staging = std::slice::from_raw_parts(staging_bytes, staging_len);
    let job_slice = std::slice::from_raw_parts_mut(jobs, job_count);

    // Pre-validate every job before mutating mix buffers so invalid inputs fail atomically.
    for job in job_slice.iter() {
        let out_idx = job.output_buffer_index as usize;
        let p_len = job.pitch_len as usize;
        let req = job.sample_count_to_decode;
        let c_cnt = job.coeff_count as usize;
        if out_idx >= buffer_count
            || p_len > 8
            || req <= 0
            || c_cnt == 0
            || c_cnt > MAX_COEFF_COUNT
            || !job.sample_rate_ratio.is_finite()
            || job.sample_rate_ratio <= 0.0
            || job.sample_rate_ratio > MAX_SAMPLE_RATE_RATIO
            || !job.fraction.is_finite()
            || job.fraction < 0.0
            || job.fraction >= MAX_FRACTION
        {
            return AUDIO_STATUS_INVALID_ARGUMENT;
        }
        let req_usize = req as usize;
        if p_len + req_usize > TEMP_VOICE_BUFFER_LEN {
            return AUDIO_STATUS_INVALID_ARGUMENT;
        }

        let adpcm_start = job.adpcm_offset as usize;
        let Some(adpcm_end) = adpcm_start.checked_add(job.adpcm_len as usize) else {
            return AUDIO_STATUS_INVALID_ARGUMENT;
        };
        let coeff_start = job.coeff_offset as usize;
        let Some(coeff_end) = c_cnt
            .checked_mul(2)
            .and_then(|b| coeff_start.checked_add(b))
        else {
            return AUDIO_STATUS_INVALID_ARGUMENT;
        };
        if adpcm_end > staging_len || coeff_end > staging_len || job.adpcm_len == 0 {
            return AUDIO_STATUS_INVALID_ARGUMENT;
        }
    }

    let mut temp = [0i16; TEMP_VOICE_BUFFER_LEN];
    let mut coeffs = [0i16; MAX_COEFF_COUNT];

    for job in job_slice.iter_mut() {
        let p_len = job.pitch_len as usize;
        let req = job.sample_count_to_decode as usize;
        let adpcm_start = job.adpcm_offset as usize;
        let adpcm_end = adpcm_start + (job.adpcm_len as usize);
        let coeff_start = job.coeff_offset as usize;
        let c_cnt = job.coeff_count as usize;

        temp[..p_len].copy_from_slice(&job.pitch[..p_len]);

        let c_bytes = &staging[coeff_start..coeff_start + c_cnt * 2];
        for (dst, &[lo, hi]) in coeffs[..c_cnt]
            .iter_mut()
            .zip(c_bytes.as_chunks::<2>().0.iter())
        {
            *dst = i16::from_le_bytes([lo, hi]);
        }

        let mut lc = job.loop_context;
        let decoded = decode_adpcm_sliced(
            &mut temp[p_len..p_len + req],
            &staging[adpcm_start..adpcm_end],
            job.initial_nibbles as usize,
            req,
            &coeffs[..c_cnt],
            &mut lc,
        );
        job.loop_context = lc;
        job.out_decoded = decoded as i32;
        if decoded < req {
            temp[p_len + decoded..p_len + req].fill(0);
        }

        let out_off = (job.output_buffer_index as usize) * sample_count;
        let mut frac = job.fraction;
        resample(
            &mut mix_slice[out_off..out_off + sample_count],
            &temp[..p_len + req],
            job.sample_rate_ratio,
            &mut frac,
            sample_count,
            ResampleQuality::from(job.src_quality),
        );
        job.fraction = frac;

        job.pitch[..p_len].copy_from_slice(&temp[req..req + p_len]);
    }

    AUDIO_STATUS_SUCCESS
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::{null, null_mut};

    #[test]
    fn version_export_returns_constant() {
        assert_eq!(ryu_audio_resampler_version(), RYU_AUDIO_RESAMPLER_VERSION);
        assert_eq!(RYU_AUDIO_RESAMPLER_VERSION, 0x0001_0001);
    }

    #[test]
    fn null_pointers_are_rejected() {
        // SAFETY: every call passes null for the required pointers, which each function
        // rejects before touching memory.
        unsafe {
            assert_eq!(
                ryu_audio_resample(null_mut(), 4, null(), 4, 1.0, null_mut(), 4, 0),
                AUDIO_STATUS_NULL_POINTER
            );
            assert_eq!(
                ryu_adpcm_decode(null_mut(), 4, null(), 4, 0, 0, 0, 4, null(), 16, null_mut()),
                AUDIO_STATUS_NULL_POINTER
            );
            assert_eq!(
                ryu_adpcm_decode_and_resample_batch(null_mut(), 2, 240, null(), 0, null_mut(), 1),
                AUDIO_STATUS_NULL_POINTER
            );
        }
    }

    #[test]
    fn decode_sliced_and_batch_match_single_voice_path() {
        let mut adpcm = [0u8; 8 * 24];
        for (i, b) in adpcm.iter_mut().enumerate() {
            *b = ((i * 37 + 19) & 0x7F) as u8;
        }
        let coeffs: [i16; 16] = [
            0, 0, 2048, 0, 3600, -1600, 3000, -1000, 1200, -400, 2500, -900, 1800, -700, 800, -200,
        ];

        for start_sample in [0i32, 7, 14, 21] {
            let req = 240usize;
            let mut single_pcm = vec![0i16; 4 + req];
            single_pcm[..4].copy_from_slice(&[11, -22, 33, -44]);
            let mut lc_single = AdpcmLoopContext::default();
            let got_single = decode_adpcm(
                &mut single_pcm[4..],
                &adpcm,
                0,
                start_sample + req as i32 + 28,
                start_sample,
                req as i32,
                &coeffs,
                &mut lc_single,
            ) as usize;
            assert_eq!(got_single, req);

            let mut single_mix = vec![0.0f32; 240];
            let mut frac_single = 0.25f32;
            resample(
                &mut single_mix,
                &single_pcm,
                1.0,
                &mut frac_single,
                240,
                ResampleQuality::Default,
            );

            let nibbles = get_nibbles_from_sample_count(start_sample as usize);
            let start_byte = nibbles / 2;
            let end_byte = get_adpcm_data_size(start_sample as usize + req);
            let adpcm_slice = &adpcm[start_byte..end_byte];
            let mut staging = Vec::new();
            staging.extend_from_slice(adpcm_slice);
            let coeff_offset = staging.len() as u32;
            for c in coeffs {
                staging.extend_from_slice(&c.to_le_bytes());
            }

            let mut mix_buffers = vec![0.0f32; 240 * 2];
            let mut job = RyuAdpcmVoiceJob {
                adpcm_offset: 0,
                adpcm_len: adpcm_slice.len() as u32,
                coeff_offset,
                coeff_count: coeffs.len() as u32,
                initial_nibbles: nibbles as u32,
                sample_count_to_decode: req as i32,
                sample_rate_ratio: 1.0,
                fraction: 0.25,
                out_decoded: 0,
                output_buffer_index: 1,
                src_quality: 0,
                pitch_len: 4,
                pitch: [11, -22, 33, -44, 0, 0, 0, 0],
                loop_context: AdpcmLoopContext::default(),
                _pad: 0,
            };

            // SAFETY: all buffers match their declared lengths and are disjoint.
            let rc = unsafe {
                ryu_adpcm_decode_and_resample_batch(
                    mix_buffers.as_mut_ptr(),
                    2,
                    240,
                    staging.as_ptr(),
                    staging.len(),
                    &mut job,
                    1,
                )
            };
            assert_eq!(rc, AUDIO_STATUS_SUCCESS);
            assert_eq!(job.out_decoded, req as i32);
            assert_eq!(job.loop_context, lc_single);
            assert!((job.fraction - frac_single).abs() < 1e-6);
            assert_eq!(&mix_buffers[240..480], &single_mix[..]);
            assert_eq!(&job.pitch[..4], &single_pcm[req..req + 4]);
        }
    }

    #[test]
    fn batch_rejects_invalid_rates_fractions_and_bounds() {
        let staging = [0u8; 64];
        let mut mix = [0.0f32; 480];
        let base_job = RyuAdpcmVoiceJob {
            adpcm_offset: 0,
            adpcm_len: 16,
            coeff_offset: 16,
            coeff_count: 16,
            initial_nibbles: 2,
            sample_count_to_decode: 16,
            sample_rate_ratio: 1.0,
            fraction: 0.0,
            out_decoded: 0,
            output_buffer_index: 0,
            src_quality: 0,
            pitch_len: 4,
            pitch: [0; 8],
            loop_context: AdpcmLoopContext::default(),
            _pad: 0,
        };

        let cases = [
            RyuAdpcmVoiceJob {
                sample_rate_ratio: 1e30,
                ..base_job
            },
            RyuAdpcmVoiceJob {
                sample_rate_ratio: f32::NAN,
                ..base_job
            },
            RyuAdpcmVoiceJob {
                fraction: 1e25,
                ..base_job
            },
            RyuAdpcmVoiceJob {
                fraction: -1.0,
                ..base_job
            },
            RyuAdpcmVoiceJob {
                fraction: f32::INFINITY,
                ..base_job
            },
            RyuAdpcmVoiceJob {
                adpcm_offset: 60,
                adpcm_len: 16,
                ..base_job
            },
            RyuAdpcmVoiceJob {
                output_buffer_index: 2,
                ..base_job
            },
        ];

        for mut job in cases {
            // SAFETY: pointers match their slice lengths and invalid job fields must fail before touching mix.
            let rc = unsafe {
                ryu_adpcm_decode_and_resample_batch(
                    mix.as_mut_ptr(),
                    2,
                    240,
                    staging.as_ptr(),
                    staging.len(),
                    &mut job,
                    1,
                )
            };
            assert_eq!(rc, AUDIO_STATUS_INVALID_ARGUMENT);
        }

        // Single-voice resampler rejects NaN/Inf/huge fraction & ratio too.
        let input = [123i16; 32];
        let mut out = [0.0f32; 16];
        for (ratio, frac_init) in [
            (f32::INFINITY, 0.0),
            (f32::NAN, 0.0),
            (1e30, 0.0),
            (1.0, f32::INFINITY),
            (1.0, -0.5),
            (1.0, 1e25),
        ] {
            let mut frac = frac_init;
            // SAFETY: slices are live locals of exact lengths.
            let rc = unsafe {
                ryu_audio_resample(
                    out.as_mut_ptr(),
                    out.len(),
                    input.as_ptr(),
                    input.len(),
                    ratio,
                    &mut frac,
                    16,
                    0,
                )
            };
            assert_eq!(rc, AUDIO_STATUS_INVALID_ARGUMENT);
        }
    }
}
