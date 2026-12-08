use crate::types::*;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum IpcParseError {
    BufferTooSmall,
    InvalidHeader,
    CountOutOfRange,
}

#[inline(always)]
fn get_pad_size_16(position: i64) -> i64 {
    let rem = position & 0xf;
    if rem != 0 {
        0x10 - rem
    } else {
        0
    }
}

pub fn parse_ipc_message(data: &[u8], cmd_ptr: i64) -> Result<ParsedIpcMessage, IpcParseError> {
    let mut msg = ParsedIpcMessage::default();
    // SAFETY: `msg` is stack-allocated and uniquely borrowed for writes of `ParsedIpcMessage`.
    unsafe {
        parse_ipc_message_into(data, cmd_ptr, &mut msg as *mut ParsedIpcMessage)?;
    }
    Ok(msg)
}

#[derive(Clone, Copy)]
struct ParsedLayout {
    msg_type: u32,
    ptr_buff_count: usize,
    send_buff_count: usize,
    recv_buff_count: usize,
    xchg_buff_count: usize,
    hnd_desc_enable: bool,
    has_pid: bool,
    pid: u64,
    copy_size: usize,
    move_size: usize,
    handle_pos: usize,
    ptr_buff_pos: usize,
    raw_data_offset: usize,
    raw_data_length: usize,
    recv_list_pos: usize,
    recv_list_count: usize,
}

#[inline(always)]
fn read_u32_at(data: &[u8], pos: &mut usize) -> Result<u32, IpcParseError> {
    if *pos + 4 > data.len() {
        return Err(IpcParseError::BufferTooSmall);
    }
    let val = u32::from_le_bytes([data[*pos], data[*pos + 1], data[*pos + 2], data[*pos + 3]]);
    *pos += 4;
    Ok(val)
}

#[inline(always)]
fn read_u64_at(data: &[u8], pos: &mut usize) -> Result<u64, IpcParseError> {
    if *pos + 8 > data.len() {
        return Err(IpcParseError::BufferTooSmall);
    }
    let val = u64::from_le_bytes([
        data[*pos],
        data[*pos + 1],
        data[*pos + 2],
        data[*pos + 3],
        data[*pos + 4],
        data[*pos + 5],
        data[*pos + 6],
        data[*pos + 7],
    ]);
    *pos += 8;
    Ok(val)
}

/// Validates all header offsets and total payload bounds before any write to `out`.
fn preflight_ipc_layout(data: &[u8], cmd_ptr: i64) -> Result<ParsedLayout, IpcParseError> {
    if data.len() < 8 {
        return Err(IpcParseError::BufferTooSmall);
    }

    let mut pos = 0usize;
    let word0 = read_u32_at(data, &mut pos)?;
    let word1 = read_u32_at(data, &mut pos)?;

    let msg_type = word0 & 0xffff;
    let ptr_buff_count = ((word0 >> 16) & 0xf) as usize;
    let send_buff_count = ((word0 >> 20) & 0xf) as usize;
    let recv_buff_count = ((word0 >> 24) & 0xf) as usize;
    let xchg_buff_count = ((word0 >> 28) & 0xf) as usize;

    let mut raw_data_size = ((word1 & 0x3ff) * 4) as usize;
    let recv_list_flags = ((word1 >> 10) & 0xf) as i32;
    let hnd_desc_enable = ((word1 >> 31) & 0x1) != 0;

    let (has_pid, pid, copy_size, move_size, handle_pos) = if hnd_desc_enable {
        let h_word = read_u32_at(data, &mut pos)?;
        let has_pid = (h_word & 1) != 0;
        let pid = if has_pid {
            read_u64_at(data, &mut pos)?
        } else {
            0
        };
        let copy_size = ((h_word >> 1) & 0xf) as usize;
        let move_size = ((h_word >> 5) & 0xf) as usize;
        let handle_pos = pos;
        pos = pos
            .checked_add((copy_size + move_size) * 4)
            .filter(|&end| end <= data.len())
            .ok_or(IpcParseError::BufferTooSmall)?;
        (has_pid, pid, copy_size, move_size, handle_pos)
    } else {
        (false, 0, 0, 0, pos)
    };

    let ptr_buff_pos = pos;
    let desc_bytes =
        ptr_buff_count * 8 + (send_buff_count + recv_buff_count + xchg_buff_count) * 12;
    pos = pos
        .checked_add(desc_bytes)
        .filter(|&end| end <= data.len())
        .ok_or(IpcParseError::BufferTooSmall)?;

    let recv_list_pos = pos
        .checked_add(raw_data_size)
        .ok_or(IpcParseError::BufferTooSmall)?;

    // CMIF padding requirements: Only CMIF has the padding requirements (Type < TipcCloseSession = 0xF)
    let raw_data_offset = if msg_type < IpcMessageType::TipcCloseSession as u32 && raw_data_size > 0
    {
        let pad0 = get_pad_size_16((pos as i64) + cmd_ptr) as usize;
        raw_data_size = raw_data_size.saturating_sub(pad0);
        (pos + pad0).min(recv_list_pos)
    } else {
        pos
    };

    let mut recv_list_count = recv_list_flags - 2;
    if recv_list_count == 0 {
        recv_list_count = 1;
    } else if recv_list_count < 0 {
        recv_list_count = 0;
    }
    let recv_list_count = recv_list_count as usize;

    if raw_data_offset + raw_data_size > data.len() {
        return Err(IpcParseError::BufferTooSmall);
    }
    if recv_list_pos
        .checked_add(recv_list_count * 8)
        .is_none_or(|end| end > data.len())
    {
        return Err(IpcParseError::BufferTooSmall);
    }

    Ok(ParsedLayout {
        msg_type,
        ptr_buff_count,
        send_buff_count,
        recv_buff_count,
        xchg_buff_count,
        hnd_desc_enable,
        has_pid,
        pid,
        copy_size,
        move_size,
        handle_pos,
        ptr_buff_pos,
        raw_data_offset,
        raw_data_length: raw_data_size,
        recv_list_pos,
        recv_list_count,
    })
}

