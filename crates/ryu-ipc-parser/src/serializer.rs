use crate::types::*;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum IpcSerializeError {
    OutputBufferTooSmall,
    InvalidData,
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

/// Largest count representable in the 4-bit header fields.
const MAX_HEADER_COUNT: u32 = 0xf;

#[inline(always)]
fn write_u32(val: u32, out: &mut [u8], pos: &mut usize) {
    out[*pos..*pos + 4].copy_from_slice(&val.to_le_bytes());
    *pos += 4;
}

#[inline(always)]
fn write_u64(val: u64, out: &mut [u8], pos: &mut usize) {
    out[*pos..*pos + 8].copy_from_slice(&val.to_le_bytes());
    *pos += 8;
}

/// Rejects counts that do not fit the 4-bit header fields (they would be
/// truncated in the header while the full count is written to the stream).
fn validate_counts(msg: &ParsedIpcMessage, include_ptr: bool) -> Result<(), IpcSerializeError> {
    let ptr = if include_ptr { msg.ptr_buff_count } else { 0 };
    let (copy, mov) = if msg.handle_desc_enabled != 0 {
        (msg.handle_desc.copy_count, msg.handle_desc.move_count)
    } else {
        (0, 0)
    };
    let counts = [
        msg.send_buff_count,
        msg.recv_buff_count,
        msg.xchg_buff_count,
        ptr,
        copy,
        mov,
    ];
    if counts.iter().any(|&c| c > MAX_HEADER_COUNT) {
        return Err(IpcSerializeError::InvalidData);
    }
    Ok(())
}

/// Active-slice view over a `ParsedIpcMessage`, allowing safe serialization from
/// partially-initialized (`MaybeUninit`) structs whose active `0..count` slots were populated.
pub(crate) struct ActiveIpcView<'a> {
    pub msg_type: u32,
    pub handle_desc_enabled: bool,
    pub has_pid: bool,
    pub pid: u64,
    pub copy_handles: &'a [i32],
    pub move_handles: &'a [i32],
    pub ptr_buffs: &'a [IpcPtrBufferDesc],
    pub send_buffs: &'a [IpcBufferDesc],
    pub recv_buffs: &'a [IpcBufferDesc],
    pub xchg_buffs: &'a [IpcBufferDesc],
}

impl<'a> ActiveIpcView<'a> {
    fn from_ref(msg: &'a ParsedIpcMessage, include_ptr: bool) -> Result<Self, IpcSerializeError> {
        validate_counts(msg, include_ptr)?;
        let hnd = msg.handle_desc_enabled != 0;
        let (has_pid, pid, copy_count, move_count) = if hnd {
            (
                msg.handle_desc.has_pid != 0,
                msg.handle_desc.pid,
                msg.handle_desc.copy_count as usize,
                msg.handle_desc.move_count as usize,
            )
        } else {
            (false, 0, 0, 0)
        };
        Ok(Self {
            msg_type: msg.msg_type,
            handle_desc_enabled: hnd,
            has_pid,
            pid,
            copy_handles: &msg.handle_desc.copy_handles[..copy_count],
            move_handles: &msg.handle_desc.move_handles[..move_count],
            ptr_buffs: &msg.ptr_buffs[..msg.ptr_buff_count as usize],
            send_buffs: &msg.send_buffs[..msg.send_buff_count as usize],
            recv_buffs: &msg.recv_buffs[..msg.recv_buff_count as usize],
            xchg_buffs: &msg.xchg_buffs[..msg.xchg_buff_count as usize],
        })
    }

