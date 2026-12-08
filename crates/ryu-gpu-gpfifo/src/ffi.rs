use crate::parser::{
    parse_pushbuffer_chunk, parse_pushbuffer_chunk_v2, parse_pushbuffer_runs_v3,
    GpfifoParsedMethod, GpfifoParsedMethodV2, GpfifoRunEntryV3, GpfifoState,
};
use std::slice;

pub const RYU_GPFIFO_OK: i32 = 0;
pub const RYU_GPFIFO_ERR_NULL_PTR: i32 = -1;
pub const RYU_GPFIFO_ERR_INVALID_ARG: i32 = -2;

/// Packed `major.minor` FFI version (`1.2`).
pub const RYU_GPU_GPFIFO_VERSION: u32 = 0x0001_0002;

/// Returns the ABI version constant of `ryu_gpu_gpfifo`.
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
    if cmd_buffer_len > (isize::MAX as usize) / std::mem::size_of::<i32>()
        || (!out_methods_ptr.is_null()
            && out_methods_capacity
                > (isize::MAX as usize) / std::mem::size_of::<GpfifoParsedMethod>())
    {
        return RYU_GPFIFO_ERR_INVALID_ARG;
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
    if cmd_buffer_len > (isize::MAX as usize) / std::mem::size_of::<i32>()
        || (!out_methods_ptr.is_null()
            && out_methods_capacity
                > (isize::MAX as usize) / std::mem::size_of::<GpfifoParsedMethodV2>())
    {
        return RYU_GPFIFO_ERR_INVALID_ARG;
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

/// Decodes pushbuffer words into coalesced V3 runs (`GpfifoRunEntryV3`) so C# consumes
/// payload arguments directly from the pinned pushbuffer span without per-word copies.
///
/// # Safety
/// Same preconditions as [`ryu_gpfifo_parse_chunk_v2`].
#[allow(clippy::too_many_arguments)]
#[no_mangle]
pub unsafe extern "C" fn ryu_gpfifo_parse_runs_v3(
    base_gpu_va: u64,
    cmd_buffer_ptr: *const i32,
    cmd_buffer_len: usize,
    state_ptr: *mut GpfifoState,
    out_runs_ptr: *mut GpfifoRunEntryV3,
    out_runs_capacity: usize,
    out_runs_count: *mut usize,
    out_words_consumed: *mut usize,
) -> i32 {
    if cmd_buffer_ptr.is_null()
        || state_ptr.is_null()
        || out_runs_count.is_null()
        || out_words_consumed.is_null()
    {
        return RYU_GPFIFO_ERR_NULL_PTR;
    }
    if cmd_buffer_len == 0 {
        *out_runs_count = 0;
        *out_words_consumed = 0;
        return RYU_GPFIFO_OK;
    }
    if cmd_buffer_len > u32::MAX as usize
        || cmd_buffer_len > (isize::MAX as usize) / std::mem::size_of::<i32>()
        || (!out_runs_ptr.is_null()
            && out_runs_capacity > (isize::MAX as usize) / std::mem::size_of::<GpfifoRunEntryV3>())
    {
        return RYU_GPFIFO_ERR_INVALID_ARG;
    }

    let state = &mut *state_ptr;
    if state.subchannel > 7 || state.method > 0xFFFF {
        return RYU_GPFIFO_ERR_INVALID_ARG;
    }

    let cmd_buffer = slice::from_raw_parts(cmd_buffer_ptr, cmd_buffer_len);
    let out_runs = if !out_runs_ptr.is_null() && out_runs_capacity > 0 {
        slice::from_raw_parts_mut(out_runs_ptr, out_runs_capacity)
    } else {
        &mut []
    };

    let (parsed, consumed) = parse_pushbuffer_runs_v3(base_gpu_va, cmd_buffer, state, out_runs);
    *out_runs_count = parsed;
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
        assert_eq!(RYU_GPU_GPFIFO_VERSION, 0x0001_0002);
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

    #[test]
    fn runs_v3_matches_v2_stream_and_state() {
        use crate::parser::*;

        let mut cmds = Vec::new();
        // 1. IncMethod (0x200, sub 1, count 4)
        cmds.push(((1u32 << 29) | (4u32 << 16) | (1u32 << 13) | 0x200) as i32);
        cmds.extend_from_slice(&[11, 22, 33, 44]);
        // 2. NonIncMethod (0x300, sub 0, count 3)
        cmds.push(((3u32 << 29) | (3u32 << 16) | 0x300) as i32);
        cmds.extend_from_slice(&[55, 66, 77]);
        // 3. OneInc into 0x6d FastI2m (start 0x6c, sub 2, count 4 -> word 0 = 0x6c, words 1..4 = FastI2m at 0x6d)
        cmds.push(((5u32 << 29) | (4u32 << 16) | (2u32 << 13) | 0x6c) as i32);
        cmds.extend_from_slice(&[100, 101, 102, 103]);
        // 4. OneInc standalone count=1 (sub 1, 0x400)
        cmds.push(((5u32 << 29) | (1u32 << 16) | (1u32 << 13) | 0x400) as i32);
        cmds.push(-42);
        // 5. FastUbo (0x8e4, sub 0, SecOp=3, count 3)
        cmds.push(((3u32 << 29) | (3u32 << 16) | 0x8e4) as i32);
        cmds.extend_from_slice(&[201, 202, 203]);
        // 6. SecOp=7 skip + ImmdDataMethod (0x585, val 0x7f, sub 2)
        cmds.push((7u32 << 29) as i32);
        cmds.push(((4u32 << 29) | (0x7fu32 << 16) | (2u32 << 13) | 0x585) as i32);
        // 7. Partial IncMethod cut by end of buffer (0x500, count 5, only 2 words supplied)
        cmds.push(((1u32 << 29) | (5u32 << 16) | 0x500) as i32);
        cmds.extend_from_slice(&[301, 302]);

        let mut s_v2 = GpfifoState::default();
        let mut s_v3 = GpfifoState::default();
        let mut out_v2 = [GpfifoParsedMethodV2::default(); 64];
        let mut out_v3 = [GpfifoRunEntryV3::default(); 32];
        let mut c2 = 0usize;
        let mut w2 = 0usize;
        let mut c3 = 0usize;
        let mut w3 = 0usize;

        unsafe {
            assert_eq!(
                ryu_gpfifo_parse_chunk_v2(
                    0x8000,
                    cmds.as_ptr(),
                    cmds.len(),
                    &mut s_v2,
                    out_v2.as_mut_ptr(),
                    out_v2.len(),
                    &mut c2,
                    &mut w2
                ),
                RYU_GPFIFO_OK
            );
            assert_eq!(
                ryu_gpfifo_parse_runs_v3(
                    0x8000,
                    cmds.as_ptr(),
                    cmds.len(),
                    &mut s_v3,
                    out_v3.as_mut_ptr(),
                    out_v3.len(),
                    &mut c3,
                    &mut w3
                ),
                RYU_GPFIFO_OK
            );
        }

        assert_eq!(w2, w3);
        assert_eq!(s_v2, s_v3);
        assert!(c3 < c2);

        let mut expanded = Vec::new();
        for run in &out_v3[..c3] {
            match run.kind {
                GPFIFO_RUN_IMM_METHOD => expanded.push(GpfifoParsedMethodV2 {
                    gpu_va: run.gpu_va,
                    method_address: run.method_address as u32,
                    argument: run.imm_or_flags,
                    subchannel: run.subchannel as u32,
                    is_last_call: 1,
                    kind: GPFIFO_ENTRY_METHOD,
                    word_offset: run.word_offset,
                    word_count: 1,
                }),
                GPFIFO_RUN_INCR | GPFIFO_RUN_NON_INCR => {
                    let end_call = run.imm_or_flags != 0;
                    for i in 0..(run.word_count as usize) {
                        let off = run.word_offset as usize + i;
                        let addr = if run.kind == GPFIFO_RUN_INCR {
                            run.method_address as u32 + i as u32
                        } else {
                            run.method_address as u32
                        };
                        expanded.push(GpfifoParsedMethodV2 {
                            gpu_va: run.gpu_va.wrapping_add((i as u64) * 4),
                            method_address: addr,
                            argument: cmds[off],
                            subchannel: run.subchannel as u32,
                            is_last_call: if end_call && i == (run.word_count as usize) - 1 {
                                1
                            } else {
                                0
                            },
                            kind: GPFIFO_ENTRY_METHOD,
                            word_offset: off as u32,
                            word_count: 1,
                        });
                    }
                }
                GPFIFO_RUN_FAST_I2M | GPFIFO_RUN_FAST_UBO => expanded.push(GpfifoParsedMethodV2 {
                    gpu_va: run.gpu_va,
                    method_address: run.method_address as u32,
                    argument: 0,
                    subchannel: run.subchannel as u32,
                    is_last_call: 0,
                    kind: if run.kind == GPFIFO_RUN_FAST_I2M {
                        GPFIFO_ENTRY_FAST_I2M
                    } else {
                        GPFIFO_ENTRY_FAST_UBO
                    },
                    word_offset: run.word_offset,
                    word_count: run.word_count,
                }),
                _ => panic!("unexpected kind"),
            }
        }

        assert_eq!(expanded.as_slice(), &out_v2[..c2]);

        // Verify null-ptr / zero-len / invalid state rejection and cross-chunk continuity in V3.
        unsafe {
            assert_eq!(
                ryu_gpfifo_parse_runs_v3(
                    0,
                    ptr::null(),
                    4,
                    &mut s_v3,
                    out_v3.as_mut_ptr(),
                    4,
                    &mut c3,
                    &mut w3
                ),
                RYU_GPFIFO_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_gpfifo_parse_runs_v3(
                    0,
                    cmds.as_ptr(),
                    0,
                    &mut s_v3,
                    out_v3.as_mut_ptr(),
                    4,
                    &mut c3,
                    &mut w3
                ),
                RYU_GPFIFO_OK
            );
            assert_eq!(c3, 0);
            assert_eq!(w3, 0);

            let mut bad_state = GpfifoState {
                method: 0x100,
                subchannel: 8,
                ..Default::default()
            };
            assert_eq!(
                ryu_gpfifo_parse_runs_v3(
                    0,
                    cmds.as_ptr(),
                    cmds.len(),
                    &mut bad_state,
                    out_v3.as_mut_ptr(),
                    4,
                    &mut c3,
                    &mut w3
                ),
                RYU_GPFIFO_ERR_INVALID_ARG
            );
        }
    }
}
