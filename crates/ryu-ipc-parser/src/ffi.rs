use crate::parser::parse_ipc_message_into;
use crate::serializer::{serialize_cmif_view, serialize_tipc_view, ActiveIpcView};
use crate::types::*;
use std::ptr::addr_of;
use std::slice;

pub const RYU_IPC_VERSION: u32 = 0x0001_0000;

/// Kept for compatibility with existing bindings; same value as `ryu_ipc_parser_version`.
#[no_mangle]
pub extern "C" fn ryu_ipc_version() -> u32 {
    RYU_IPC_VERSION
}

#[no_mangle]
pub extern "C" fn ryu_ipc_parser_version() -> u32 {
    RYU_IPC_VERSION
}

/// # Safety
/// - `data` must be valid for reads of `data_len` bytes, and `out` must be aligned to
///   `align_of::<ParsedIpcMessage>()` (8 bytes) and valid for writes of `ParsedIpcMessage`.
/// - `out` must not overlap `data`. Either pointer being null returns `-1`.
/// - On `0` (`Ok`), fixed header fields and active array slots `0..min(count, MAX_*)` are
///   initialized; unused tail slots and implicit padding remain untouched. On `-2` (`Err`),
///   `*out` is left unmodified.
#[no_mangle]
pub unsafe extern "C" fn ryu_ipc_parse(
    data: *const u8,
    data_len: usize,
    cmd_ptr: i64,
    out: *mut ParsedIpcMessage,
) -> i32 {
    if data.is_null() || out.is_null() || data_len < 8 {
        return -1;
    }

    let input_slice = slice::from_raw_parts(data, data_len);
    match parse_ipc_message_into(input_slice, cmd_ptr, out) {
        Ok(()) => 0,
        Err(_) => -2,
    }
}

/// # Safety
/// `msg` must point to an aligned `ParsedIpcMessage` whose scalar header fields and active
/// `0..count` array elements are initialized; `raw_data` must be null or valid for reads of
/// `raw_len` bytes; `out_buf` must be valid for writes of `out_cap` bytes (non-overlapping with
/// inputs); and `out_len` must be valid for writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_ipc_serialize_cmif(
    msg: *const ParsedIpcMessage,
    raw_data: *const u8,
    raw_len: usize,
    cmd_ptr: i64,
    recv_list_addr: u64,
    out_buf: *mut u8,
    out_cap: usize,
    out_len: *mut usize,
) -> i32 {
    if msg.is_null() || out_buf.is_null() || out_len.is_null() {
        return -1;
    }

    let raw_slice = if raw_data.is_null() || raw_len == 0 {
        &[]
    } else {
        slice::from_raw_parts(raw_data, raw_len)
    };

    let out_slice = slice::from_raw_parts_mut(out_buf, out_cap);

    let view = match ActiveIpcView::from_raw(msg, true) {
        Ok(v) => v,
        Err(_) => return -2,
    };

    match serialize_cmif_view(&view, raw_slice, cmd_ptr, recv_list_addr, out_slice) {
        Ok(written) => {
            *out_len = written;
            0
        }
        Err(_) => -2,
    }
}

/// # Safety
/// `msg` must point to an aligned `ParsedIpcMessage` whose scalar header fields and active
/// `0..count` array elements are initialized; `raw_data` must be null or valid for reads of
/// `raw_len` bytes; `out_buf` must be valid for writes of `out_cap` bytes (non-overlapping with
/// inputs); and `out_len` must be valid for writing one `usize`.
#[no_mangle]
pub unsafe extern "C" fn ryu_ipc_serialize_tipc(
    msg: *const ParsedIpcMessage,
    raw_data: *const u8,
    raw_len: usize,
    out_buf: *mut u8,
    out_cap: usize,
    out_len: *mut usize,
) -> i32 {
    if msg.is_null() || out_buf.is_null() || out_len.is_null() {
        return -1;
    }

    let raw_slice = if raw_data.is_null() || raw_len == 0 {
        &[]
    } else {
        slice::from_raw_parts(raw_data, raw_len)
    };

    let out_slice = slice::from_raw_parts_mut(out_buf, out_cap);

    let view = match ActiveIpcView::from_raw(msg, false) {
        Ok(v) => v,
        Err(_) => return -2,
    };

    match serialize_tipc_view(&view, raw_slice, out_slice) {
        Ok(written) => {
            *out_len = written;
            0
        }
        Err(_) => -2,
    }
}

