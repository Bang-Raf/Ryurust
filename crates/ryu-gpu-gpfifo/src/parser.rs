#[repr(u32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SecOp {
    Grp0UseTert = 0,
    IncMethod = 1,
    Grp2UseTert = 2,
    NonIncMethod = 3,
    ImmdDataMethod = 4,
    OneInc = 5,
    Reserved6 = 6,
    EndPbSegment = 7,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct GpfifoState {
    pub method: u32,
    pub subchannel: u32,
    pub method_count: u32,
    pub non_incrementing: bool,
    pub increment_once: bool,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct GpfifoParsedMethod {
    pub method_address: u32,
    pub argument: i32,
    pub subchannel: u32,
    pub is_last_call: u32,
}

pub const GPFIFO_ENTRY_METHOD: u32 = 0;
pub const GPFIFO_ENTRY_FAST_I2M: u32 = 1;
pub const GPFIFO_ENTRY_FAST_UBO: u32 = 2;

/// Run entry kind tag for V3 coalesced pushbuffer decoding (`ImmMethod`).
pub const GPFIFO_RUN_IMM_METHOD: u8 = 0;
/// Run entry kind tag (`IncrRun`): sequential incrementing method addresses.
pub const GPFIFO_RUN_INCR: u8 = 1;
/// Run entry kind tag (`NonIncrRun`): repeated writes to a single method address.
pub const GPFIFO_RUN_NON_INCR: u8 = 2;
/// Run entry kind tag (`FastI2m`): inline-to-memory data bulk span.
pub const GPFIFO_RUN_FAST_I2M: u8 = 3;
/// Run entry kind tag (`FastUbo`): uniform buffer update bulk span.
pub const GPFIFO_RUN_FAST_UBO: u8 = 4;

/// Flag set in `imm_or_flags` when the final word of an `IncrRun`/`NonIncrRun` ends `method_count`.
pub const GPFIFO_RUN_FLAG_LAST_CALL: i32 = 1 << 0;

const LOAD_INLINE_DATA_METHOD_OFFSET: u32 = 0x6d;
const UNIFORM_BUFFER_UPDATE_DATA_METHOD_OFFSET: u32 = 0x8e4;

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct GpfifoParsedMethodV2 {
    pub gpu_va: u64,
    pub method_address: u32,
    pub argument: i32,
    pub subchannel: u32,
    pub is_last_call: u32,
    pub kind: u32,
    pub word_offset: u32,
    pub word_count: u32,
}

/// Coalesced GPFIFO pushbuffer run descriptor emitted by `parse_pushbuffer_runs_v3` (`24` bytes).
#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct GpfifoRunEntryV3 {
    pub gpu_va: u64,
    pub word_offset: u32,
    pub word_count: u32,
    pub imm_or_flags: i32,
    pub method_address: u16,
    pub subchannel: u8,
    pub kind: u8,
}

const _: () = {
    assert!(std::mem::size_of::<GpfifoRunEntryV3>() == 24);
    assert!(std::mem::align_of::<GpfifoRunEntryV3>() == 8);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, gpu_va) == 0);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, word_offset) == 8);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, word_count) == 12);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, imm_or_flags) == 16);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, method_address) == 20);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, subchannel) == 22);
    assert!(std::mem::offset_of!(GpfifoRunEntryV3, kind) == 23);
};