    /// # Safety
    /// `msg` must be aligned and readable for all fixed scalar header fields and active array
    /// ranges `0..min(count, MAX_*)`; unused tail elements past `count` need not be initialized.
    pub(crate) unsafe fn from_raw(
        msg: *const ParsedIpcMessage,
        include_ptr: bool,
    ) -> Result<Self, IpcSerializeError> {
        let msg_type = std::ptr::addr_of!((*msg).msg_type).read();
        let hnd = std::ptr::addr_of!((*msg).handle_desc_enabled).read() != 0;
        let ptr_count = std::ptr::addr_of!((*msg).ptr_buff_count).read();
        let send_count = std::ptr::addr_of!((*msg).send_buff_count).read();
        let recv_count = std::ptr::addr_of!((*msg).recv_buff_count).read();
        let xchg_count = std::ptr::addr_of!((*msg).xchg_buff_count).read();

        if !include_ptr && ptr_count != 0 {
            return Err(IpcSerializeError::InvalidData);
        }

        let hnd_ptr = std::ptr::addr_of!((*msg).handle_desc);
        let (has_pid, pid, copy_count, move_count) = if hnd {
            (
                std::ptr::addr_of!((*hnd_ptr).has_pid).read() != 0,
                std::ptr::addr_of!((*hnd_ptr).pid).read(),
                std::ptr::addr_of!((*hnd_ptr).copy_count).read(),
                std::ptr::addr_of!((*hnd_ptr).move_count).read(),
            )
        } else {
            (false, 0, 0, 0)
        };

        let check_ptr = if include_ptr { ptr_count } else { 0 };
        if [
            send_count, recv_count, xchg_count, check_ptr, copy_count, move_count,
        ]
        .iter()
        .any(|&c| c > MAX_HEADER_COUNT)
        {
            return Err(IpcSerializeError::InvalidData);
        }

        Ok(Self {
            msg_type,
            handle_desc_enabled: hnd,
            has_pid,
            pid,
            copy_handles: std::slice::from_raw_parts(
                std::ptr::addr_of!((*hnd_ptr).copy_handles).cast::<i32>(),
                copy_count as usize,
            ),
            move_handles: std::slice::from_raw_parts(
                std::ptr::addr_of!((*hnd_ptr).move_handles).cast::<i32>(),
                move_count as usize,
            ),
            ptr_buffs: std::slice::from_raw_parts(
                std::ptr::addr_of!((*msg).ptr_buffs).cast::<IpcPtrBufferDesc>(),
                ptr_count as usize,
            ),
            send_buffs: std::slice::from_raw_parts(
                std::ptr::addr_of!((*msg).send_buffs).cast::<IpcBufferDesc>(),
                send_count as usize,
            ),
            recv_buffs: std::slice::from_raw_parts(
                std::ptr::addr_of!((*msg).recv_buffs).cast::<IpcBufferDesc>(),
                recv_count as usize,
            ),
            xchg_buffs: std::slice::from_raw_parts(
                std::ptr::addr_of!((*msg).xchg_buffs).cast::<IpcBufferDesc>(),
                xchg_count as usize,
            ),
        })
    }
}

fn handle_stream_len_view(view: &ActiveIpcView<'_>) -> usize {
    if !view.handle_desc_enabled {
        return 0;
    }
    let mut len = 4;
    if view.has_pid {
        len += 8;
    }
    len += view.copy_handles.len() * 4;
    len += view.move_handles.len() * 4;
    len
}

fn write_handle_desc_view(view: &ActiveIpcView<'_>, out: &mut [u8], pos: &mut usize) {
    if !view.handle_desc_enabled {
        return;
    }
    let mut h_word = 0u32;
    if view.has_pid {
        h_word |= 1;
    }
    h_word |= ((view.copy_handles.len() as u32) & 0xf) << 1;
    h_word |= ((view.move_handles.len() as u32) & 0xf) << 5;
    write_u32(h_word, out, pos);

    if view.has_pid {
        write_u64(view.pid, out, pos);
    }

    for &handle in view.copy_handles {
        write_u32(handle as u32, out, pos);
    }

    for &handle in view.move_handles {
        write_u32(handle as u32, out, pos);
    }
}

/// Size in bytes of one send/receive/exchange (A/B/W) descriptor.
const BUFF_DESC_SIZE: usize = 12;

#[inline(always)]
fn buff_desc_bytes_view(view: &ActiveIpcView<'_>) -> usize {
    (view.send_buffs.len() + view.recv_buffs.len() + view.xchg_buffs.len()) * BUFF_DESC_SIZE
}

/// Encodes A/B/W descriptors in the order the parser (and HIPC) expects:
/// send, receive, exchange. Inverse of `IpcBuffDesc(BinaryReader)` in C#:
/// word0 = size[31:0], word1 = position[31:0],
/// word2 = flags[1:0] | position[38:36] << 2 | size[35:32] << 24 | position[35:32] << 28.
fn write_buff_descs_view(view: &ActiveIpcView<'_>, out: &mut [u8], pos: &mut usize) {
    for descs in [view.send_buffs, view.recv_buffs, view.xchg_buffs] {
        for desc in descs {
            let w0 = desc.size as u32;
            let w1 = desc.position as u32;
            let w2 = (desc.flags as u32 & 3)
                | (((desc.position >> 34) & 0x1c) as u32)
                | (((desc.size >> 8) & 0x0f00_0000) as u32)
                | (((desc.position >> 4) & 0xf000_0000) as u32);
            write_u32(w0, out, pos);
            write_u32(w1, out, pos);
            write_u32(w2, out, pos);
        }
    }
}