/// # Safety
/// `msg` must point to an aligned `ParsedIpcMessage` whose scalar counts and active
/// `0..min(count, MAX_BUFFERS)` descriptors are initialized; `out_pos` and `out_size` must
/// each be valid for writing one `u64`. Any of them being null returns `-1`.
#[no_mangle]
pub unsafe extern "C" fn ryu_ipc_get_buffer_0x21(
    msg: *const ParsedIpcMessage,
    index: u32,
    out_pos: *mut u64,
    out_size: *mut u64,
) -> i32 {
    if msg.is_null() || out_pos.is_null() || out_size.is_null() {
        return -1;
    }

    let idx = index as usize;
    if idx < MAX_BUFFERS {
        let ptr_count = addr_of!((*msg).ptr_buff_count).read() as usize;
        if ptr_count > idx {
            let desc = addr_of!((*msg).ptr_buffs)
                .cast::<IpcPtrBufferDesc>()
                .add(idx)
                .read();
            if desc.position != 0 {
                *out_pos = desc.position;
                *out_size = desc.size;
                return 0;
            }
        }

        let send_count = addr_of!((*msg).send_buff_count).read() as usize;
        if send_count > idx {
            let desc = addr_of!((*msg).send_buffs)
                .cast::<IpcBufferDesc>()
                .add(idx)
                .read();
            *out_pos = desc.position;
            *out_size = desc.size;
            return 0;
        }
    }

    *out_pos = 0;
    *out_size = 0;
    0
}