pub fn parse_pushbuffer_chunk(
    command_buffer: &[i32],
    state: &mut GpfifoState,
    out_methods: &mut [GpfifoParsedMethod],
) -> usize {
    let mut out_idx = 0;
    let mut cmd_idx = 0;
    let cmd_len = command_buffer.len();
    let out_cap = out_methods.len();

    while cmd_idx < cmd_len && out_idx < out_cap {
        let command = command_buffer[cmd_idx];

        if state.method_count != 0 {
            let is_last = if state.method_count <= 1 { 1 } else { 0 };
            out_methods[out_idx] = GpfifoParsedMethod {
                method_address: state.method,
                argument: command,
                subchannel: state.subchannel,
                is_last_call: is_last,
            };
            out_idx += 1;

            if !state.non_incrementing {
                state.method = state.method.wrapping_add(1);
            }

            if state.increment_once {
                state.non_incrementing = true;
            }

            state.method_count -= 1;
            cmd_idx += 1;
        } else {
            let cmd_u32 = command as u32;
            let sec_op = (cmd_u32 >> 29) & 0x7;
            let method_addr = cmd_u32 & 0xfff;
            let subchannel = (cmd_u32 >> 13) & 0x7;
            let method_count = (cmd_u32 >> 16) & 0x1fff;
            let immd_data = ((cmd_u32 >> 16) & 0x1fff) as i32;

            match sec_op {
                1 => {
                    // IncMethod
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = false;
                    state.non_incrementing = false;
                    cmd_idx += 1;
                }
                3 => {
                    // NonIncMethod
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = false;
                    state.non_incrementing = true;
                    cmd_idx += 1;
                }
                5 => {
                    // OneInc
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = true;
                    state.non_incrementing = false;
                    cmd_idx += 1;
                }
                4 => {
                    // ImmdDataMethod
                    out_methods[out_idx] = GpfifoParsedMethod {
                        method_address: method_addr,
                        argument: immd_data,
                        subchannel,
                        is_last_call: 1,
                    };
                    out_idx += 1;
                    cmd_idx += 1;
                }
                7 => {
                    // EndPbSegment
                    break;
                }
                _ => {
                    // Other/NOP
                    cmd_idx += 1;
                }
            }
        }
    }

    out_idx
}

