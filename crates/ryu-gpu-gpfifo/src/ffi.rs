use crate::parser::{
    parse_pushbuffer_chunk, parse_pushbuffer_chunk_v2, GpfifoParsedMethod, GpfifoParsedMethodV2,
    GpfifoState,
};
use std::slice;

pub const RYU_GPFIFO_OK: i32 = 0;
pub const RYU_GPFIFO_ERR_NULL_PTR: i32 = -1;

pub const RYU_GPU_GPFIFO_VERSION: u32 = 0x0001_0000;

#[no_mangle]
pub extern "C" fn ryu_gpu_gpfifo_version() -> u32 {
    RYU_GPU_GPFIFO_VERSION
}

/// # Safety
/// `cmd_buffer_ptr` must be readable for `cmd_buffer_len` words. `state_ptr` must
/// point to a valid `GpfifoState` (bool fields 0 or 1) not accessed elsewhere during
/// the call. `out_methods_ptr` may be null, otherwise it must be writable for
/// `out_methods_capacity` entries. `out_methods_count` must be writable.
#[no_mangle]
pub unsafe extern "C" fn ryu_gpfifo_parse_chunk(
    cmd_buffer_ptr: *const i32,
    cmd_buffer_len: usize,
    state_ptr: *mut GpfifoState,
    out_methods_ptr: *mut GpfifoParsedMethod,
    out_methods_capacity: usize,
    out_methods_count: *mut usize,
) -> i32 {
    if cmd_buffer_ptr.is_null() || state_ptr.is_null() || out_methods_count.is_null() {
        return RYU_GPFIFO_ERR_NULL_PTR;
    }
    if cmd_buffer_len == 0 {
        *out_methods_count = 0;
        return RYU_GPFIFO_OK;
    }

    let cmd_buffer = slice::from_raw_parts(cmd_buffer_ptr, cmd_buffer_len);
    let state = &mut *state_ptr;
    let out_methods = if !out_methods_ptr.is_null() && out_methods_capacity > 0 {
        slice::from_raw_parts_mut(out_methods_ptr, out_methods_capacity)
    } else {
        &mut []
    };

    let parsed = parse_pushbuffer_chunk(cmd_buffer, state, out_methods);
    *out_methods_count = parsed;

    RYU_GPFIFO_OK
}

/// Decodes pushbuffer words with `gpu_va`, bulk fast-path spans (`0x6d` / `0x8e4`),
/// C#-matching `SecOp=7` skipping, and `out_words_consumed` cursor reporting.
///
/// # Safety
/// Same preconditions as [`ryu_gpfifo_parse_chunk`], plus `out_words_consumed` must be
/// non-null and writable.
#[allow(clippy::too_many_arguments)] // v2 C ABI carrying base_gpu_va and words_consumed out-ptr
#[no_mangle]
pub unsafe extern "C" fn ryu_gpfifo_parse_chunk_v2(
    base_gpu_va: u64,
    cmd_buffer_ptr: *const i32,
    cmd_buffer_len: usize,
    state_ptr: *mut GpfifoState,
    out_methods_ptr: *mut GpfifoParsedMethodV2,
    out_methods_capacity: usize,
    out_methods_count: *mut usize,
    out_words_consumed: *mut usize,
) -> i32 {
    if cmd_buffer_ptr.is_null()
        || state_ptr.is_null()
        || out_methods_count.is_null()
        || out_words_consumed.is_null()
    {
        return RYU_GPFIFO_ERR_NULL_PTR;
    }
    if cmd_buffer_len == 0 {
        *out_methods_count = 0;
        *out_words_consumed = 0;
        return RYU_GPFIFO_OK;
    }

    let cmd_buffer = slice::from_raw_parts(cmd_buffer_ptr, cmd_buffer_len);
    let state = &mut *state_ptr;
    let out_methods = if !out_methods_ptr.is_null() && out_methods_capacity > 0 {
        slice::from_raw_parts_mut(out_methods_ptr, out_methods_capacity)
    } else {
        &mut []
    };

    let (parsed, consumed) = parse_pushbuffer_chunk_v2(base_gpu_va, cmd_buffer, state, out_methods);
    *out_methods_count = parsed;
    *out_words_consumed = consumed;

    RYU_GPFIFO_OK
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn version_matches_constant() {
        assert_eq!(ryu_gpu_gpfifo_version(), RYU_GPU_GPFIFO_VERSION);
        assert_eq!(RYU_GPU_GPFIFO_VERSION, 0x0001_0000);
    }

    #[test]
    fn null_pointers_are_rejected() {
        let cmd = [0i32; 2];
        let mut state = GpfifoState::default();
        let mut count = 7usize;
        // SAFETY: every non-null pointer refers to a live local of the stated length.
        unsafe {
            assert_eq!(
                ryu_gpfifo_parse_chunk(
                    ptr::null(),
                    2,
                    ptr::null_mut(),
                    ptr::null_mut(),
                    4,
                    ptr::null_mut()
                ),
                RYU_GPFIFO_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_gpfifo_parse_chunk(ptr::null(), 2, &mut state, ptr::null_mut(), 0, &mut count),
                RYU_GPFIFO_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_gpfifo_parse_chunk(
                    cmd.as_ptr(),
                    2,
                    ptr::null_mut(),
                    ptr::null_mut(),
                    0,
                    &mut count
                ),
                RYU_GPFIFO_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_gpfifo_parse_chunk(
                    cmd.as_ptr(),
                    2,
                    &mut state,
                    ptr::null_mut(),
                    0,
                    ptr::null_mut()
                ),
                RYU_GPFIFO_ERR_NULL_PTR
            );
            assert_eq!(count, 7);
            // A null output array is optional, even with a non-zero capacity.
            assert_eq!(
                ryu_gpfifo_parse_chunk(cmd.as_ptr(), 2, &mut state, ptr::null_mut(), 4, &mut count),
                RYU_GPFIFO_OK
            );

            // V2 decodes bulk 0x8e4 UBO + 0x6d I2M spans, skips SecOp=7, and tracks consumed words.
            let mut s2 = GpfifoState::default();
            let v2_cmds = [
                ((3u32 << 29) | (3u32 << 16) | 0x8e4) as i32,
                10,
                20,
                30,
                (7u32 << 29) as i32,
                ((4u32 << 29) | (0x55u32 << 16) | 0x100) as i32,
            ];
            let mut out_v2 = [GpfifoParsedMethodV2::default(); 8];
            let mut consumed = 0usize;
            assert_eq!(
                ryu_gpfifo_parse_chunk_v2(
                    0x4000,
                    v2_cmds.as_ptr(),
                    v2_cmds.len(),
                    &mut s2,
                    out_v2.as_mut_ptr(),
                    out_v2.len(),
                    &mut count,
                    &mut consumed
                ),
                RYU_GPFIFO_OK
            );
            assert_eq!(consumed, 6);
            assert_eq!(count, 2);
            assert_eq!(out_v2[0].kind, crate::parser::GPFIFO_ENTRY_FAST_UBO);
            assert_eq!(out_v2[0].word_offset, 1);
            assert_eq!(out_v2[0].word_count, 3);
            assert_eq!(out_v2[1].method_address, 0x100);
            assert_eq!(out_v2[1].gpu_va, 0x4000 + 5 * 4);
        }
    }
}