/// # Safety
/// `msg` must point to an aligned `ParsedIpcMessage` whose scalar counts and active
/// `0..min(count, MAX_BUFFERS)` descriptors are initialized; `out_pos` and `out_size` must
/// each be valid for writing one `u64`. Any of them being null returns `-1`.
#[no_mangle]
pub unsafe extern "C" fn ryu_ipc_get_buffer_0x22(
    msg: *const ParsedIpcMessage,
    index: u32,
    out_pos: *mut u64,
    out_size: *mut u64,
) -> i32 {
    if msg.is_null() || out_pos.is_null() || out_size.is_null() {
        return -1;
    }

    let idx = index as usize;
    if idx < MAX_BUFFERS {
        let recv_list_count = addr_of!((*msg).recv_list_count).read() as usize;
        if recv_list_count > idx {
            let desc = addr_of!((*msg).recv_list_buffs)
                .cast::<IpcRecvListBufferDesc>()
                .add(idx)
                .read();
            if desc.position != 0 {
                *out_pos = desc.position;
                *out_size = desc.size;
                return 0;
            }
        }

        let recv_count = addr_of!((*msg).recv_buff_count).read() as usize;
        if recv_count > idx {
            let desc = addr_of!((*msg).recv_buffs)
                .cast::<IpcBufferDesc>()
                .add(idx)
                .read();
            *out_pos = desc.position;
            *out_size = desc.size;
            return 0;
        }
    }

    *out_pos = 0;
    *out_size = 0;
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn version_matches_constant() {
        assert_eq!(ryu_ipc_parser_version(), RYU_IPC_VERSION);
        assert_eq!(ryu_ipc_version(), RYU_IPC_VERSION);
    }

    #[test]
    fn null_pointers_are_rejected() {
        let data = [0u8; 16];
        let mut msg = ParsedIpcMessage::default();
        let mut out = [0u8; 64];
        let mut out_len = 0usize;
        let (mut pos, mut size) = (0u64, 0u64);
        unsafe {
            assert_eq!(ryu_ipc_parse(ptr::null(), 16, 0, &mut msg), -1);
            assert_eq!(ryu_ipc_parse(data.as_ptr(), 16, 0, ptr::null_mut()), -1);

            assert_eq!(
                ryu_ipc_serialize_cmif(
                    ptr::null(),
                    data.as_ptr(),
                    16,
                    0,
                    0,
                    out.as_mut_ptr(),
                    out.len(),
                    &mut out_len
                ),
                -1
            );
            assert_eq!(
                ryu_ipc_serialize_cmif(
                    &msg,
                    data.as_ptr(),
                    16,
                    0,
                    0,
                    ptr::null_mut(),
                    out.len(),
                    &mut out_len
                ),
                -1
            );
            assert_eq!(
                ryu_ipc_serialize_cmif(
                    &msg,
                    data.as_ptr(),
                    16,
                    0,
                    0,
                    out.as_mut_ptr(),
                    out.len(),
                    ptr::null_mut()
                ),
                -1
            );

            assert_eq!(
                ryu_ipc_serialize_tipc(
                    ptr::null(),
                    data.as_ptr(),
                    16,
                    out.as_mut_ptr(),
                    out.len(),
                    &mut out_len
                ),
                -1
            );
            assert_eq!(
                ryu_ipc_serialize_tipc(
                    &msg,
                    data.as_ptr(),
                    16,
                    ptr::null_mut(),
                    out.len(),
                    &mut out_len
                ),
                -1
            );
            assert_eq!(
                ryu_ipc_serialize_tipc(
                    &msg,
                    data.as_ptr(),
                    16,
                    out.as_mut_ptr(),
                    out.len(),
                    ptr::null_mut()
                ),
                -1
            );

            assert_eq!(
                ryu_ipc_get_buffer_0x21(ptr::null(), 0, &mut pos, &mut size),
                -1
            );
            assert_eq!(
                ryu_ipc_get_buffer_0x21(&msg, 0, ptr::null_mut(), &mut size),
                -1
            );
            assert_eq!(
                ryu_ipc_get_buffer_0x21(&msg, 0, &mut pos, ptr::null_mut()),
                -1
            );
            assert_eq!(
                ryu_ipc_get_buffer_0x22(ptr::null(), 0, &mut pos, &mut size),
                -1
            );
            assert_eq!(
                ryu_ipc_get_buffer_0x22(&msg, 0, ptr::null_mut(), &mut size),
                -1
            );
            assert_eq!(
                ryu_ipc_get_buffer_0x22(&msg, 0, &mut pos, ptr::null_mut()),
                -1
            );
        }
    }

    #[test]
    fn poisoned_maybe_uninit_parse_serialize_and_truncated_error_preserve_out() {
        use std::mem::MaybeUninit;

        // Build a valid CMIF frame with handle desc (pid + 1 copy + 1 move), 1 ptr, 1 send,
        // 1 recv, and 1 recv_list entry.
        let mut msg = ParsedIpcMessage {
            msg_type: IpcMessageType::Request as u32,
            handle_desc_enabled: 1,
            ptr_buff_count: 1,
            send_buff_count: 1,
            recv_buff_count: 1,
            ..Default::default()
        };
        msg.handle_desc.has_pid = 1;
        msg.handle_desc.pid = 0x1122_3344_5566_7788;
        msg.handle_desc.copy_count = 1;
        msg.handle_desc.copy_handles[0] = 0x101;
        msg.handle_desc.move_count = 1;
        msg.handle_desc.move_handles[0] = 0x202;
        msg.ptr_buffs[0] = IpcPtrBufferDesc {
            position: 0x0010_2030_4050,
            size: 0x180,
            index: 3,
            _padding: 0,
        };
        msg.send_buffs[0] = IpcBufferDesc {
            position: 0x0001_0002_0000,
            size: 0x1000,
            flags: 1,
            _padding: [0; 7],
        };
        msg.recv_buffs[0] = IpcBufferDesc {
            position: 0x0003_0004_0000,
            size: 0x2000,
            flags: 2,
            _padding: [0; 7],
        };

        let raw = [b'S', b'F', b'C', b'I', 1, 0, 0, 0];
        let mut wire = [0u8; 256];
        let mut wire_len = 0usize;
        let rc = unsafe {
            ryu_ipc_serialize_cmif(
                &msg,
                raw.as_ptr(),
                raw.len(),
                0x1000,
                0,
                wire.as_mut_ptr(),
                wire.len(),
                &mut wire_len,
            )
        };
        assert_eq!(rc, 0);

        // Truncated input must return -2 WITHOUT mutating poisoned `*out`.
        let poisoned_bytes = [0xAAu8; std::mem::size_of::<ParsedIpcMessage>()];
        let mut uninit_msg = MaybeUninit::<ParsedIpcMessage>::uninit();
        unsafe {
            ptr::copy_nonoverlapping(
                poisoned_bytes.as_ptr(),
                uninit_msg.as_mut_ptr().cast::<u8>(),
                poisoned_bytes.len(),
            );
            assert_eq!(
                ryu_ipc_parse(wire.as_ptr(), wire_len - 4, 0x1000, uninit_msg.as_mut_ptr()),
                -2
            );
            let mut after_err = [0u8; std::mem::size_of::<ParsedIpcMessage>()];
            ptr::copy_nonoverlapping(
                uninit_msg.as_ptr().cast::<u8>(),
                after_err.as_mut_ptr(),
                after_err.len(),
            );
            assert_eq!(after_err, poisoned_bytes);

            // Successful parse on poisoned MaybeUninit initializes all active slots and works
            // cleanly with serialize / get_buffer FFI entry points (without UB on tail slots).
            assert_eq!(
                ryu_ipc_parse(wire.as_ptr(), wire_len, 0x1000, uninit_msg.as_mut_ptr()),
                0
            );
            let p = uninit_msg.as_ptr();
            assert_eq!(addr_of!((*p).msg_type).read(), msg.msg_type);
            assert_eq!(addr_of!((*p).handle_desc_enabled).read(), 1);
            assert_eq!(addr_of!((*p).ptr_buff_count).read(), 1);
            assert_eq!(addr_of!((*p).send_buff_count).read(), 1);
            assert_eq!(addr_of!((*p).recv_buff_count).read(), 1);

            let (mut pos, mut size) = (0u64, 0u64);
            assert_eq!(ryu_ipc_get_buffer_0x21(p, 0, &mut pos, &mut size), 0);
            assert_eq!((pos, size), (0x0010_2030_4050, 0x180));
            assert_eq!(ryu_ipc_get_buffer_0x21(p, 99, &mut pos, &mut size), 0);
            assert_eq!((pos, size), (0, 0));

            let mut rt_wire = [0u8; 256];
            let mut rt_len = 0usize;
            assert_eq!(
                ryu_ipc_serialize_cmif(
                    p,
                    raw.as_ptr(),
                    raw.len(),
                    0x1000,
                    0,
                    rt_wire.as_mut_ptr(),
                    rt_wire.len(),
                    &mut rt_len
                ),
                0
            );
            assert_eq!(&wire[..wire_len], &rt_wire[..rt_len]);

            // No-handle-descriptor path on poisoned MaybeUninit also zeros handle scalars.
            msg.handle_desc_enabled = 0;
            let mut plain_len = 0usize;
            assert_eq!(
                ryu_ipc_serialize_cmif(
                    &msg,
                    raw.as_ptr(),
                    4,
                    0,
                    0,
                    wire.as_mut_ptr(),
                    wire.len(),
                    &mut plain_len
                ),
                0
            );
            assert_eq!(
                ryu_ipc_parse(wire.as_ptr(), plain_len, 0, uninit_msg.as_mut_ptr()),
                0
            );
            let hnd_ptr = addr_of!((*p).handle_desc);
            assert_eq!(addr_of!((*p).handle_desc_enabled).read(), 0);
            assert_eq!(addr_of!((*hnd_ptr).has_pid).read(), 0);
            assert_eq!(addr_of!((*hnd_ptr).pid).read(), 0);
            assert_eq!(addr_of!((*hnd_ptr).copy_count).read(), 0);
            assert_eq!(addr_of!((*hnd_ptr).move_count).read(), 0);
        }
    }
}