/// Decodes a pushbuffer chunk matching C# `GPFifoProcessor.Process` semantics, including
/// `gpu_va` propagation, `SecOp = 7` no-op continuation, and bulk inline (`0x6d`) /
/// uniform-buffer (`0x8e4`) fast-path spans. Returns `(out_methods_written, words_consumed)`.
pub fn parse_pushbuffer_chunk_v2(
    base_gpu_va: u64,
    command_buffer: &[i32],
    state: &mut GpfifoState,
    out_methods: &mut [GpfifoParsedMethodV2],
) -> (usize, usize) {
    let mut out_idx = 0;
    let mut cmd_idx = 0;
    let cmd_len = command_buffer.len();
    let out_cap = out_methods.len();

    while cmd_idx < cmd_len && out_idx < out_cap {
        let command = command_buffer[cmd_idx];
        let gpu_va = base_gpu_va.wrapping_add((cmd_idx as u64) * 4);

        if state.method_count != 0 {
            if state.method == LOAD_INLINE_DATA_METHOD_OFFSET
                && state.non_incrementing
                && state.subchannel <= 2
            {
                let available = cmd_len - cmd_idx;
                let consume = (state.method_count as usize).min(available);
                out_methods[out_idx] = GpfifoParsedMethodV2 {
                    gpu_va,
                    method_address: LOAD_INLINE_DATA_METHOD_OFFSET,
                    argument: 0,
                    subchannel: state.subchannel,
                    is_last_call: 0,
                    kind: GPFIFO_ENTRY_FAST_I2M,
                    word_offset: cmd_idx as u32,
                    word_count: consume as u32,
                };
                out_idx += 1;
                cmd_idx += consume;
                state.method_count -= consume as u32;
                continue;
            }

            let is_last = if state.method_count <= 1 { 1 } else { 0 };
            out_methods[out_idx] = GpfifoParsedMethodV2 {
                gpu_va,
                method_address: state.method,
                argument: command,
                subchannel: state.subchannel,
                is_last_call: is_last,
                kind: GPFIFO_ENTRY_METHOD,
                word_offset: cmd_idx as u32,
                word_count: 1,
            };
            out_idx += 1;

            if !state.non_incrementing {
                state.method = state.method.wrapping_add(1);
            }

            if state.increment_once {
                state.non_incrementing = true;
            }

            state.method_count -= 1;
            cmd_idx += 1;
        } else {
            let cmd_u32 = command as u32;
            let sec_op = (cmd_u32 >> 29) & 0x7;
            let method_addr = cmd_u32 & 0xfff;
            let subchannel = (cmd_u32 >> 13) & 0x7;
            let method_count = (cmd_u32 >> 16) & 0x1fff;
            let immd_data = ((cmd_u32 >> 16) & 0x1fff) as i32;

            let available = cmd_len - cmd_idx;
            if method_addr == UNIFORM_BUFFER_UPDATE_DATA_METHOD_OFFSET
                && (method_count as usize) < available
                && sec_op == 3
            {
                out_methods[out_idx] = GpfifoParsedMethodV2 {
                    gpu_va,
                    method_address: UNIFORM_BUFFER_UPDATE_DATA_METHOD_OFFSET,
                    argument: 0,
                    subchannel,
                    is_last_call: 0,
                    kind: GPFIFO_ENTRY_FAST_UBO,
                    word_offset: (cmd_idx + 1) as u32,
                    word_count: method_count,
                };
                out_idx += 1;
                cmd_idx += 1 + (method_count as usize);
                continue;
            }

            match sec_op {
                1 => {
                    // IncMethod
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = false;
                    state.non_incrementing = false;
                    cmd_idx += 1;
                }
                3 => {
                    // NonIncMethod
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = false;
                    state.non_incrementing = true;
                    cmd_idx += 1;
                }
                5 => {
                    // OneInc
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = true;
                    state.non_incrementing = false;
                    cmd_idx += 1;
                }
                4 => {
                    // ImmdDataMethod
                    out_methods[out_idx] = GpfifoParsedMethodV2 {
                        gpu_va,
                        method_address: method_addr,
                        argument: immd_data,
                        subchannel,
                        is_last_call: 1,
                        kind: GPFIFO_ENTRY_METHOD,
                        word_offset: cmd_idx as u32,
                        word_count: 1,
                    };
                    out_idx += 1;
                    cmd_idx += 1;
                }
                _ => {
                    // Including SecOp=7 (EndPbSegment): C# GPFifoProcessor advances past it.
                    cmd_idx += 1;
                }
            }
        }
    }

    (out_idx, cmd_idx)
}