#[inline(always)]
unsafe fn write_parsed_handles(
    data: &[u8],
    layout: &ParsedLayout,
    handle_desc_ptr: *mut IpcHandleDescriptor,
) {
    std::ptr::addr_of_mut!((*handle_desc_ptr).has_pid).write(u32::from(layout.has_pid));
    std::ptr::addr_of_mut!((*handle_desc_ptr)._padding).write(0);
    std::ptr::addr_of_mut!((*handle_desc_ptr).pid).write(layout.pid);
    std::ptr::addr_of_mut!((*handle_desc_ptr).copy_count).write(layout.copy_size as u32);
    std::ptr::addr_of_mut!((*handle_desc_ptr).move_count).write(layout.move_size as u32);

    if !layout.hnd_desc_enable {
        return;
    }

    let mut pos = layout.handle_pos;
    let copy_handles_ptr = std::ptr::addr_of_mut!((*handle_desc_ptr).copy_handles).cast::<i32>();
    for i in 0..layout.copy_size {
        let handle =
            u32::from_le_bytes([data[pos], data[pos + 1], data[pos + 2], data[pos + 3]]) as i32;
        pos += 4;
        if i < MAX_HANDLES {
            copy_handles_ptr.add(i).write(handle);
        }
    }

    let move_handles_ptr = std::ptr::addr_of_mut!((*handle_desc_ptr).move_handles).cast::<i32>();
    for i in 0..layout.move_size {
        let handle =
            u32::from_le_bytes([data[pos], data[pos + 1], data[pos + 2], data[pos + 3]]) as i32;
        pos += 4;
        if i < MAX_HANDLES {
            move_handles_ptr.add(i).write(handle);
        }
    }
}

#[inline(always)]
unsafe fn write_parsed_buff_descs(
    data: &[u8],
    pos: &mut usize,
    count: usize,
    out_buffs: *mut IpcBufferDesc,
) {
    for i in 0..count {
        let p = *pos;
        let w0 = u32::from_le_bytes([data[p], data[p + 1], data[p + 2], data[p + 3]]) as u64;
        let w1 = u32::from_le_bytes([data[p + 4], data[p + 5], data[p + 6], data[p + 7]]) as u64;
        let w2 = u32::from_le_bytes([data[p + 8], data[p + 9], data[p + 10], data[p + 11]]) as u64;
        *pos = p + 12;

        let mut position = w1;
        position |= (w2 << 4) & 0x0f_0000_0000;
        position |= (w2 << 34) & 0x70_0000_0000;

        let mut size = w0;
        size |= (w2 << 8) & 0x0f_0000_0000;

        let flags = (w2 & 3) as u8;

        // Entries past MAX_BUFFERS are still skipped cleanly.
        if i < MAX_BUFFERS {
            out_buffs.add(i).write(IpcBufferDesc {
                position,
                size,
                flags,
                _padding: [0; 7],
            });
        }
    }
}