pub(crate) fn serialize_cmif_view(
    view: &ActiveIpcView<'_>,
    raw_data: &[u8],
    cmd_ptr: i64,
    recv_list_addr: u64,
    out: &mut [u8],
) -> Result<usize, IpcSerializeError> {
    let mut word0: u32 = view.msg_type & 0xffff;
    word0 |= ((view.ptr_buffs.len() as u32) & 0xf) << 16;
    word0 |= ((view.send_buffs.len() as u32) & 0xf) << 20;
    word0 |= ((view.recv_buffs.len() as u32) & 0xf) << 24;
    word0 |= ((view.xchg_buffs.len() as u32) & 0xf) << 28;

    let handle_stream_len = handle_stream_len_view(view);
    let buff_desc_len = buff_desc_bytes_view(view);

    let raw_len_orig = raw_data.len();
    let data_len_aligned = (raw_len_orig + 3) & !3;
    let raw_length = data_len_aligned;

    let offset_for_pad0 = cmd_ptr
        + 8
        + (handle_stream_len as i64)
        + ((view.ptr_buffs.len() as i64) * 8)
        + (buff_desc_len as i64);
    let pad0 = get_pad_size_16(offset_for_pad0) as usize;
    let pad1 = 0x10 - pad0;

    let total_data_words = (data_len_aligned + pad0 + pad1) / 4;
    let mut word1: u32 = ((total_data_words as u32) & 0x3ff) | (2 << 10);
    if view.handle_desc_enabled {
        word1 |= 1 << 31;
    }

    let total_len = 8
        + handle_stream_len
        + view.ptr_buffs.len() * 8
        + buff_desc_len
        + pad0
        + raw_length
        + pad1
        + 8; // recvListAddr (u64)

    if out.len() < total_len {
        return Err(IpcSerializeError::OutputBufferTooSmall);
    }

    let mut pos = 0usize;

    write_u32(word0, out, &mut pos);
    write_u32(word1, out, &mut pos);

    // Handle descriptor
    write_handle_desc_view(view, out, &mut pos);

    // Ptr buffs
    for desc in view.ptr_buffs {
        let mut w0: u32 = (((desc.position & 0x0f_0000_0000) >> 20) as u32)
            | (((desc.position & 0x70_0000_0000) >> 30) as u32);
        w0 |= desc.index & 0x03f;
        w0 |= (desc.index & 0x1c0) << 3;
        w0 |= (desc.size as u32) << 16;

        let w1: u32 = desc.position as u32;

        write_u32(w0, out, &mut pos);
        write_u32(w1, out, &mut pos);
    }

    // Send / receive / exchange buffer descriptors
    write_buff_descs_view(view, out, &mut pos);

    // pad0
    out[pos..pos + pad0].fill(0);
    pos += pad0;

    // raw data
    out[pos..pos + raw_len_orig].copy_from_slice(raw_data);
    pos += raw_len_orig;
    let pad_raw = raw_length - raw_len_orig;
    if pad_raw > 0 {
        out[pos..pos + pad_raw].fill(0);
        pos += pad_raw;
    }

    // pad1
    out[pos..pos + pad1].fill(0);
    pos += pad1;

    // recvListAddr
    write_u64(recv_list_addr, out, &mut pos);

    Ok(pos)
}

pub fn serialize_cmif(
    msg: &ParsedIpcMessage,
    raw_data: &[u8],
    cmd_ptr: i64,
    recv_list_addr: u64,
    out: &mut [u8],
) -> Result<usize, IpcSerializeError> {
    let view = ActiveIpcView::from_ref(msg, true)?;
    serialize_cmif_view(&view, raw_data, cmd_ptr, recv_list_addr, out)
}

pub(crate) fn serialize_tipc_view(
    view: &ActiveIpcView<'_>,
    raw_data: &[u8],
    out: &mut [u8],
) -> Result<usize, IpcSerializeError> {
    let mut word0: u32 = view.msg_type & 0xffff;
    word0 |= ((view.send_buffs.len() as u32) & 0xf) << 20;
    word0 |= ((view.recv_buffs.len() as u32) & 0xf) << 24;
    word0 |= ((view.xchg_buffs.len() as u32) & 0xf) << 28;

    let handle_stream_len = handle_stream_len_view(view);
    let buff_desc_len = buff_desc_bytes_view(view);

    let raw_len_orig = raw_data.len();
    let raw_len_aligned = (raw_len_orig + 3) & !3;
    let data_len_words = raw_len_aligned / 4;

    let mut word1: u32 = (data_len_words as u32) & 0x3ff;
    if view.handle_desc_enabled {
        word1 |= 1 << 31;
    }

    // Raw data is zero-padded to the word count advertised in the header.
    let total_len = 8 + handle_stream_len + buff_desc_len + raw_len_aligned;
    if out.len() < total_len {
        return Err(IpcSerializeError::OutputBufferTooSmall);
    }

    let mut pos = 0usize;

    write_u32(word0, out, &mut pos);
    write_u32(word1, out, &mut pos);

    write_handle_desc_view(view, out, &mut pos);

    write_buff_descs_view(view, out, &mut pos);

    out[pos..pos + raw_len_orig].copy_from_slice(raw_data);
    pos += raw_len_orig;
    let pad_raw = raw_len_aligned - raw_len_orig;
    out[pos..pos + pad_raw].fill(0);
    pos += pad_raw;

    Ok(pos)
}

pub fn serialize_tipc(
    msg: &ParsedIpcMessage,
    raw_data: &[u8],
    out: &mut [u8],
) -> Result<usize, IpcSerializeError> {
    if msg.ptr_buff_count != 0 {
        return Err(IpcSerializeError::InvalidData);
    }
    let view = ActiveIpcView::from_ref(msg, false)?;
    serialize_tipc_view(&view, raw_data, out)
}