/// Decodes a pushbuffer chunk into coalesced V3 runs (`24` bytes each) matching
/// [`parse_pushbuffer_chunk_v2`] semantics without copying method argument payloads out of Rust.
pub fn parse_pushbuffer_runs_v3(
    base_gpu_va: u64,
    command_buffer: &[i32],
    state: &mut GpfifoState,
    out_runs: &mut [GpfifoRunEntryV3],
) -> (usize, usize) {
    let mut out_idx = 0;
    let mut cmd_idx = 0;
    let cmd_len = command_buffer.len();
    let out_cap = out_runs.len();

    while cmd_idx < cmd_len && out_idx < out_cap {
        let gpu_va = base_gpu_va.wrapping_add((cmd_idx as u64) * 4);

        if state.method_count != 0 {
            let available = cmd_len - cmd_idx;

            if state.method == LOAD_INLINE_DATA_METHOD_OFFSET
                && state.non_incrementing
                && state.subchannel <= 2
            {
                let consume = (state.method_count as usize).min(available);
                out_runs[out_idx] = GpfifoRunEntryV3 {
                    gpu_va,
                    word_offset: cmd_idx as u32,
                    word_count: consume as u32,
                    imm_or_flags: 0,
                    method_address: LOAD_INLINE_DATA_METHOD_OFFSET as u16,
                    subchannel: state.subchannel as u8,
                    kind: GPFIFO_RUN_FAST_I2M,
                };
                out_idx += 1;
                cmd_idx += consume;
                state.method_count -= consume as u32;
                continue;
            }

            if state.increment_once && !state.non_incrementing {
                let ended = state.method_count <= 1;
                out_runs[out_idx] = if ended {
                    GpfifoRunEntryV3 {
                        gpu_va,
                        word_offset: cmd_idx as u32,
                        word_count: 1,
                        imm_or_flags: command_buffer[cmd_idx],
                        method_address: state.method as u16,
                        subchannel: state.subchannel as u8,
                        kind: GPFIFO_RUN_IMM_METHOD,
                    }
                } else {
                    GpfifoRunEntryV3 {
                        gpu_va,
                        word_offset: cmd_idx as u32,
                        word_count: 1,
                        imm_or_flags: 0,
                        method_address: state.method as u16,
                        subchannel: state.subchannel as u8,
                        kind: GPFIFO_RUN_NON_INCR,
                    }
                };
                out_idx += 1;
                state.method = state.method.wrapping_add(1);
                state.non_incrementing = true;
                state.method_count -= 1;
                cmd_idx += 1;
                continue;
            }

            let consume = (state.method_count as usize).min(available);
            let ended = (state.method_count as usize) == consume;
            let kind = if state.non_incrementing {
                GPFIFO_RUN_NON_INCR
            } else {
                GPFIFO_RUN_INCR
            };

            out_runs[out_idx] = GpfifoRunEntryV3 {
                gpu_va,
                word_offset: cmd_idx as u32,
                word_count: consume as u32,
                imm_or_flags: if ended { GPFIFO_RUN_FLAG_LAST_CALL } else { 0 },
                method_address: state.method as u16,
                subchannel: state.subchannel as u8,
                kind,
            };
            out_idx += 1;
            if !state.non_incrementing {
                state.method = state.method.wrapping_add(consume as u32);
            }
            state.method_count -= consume as u32;
            cmd_idx += consume;
        } else {
            let cmd_u32 = command_buffer[cmd_idx] as u32;
            let sec_op = (cmd_u32 >> 29) & 0x7;
            let method_addr = cmd_u32 & 0xfff;
            let subchannel = (cmd_u32 >> 13) & 0x7;
            let method_count = (cmd_u32 >> 16) & 0x1fff;
            let immd_data = ((cmd_u32 >> 16) & 0x1fff) as i32;

            let available = cmd_len - cmd_idx;
            if method_addr == UNIFORM_BUFFER_UPDATE_DATA_METHOD_OFFSET
                && (method_count as usize) < available
                && sec_op == 3
            {
                out_runs[out_idx] = GpfifoRunEntryV3 {
                    gpu_va,
                    word_offset: (cmd_idx + 1) as u32,
                    word_count: method_count,
                    imm_or_flags: 0,
                    method_address: UNIFORM_BUFFER_UPDATE_DATA_METHOD_OFFSET as u16,
                    subchannel: subchannel as u8,
                    kind: GPFIFO_RUN_FAST_UBO,
                };
                out_idx += 1;
                cmd_idx += 1 + (method_count as usize);
                continue;
            }

            match sec_op {
                1 => {
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = false;
                    state.non_incrementing = false;
                    cmd_idx += 1;
                }
                3 => {
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = false;
                    state.non_incrementing = true;
                    cmd_idx += 1;
                }
                5 => {
                    state.method = method_addr;
                    state.subchannel = subchannel;
                    state.method_count = method_count;
                    state.increment_once = true;
                    state.non_incrementing = false;
                    cmd_idx += 1;
                }
                4 => {
                    out_runs[out_idx] = GpfifoRunEntryV3 {
                        gpu_va,
                        word_offset: cmd_idx as u32,
                        word_count: 1,
                        imm_or_flags: immd_data,
                        method_address: method_addr as u16,
                        subchannel: subchannel as u8,
                        kind: GPFIFO_RUN_IMM_METHOD,
                    };
                    out_idx += 1;
                    cmd_idx += 1;
                }
                _ => {
                    cmd_idx += 1;
                }
            }
        }
    }

    (out_idx, cmd_idx)
}