/// Parses an IPC message directly into `out` without zero-initializing unused tail slots.
///
/// # Safety
/// - `out` must be valid for aligned (`align_of::<ParsedIpcMessage>()`) writes of
///   `ParsedIpcMessage`, and must not alias or overlap `data`.
/// - On `Ok(())`, all scalar header fields and array elements `0..min(count, MAX_*)` are
///   initialized; trailing array slots `count..MAX_*` and implicit padding remain untouched.
/// - On `Err(_)`, `*out` is left unmodified.
pub unsafe fn parse_ipc_message_into(
    data: &[u8],
    cmd_ptr: i64,
    out: *mut ParsedIpcMessage,
) -> Result<(), IpcParseError> {
    let layout = preflight_ipc_layout(data, cmd_ptr)?;

    std::ptr::addr_of_mut!((*out).msg_type).write(layout.msg_type);
    std::ptr::addr_of_mut!((*out).handle_desc_enabled).write(u32::from(layout.hnd_desc_enable));

    write_parsed_handles(data, &layout, std::ptr::addr_of_mut!((*out).handle_desc));

    let mut pos = layout.ptr_buff_pos;
    std::ptr::addr_of_mut!((*out).ptr_buff_count).write(layout.ptr_buff_count as u32);
    let ptr_buffs_ptr = std::ptr::addr_of_mut!((*out).ptr_buffs).cast::<IpcPtrBufferDesc>();
    for i in 0..layout.ptr_buff_count {
        let w0 =
            u32::from_le_bytes([data[pos], data[pos + 1], data[pos + 2], data[pos + 3]]) as u64;
        let w1 =
            u32::from_le_bytes([data[pos + 4], data[pos + 5], data[pos + 6], data[pos + 7]]) as u64;
        pos += 8;

        let mut position = w1;
        position |= (w0 << 20) & 0x0f_0000_0000;
        position |= (w0 << 30) & 0x70_0000_0000;

        let mut index = (w0 as u32) & 0x03f;
        index |= ((w0 as u32) >> 3) & 0x1c0;

        let size = (w0 >> 16) as u16 as u64;

        if i < MAX_BUFFERS {
            ptr_buffs_ptr.add(i).write(IpcPtrBufferDesc {
                position,
                size,
                index,
                _padding: 0,
            });
        }
    }

    std::ptr::addr_of_mut!((*out).send_buff_count).write(layout.send_buff_count as u32);
    write_parsed_buff_descs(
        data,
        &mut pos,
        layout.send_buff_count,
        std::ptr::addr_of_mut!((*out).send_buffs).cast::<IpcBufferDesc>(),
    );

    std::ptr::addr_of_mut!((*out).recv_buff_count).write(layout.recv_buff_count as u32);
    write_parsed_buff_descs(
        data,
        &mut pos,
        layout.recv_buff_count,
        std::ptr::addr_of_mut!((*out).recv_buffs).cast::<IpcBufferDesc>(),
    );

    std::ptr::addr_of_mut!((*out).xchg_buff_count).write(layout.xchg_buff_count as u32);
    write_parsed_buff_descs(
        data,
        &mut pos,
        layout.xchg_buff_count,
        std::ptr::addr_of_mut!((*out).xchg_buffs).cast::<IpcBufferDesc>(),
    );

    std::ptr::addr_of_mut!((*out).raw_data_offset).write(layout.raw_data_offset as u32);
    std::ptr::addr_of_mut!((*out).raw_data_length).write(layout.raw_data_length as u32);

    pos = layout.recv_list_pos;
    std::ptr::addr_of_mut!((*out).recv_list_count).write(layout.recv_list_count as u32);
    std::ptr::addr_of_mut!((*out)._reserved).write(0);
    let recv_list_ptr =
        std::ptr::addr_of_mut!((*out).recv_list_buffs).cast::<IpcRecvListBufferDesc>();
    for i in 0..layout.recv_list_count {
        let packed_value = read_u64_at(data, &mut pos).unwrap_or(0);
        let position = packed_value & 0xffff_ffff_ffff;
        let size = (packed_value >> 48) as u16 as u64;

        if i < MAX_BUFFERS {
            recv_list_ptr
                .add(i)
                .write(IpcRecvListBufferDesc { position, size });
        }
    }

    Ok(())
}
