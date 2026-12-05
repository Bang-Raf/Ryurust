//! Parallel Nintendo Switch NSO0 loader (LZ4 decompression + SHA-256 verification)
//! and zero-LOH `.rodata` executable info scanner.

use crate::sha256::sha256_digest;

pub const NSO_HEADER_SIZE: usize = 0x100;
const NSO_MAGIC: &[u8; 4] = b"NSO0";
const PARALLEL_THRESHOLD_BYTES: usize = 65_536;

/// Parsed NSO0 header summary shared over FFI with C# (`NativeStorageFs.NsoHeaderInfo`).
#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RyuNsoHeaderInfo {
    pub text_mem_offset: u32,
    pub ro_mem_offset: u32,
    pub data_mem_offset: u32,
    pub text_size: u32,
    pub ro_size: u32,
    pub data_size: u32,
    pub bss_size: u32,
    pub required_raw_bytes: u32,
    pub build_id: [u8; 32],
}

#[derive(Clone, Copy, Debug)]
struct NsoSegmentSpec {
    file_offset: usize,
    mem_offset: usize,
    uncompressed_size: usize,
    raw_size: usize,
    is_compressed: bool,
    check_hash: bool,
    hash: [u8; 32],
}

#[derive(Clone, Copy, Debug)]
struct NsoParsedInternal {
    info: RyuNsoHeaderInfo,
    segments: [NsoSegmentSpec; 3],
    program_end: usize,
}

#[inline]
fn read_u32_le(buf: &[u8], offset: usize) -> u32 {
    u32::from_le_bytes([
        buf[offset],
        buf[offset + 1],
        buf[offset + 2],
        buf[offset + 3],
    ])
}

#[inline]
fn read_hash(buf: &[u8], offset: usize) -> [u8; 32] {
    let mut out = [0u8; 32];
    out.copy_from_slice(&buf[offset..offset + 32]);
    out
}

fn parse_nso_internal(hdr: &[u8]) -> Result<NsoParsedInternal, i32> {
    if hdr.len() < NSO_HEADER_SIZE {
        return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
    }
    if &hdr[0..4] != NSO_MAGIC || read_u32_le(hdr, 0x04) != 0 {
        return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
    }

    let flags = read_u32_le(hdr, 0x0C);
    let seg_offsets = [0x10usize, 0x20usize, 0x30usize];
    let comp_offsets = [0x60usize, 0x64usize, 0x68usize];
    let hash_offsets = [0xA0usize, 0xC0usize, 0xE0usize];

    let mut segs = [NsoSegmentSpec {
        file_offset: 0,
        mem_offset: 0,
        uncompressed_size: 0,
        raw_size: 0,
        is_compressed: false,
        check_hash: false,
        hash: [0u8; 32],
    }; 3];

    let mut required_raw = NSO_HEADER_SIZE;
    for i in 0..3 {
        let base = seg_offsets[i];
        let file_off = read_u32_le(hdr, base) as usize;
        let mem_off = read_u32_le(hdr, base + 4) as usize;
        let decomp_sz = read_u32_le(hdr, base + 8) as usize;
        let comp_sz = read_u32_le(hdr, comp_offsets[i]) as usize;
        let is_comp = (flags & (1u32 << i)) != 0;
        let check_hash = (flags & (1u32 << (i + 3))) != 0;
        let raw_sz = if is_comp { comp_sz } else { decomp_sz };

        if raw_sz > 0 {
            if file_off < NSO_HEADER_SIZE {
                return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
            }
            let raw_end = file_off
                .checked_add(raw_sz)
                .ok_or(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER)?;
            required_raw = required_raw.max(raw_end);
        }

        segs[i] = NsoSegmentSpec {
            file_offset: file_off,
            mem_offset: mem_off,
            uncompressed_size: decomp_sz,
            raw_size: raw_sz,
            is_compressed: is_comp,
            check_hash,
            hash: read_hash(hdr, hash_offsets[i]),
        };
    }

    let required_raw_u32 =
        u32::try_from(required_raw).map_err(|_| crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER)?;

    // Require non-overlapping monotonic layout: text <= ro <= data, fits u32 & isize.
    let text_end = segs[0]
        .mem_offset
        .checked_add(segs[0].uncompressed_size)
        .ok_or(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER)?;
    if text_end > segs[1].mem_offset {
        return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
    }
    let ro_end = segs[1]
        .mem_offset
        .checked_add(segs[1].uncompressed_size)
        .ok_or(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER)?;
    if ro_end > segs[2].mem_offset {
        return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
    }
    let program_end = segs[2]
        .mem_offset
        .checked_add(segs[2].uncompressed_size)
        .ok_or(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER)?;
    if u32::try_from(program_end).is_err() {
        return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
    }

    let mut build_id = [0u8; 32];
    build_id.copy_from_slice(&hdr[0x40..0x60]);

    let info = RyuNsoHeaderInfo {
        text_mem_offset: segs[0].mem_offset as u32,
        ro_mem_offset: segs[1].mem_offset as u32,
        data_mem_offset: segs[2].mem_offset as u32,
        text_size: segs[0].uncompressed_size as u32,
        ro_size: segs[1].uncompressed_size as u32,
        data_size: segs[2].uncompressed_size as u32,
        bss_size: read_u32_le(hdr, 0x3C),
        required_raw_bytes: required_raw_u32,
        build_id,
    };

    Ok(NsoParsedInternal {
        info,
        segments: segs,
        program_end,
    })
}

/// Parse an NSO0 header (`>= 0x100` bytes).
pub fn parse_nso_header(hdr: &[u8]) -> Result<RyuNsoHeaderInfo, i32> {
    parse_nso_internal(hdr).map(|p| p.info)
}

fn process_segment(raw_nso: &[u8], seg: &NsoSegmentSpec, dst: &mut [u8]) -> Result<(), i32> {
    if seg.uncompressed_size > 0 {
        let src_end = seg.file_offset + seg.raw_size;
        let src = raw_nso
            .get(seg.file_offset..src_end)
            .ok_or(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER)?;
        if seg.is_compressed {
            let written = lz4_flex::block::decompress_into(src, dst)
                .map_err(|_| crate::ffi::RYU_STORAGE_ERR_DECOMPRESS)?;
            if written != seg.uncompressed_size {
                return Err(crate::ffi::RYU_STORAGE_ERR_DECOMPRESS);
            }
        } else {
            if src.len() != dst.len() {
                return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
            }
            dst.copy_from_slice(src);
        }
    }

    if seg.check_hash && sha256_digest(dst) != seg.hash {
        return Err(crate::ffi::RYU_STORAGE_ERR_DECOMPRESS);
    }

    Ok(())
}

/// Decompress and verify `.text`, `.rodata`, and `.data` from `raw_nso` into `out_program`.
/// Only alignment gaps are zeroed; the three segment payloads are populated in parallel
/// via Rayon when beneficial and checked against their SHA-256 hashes while hot in cache.
pub fn load_nso_segments(raw_nso: &[u8], out_program: &mut [u8]) -> Result<RyuNsoHeaderInfo, i32> {
    let parsed = parse_nso_internal(raw_nso)?;
    if raw_nso.len() < parsed.info.required_raw_bytes as usize {
        return Err(crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER);
    }
    if out_program.len() < parsed.program_end {
        return Err(crate::ffi::RYU_STORAGE_ERR_CAPACITY);
    }

    let text_mem = parsed.segments[0].mem_offset;
    let text_end = text_mem + parsed.segments[0].uncompressed_size;
    let ro_mem = parsed.segments[1].mem_offset;
    let ro_end = ro_mem + parsed.segments[1].uncompressed_size;
    let data_mem = parsed.segments[2].mem_offset;
    let data_size = parsed.segments[2].uncompressed_size;

    let (prefix_and_text, after_text) = out_program.split_at_mut(text_end);
    prefix_and_text[..text_mem].fill(0);
    let text_dst = &mut prefix_and_text[text_mem..];

    let ro_rel_start = ro_mem - text_end;
    let ro_rel_end = ro_end - text_end;
    let (gap1_and_ro, after_ro) = after_text.split_at_mut(ro_rel_end);
    gap1_and_ro[..ro_rel_start].fill(0);
    let ro_dst = &mut gap1_and_ro[ro_rel_start..];

    let data_rel_start = data_mem - ro_end;
    let (gap2, data_and_tail) = after_ro.split_at_mut(data_rel_start);
    gap2.fill(0);
    let (data_dst, tail) = data_and_tail.split_at_mut(data_size);
    tail.fill(0);

    let total_decomp =
        parsed.segments[0].uncompressed_size + parsed.segments[1].uncompressed_size + data_size;

    #[cfg(feature = "parallel")]
    if total_decomp >= PARALLEL_THRESHOLD_BYTES {
        let (r0, (r1, r2)) = rayon::join(
            || process_segment(raw_nso, &parsed.segments[0], text_dst),
            || {
                rayon::join(
                    || process_segment(raw_nso, &parsed.segments[1], ro_dst),
                    || process_segment(raw_nso, &parsed.segments[2], data_dst),
                )
            },
        );
        r0?;
        r1?;
        r2?;
        return Ok(parsed.info);
    }

    process_segment(raw_nso, &parsed.segments[0], text_dst)?;
    process_segment(raw_nso, &parsed.segments[1], ro_dst)?;
    process_segment(raw_nso, &parsed.segments[2], data_dst)?;
    Ok(parsed.info)
}

#[inline(always)]
fn ascii_map(b: u8) -> u8 {
    if b < 0x80 {
        b
    } else {
        b'?'
    }
}

#[inline(always)]
fn is_printable_after_ascii_decode(b: u8) -> bool {
    // Encoding.ASCII.GetString maps 0x80..=0xFF -> '?' (0x3F), which is in [ -~] (0x20..=0x7E).
    // Only 0x00..=0x1F and 0x7F sit outside [ -~].
    b >= 0x20 && b != 0x7F
}

fn push_ascii_mapped(out: &mut Vec<u8>, bytes: &[u8]) {
    out.extend(bytes.iter().copied().map(ascii_map));
}

fn find_module_nss_regex_match(ro: &[u8]) -> Option<&[u8]> {
    // Exact equivalent of Regex(@"[a-z]:[\\/][ -~]{5,}\.nss", IgnoreCase | CultureInvariant)
    // run on Encoding.ASCII.GetString(ro).
    if ro.len() < 12 {
        return None;
    }
    let mut i = 0usize;
    let limit = ro.len() - 12;
    while i <= limit {
        let b0 = ro[i];
        if b0.is_ascii_alphabetic()
            && ro[i + 1] == b':'
            && (ro[i + 2] == b'\\' || ro[i + 2] == b'/')
        {
            let p = i + 3;
            let mut e = p;
            while e < ro.len() && is_printable_after_ascii_decode(ro[e]) {
                e += 1;
            }
            if e >= p + 9 {
                let mut k = e;
                while k >= p + 9 {
                    if ro[k - 4] == b'.'
                        && ro[k - 3].eq_ignore_ascii_case(&b'n')
                        && ro[k - 2].eq_ignore_ascii_case(&b's')
                        && ro[k - 1].eq_ignore_ascii_case(&b's')
                    {
                        return Some(&ro[i..k]);
                    }
                    k -= 1;
                }
            }
            // Wait: all bytes in [p..e] are in [ -~], including ':' and '\'/'/'. If no ".nss"
            // exists at index >= p + 9 inside [i..e], any s' in [p..e] would require '.nss' at
            // s' + 12 > p + 9 <= e inside the same maximal run ending at e, so none can match.
            i = e + 1;
        } else {
            i += 1;
        }
    }
    None
}

fn find_subslice(haystack: &[u8], needle: &[u8]) -> Option<usize> {
    if needle.is_empty() {
        return Some(0);
    }
    let first = needle[0];
    let mut pos = 0usize;
    while pos + needle.len() <= haystack.len() {
        let rel = haystack[pos..haystack.len() - needle.len() + 1]
            .iter()
            .position(|&b| b == first)?;
        let idx = pos + rel;
        if &haystack[idx..idx + needle.len()] == needle {
            return Some(idx);
        }
        pos = idx + 1;
    }
    None
}

/// Format the exact body of `NsoExecutable.PrintRoSectionInfo()` into `out_buf`
/// without allocating a managed UTF-16 `string` over `.rodata`.
///
/// On `RYU_STORAGE_ERR_CAPACITY`, returns `Err((RYU_STORAGE_ERR_CAPACITY, required_len))`
/// so callers can retry with an exact buffer size.
pub fn scan_ro_section_info(
    ro: &[u8],
    use_crlf: bool,
    out_buf: &mut [u8],
) -> Result<usize, (i32, usize)> {
    let nl: &[u8] = if use_crlf { b"\r\n" } else { b"\n" };
    let mut formatted = Vec::with_capacity(512);

    let mut header_module: Option<String> = None;
    if ro.len() >= 8 && i32::from_le_bytes([ro[0], ro[1], ro[2], ro[3]]) == 0 {
        let len = i32::from_le_bytes([ro[4], ro[5], ro[6], ro[7]]);
        if len > 0 {
            let len_us = len as usize;
            if let Some(slice) = ro.get(8..8usize.saturating_add(len_us)) {
                header_module = Some(String::from_utf8_lossy(slice).into_owned());
            } else {
                return Err((crate::ffi::RYU_STORAGE_ERR_CORRUPT_HEADER, 0));
            }
        }
    }

    formatted.extend_from_slice(b"    Module: ");
    if let Some(ref m) = header_module {
        formatted.extend_from_slice(m.as_bytes());
    } else if let Some(nss) = find_module_nss_regex_match(ro) {
        push_ascii_mapped(&mut formatted, nss);
    }
    formatted.extend_from_slice(nl);

    const SDK_VER_PREFIX: &[u8] = b"sdk_version: ";
    if let Some(pos) = find_subslice(ro, SDK_VER_PREFIX) {
        let ver_start = pos + SDK_VER_PREFIX.len();
        let mut ver_end = ver_start;
        while ver_end < ro.len() && (ro[ver_end].is_ascii_digit() || ro[ver_end] == b'.') {
            ver_end += 1;
        }
        formatted.extend_from_slice(b"    FS SDK Version: ");
        formatted.extend_from_slice(&ro[ver_start..ver_end]);
        formatted.extend_from_slice(nl);
    }

    const SDK_MW_PREFIX: &[u8] = b"SDK MW";
    let mut mw_pos = 0usize;
    let mut mw_count = 0usize;
    while let Some(rel) = find_subslice(&ro[mw_pos..], SDK_MW_PREFIX) {
        let start = mw_pos + rel;
        let mut end = start + SDK_MW_PREFIX.len();
        while end < ro.len() && is_printable_after_ascii_decode(ro[end]) {
            end += 1;
        }
        if mw_count == 0 {
            formatted.extend_from_slice(b"    SDK Libraries: ");
        } else {
            // C# PrintRoSectionInfo joins matches with literal "\n                   "
            formatted.extend_from_slice(b"\n                   ");
        }
        push_ascii_mapped(&mut formatted, &ro[start..end]);
        mw_count += 1;
        mw_pos = end;
    }
    if mw_count > 0 {
        formatted.extend_from_slice(nl);
    }

    while matches!(formatted.last(), Some(b'\r' | b'\n')) {
        formatted.pop();
    }

    let needed = formatted.len();
    if needed > out_buf.len() {
        return Err((crate::ffi::RYU_STORAGE_ERR_CAPACITY, needed));
    }
    out_buf[..needed].copy_from_slice(&formatted);
    Ok(needed)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn build_synthetic_nso(
        text: &[u8],
        ro: &[u8],
        data: &[u8],
        compress_mask: u32,
        hash_mask: u32,
    ) -> Vec<u8> {
        let mut raw_segs = [Vec::new(), Vec::new(), Vec::new()];
        let segs = [text, ro, data];
        for i in 0..3 {
            if (compress_mask & (1 << i)) != 0 {
                let mut dst = vec![0u8; lz4_flex::block::get_maximum_output_size(segs[i].len())];
                let n = lz4_flex::block::compress_into(segs[i], &mut dst).unwrap();
                dst.truncate(n);
                raw_segs[i] = dst;
            } else {
                raw_segs[i] = segs[i].to_vec();
            }
        }

        let f0 = NSO_HEADER_SIZE;
        let f1 = f0 + raw_segs[0].len();
        let f2 = f1 + raw_segs[1].len();
        let total_raw = f2 + raw_segs[2].len();

        let m0 = 0x100usize;
        let m1 = (m0 + text.len() + 0xFF) & !0xFF;
        let m2 = (m1 + ro.len() + 0xFF) & !0xFF;

        let mut out = vec![0u8; total_raw];
        out[0..4].copy_from_slice(NSO_MAGIC);
        out[0x0C..0x10].copy_from_slice(&(compress_mask | (hash_mask << 3)).to_le_bytes());

        let file_offs = [f0, f1, f2];
        let mem_offs = [m0, m1, m2];
        let hdr_bases = [0x10, 0x20, 0x30];
        let comp_offs = [0x60, 0x64, 0x68];
        let hash_offs = [0xA0, 0xC0, 0xE0];

        for i in 0..3 {
            out[hdr_bases[i]..hdr_bases[i] + 4]
                .copy_from_slice(&(file_offs[i] as u32).to_le_bytes());
            out[hdr_bases[i] + 4..hdr_bases[i] + 8]
                .copy_from_slice(&(mem_offs[i] as u32).to_le_bytes());
            out[hdr_bases[i] + 8..hdr_bases[i] + 12]
                .copy_from_slice(&(segs[i].len() as u32).to_le_bytes());
            out[comp_offs[i]..comp_offs[i] + 4]
                .copy_from_slice(&(raw_segs[i].len() as u32).to_le_bytes());
            let h = sha256_digest(segs[i]);
            out[hash_offs[i]..hash_offs[i] + 32].copy_from_slice(&h);
            out[file_offs[i]..file_offs[i] + raw_segs[i].len()].copy_from_slice(&raw_segs[i]);
        }
        out[0x3C..0x40].copy_from_slice(&0x1234u32.to_le_bytes());
        out[0x40..0x60].fill(0xA5);
        out
    }

    #[test]
    fn nso_parallel_lz4_sha256_and_gap_zeroing() {
        let mut text = vec![0u8; 70_000];
        for (i, b) in text.iter_mut().enumerate() {
            *b = ((i * 17) ^ (i >> 5)) as u8;
        }
        let ro = b"\x00\x00\x00\x00\x0B\x00\x00\x00main_module\0sdk_version: 16.2.4\0";
        let data = vec![0x5Au8; 16_384];

        let raw = build_synthetic_nso(&text, ro, &data, 0b111, 0b111);
        let info = parse_nso_header(&raw).unwrap();
        assert_eq!(info.required_raw_bytes as usize, raw.len());
        assert_eq!(info.bss_size, 0x1234);

        // Pre-fill program buffer with 0xCC to confirm alignment gaps get zeroed.
        let prog_len = (info.data_mem_offset + info.data_size) as usize;
        let mut prog = vec![0xCCu8; prog_len];
        let loaded = load_nso_segments(&raw, &mut prog).unwrap();
        assert_eq!(loaded, info);

        assert!(prog[..info.text_mem_offset as usize]
            .iter()
            .all(|&b| b == 0));
        assert_eq!(
            &prog[info.text_mem_offset as usize..(info.text_mem_offset + info.text_size) as usize],
            text.as_slice()
        );
        assert!(prog
            [(info.text_mem_offset + info.text_size) as usize..info.ro_mem_offset as usize]
            .iter()
            .all(|&b| b == 0));
        assert_eq!(
            &prog[info.ro_mem_offset as usize..(info.ro_mem_offset + info.ro_size) as usize],
            ro
        );
        assert!(
            prog[(info.ro_mem_offset + info.ro_size) as usize..info.data_mem_offset as usize]
                .iter()
                .all(|&b| b == 0)
        );
        assert_eq!(
            &prog[info.data_mem_offset as usize..(info.data_mem_offset + info.data_size) as usize],
            data.as_slice()
        );

        // Corrupt a single hash byte and ensure verification fails.
        let mut corrupted = raw.clone();
        corrupted[0xC5] ^= 0x01;
        assert_eq!(
            load_nso_segments(&corrupted, &mut prog),
            Err(crate::ffi::RYU_STORAGE_ERR_DECOMPRESS)
        );
    }

    #[test]
    fn ro_scanner_matches_dotnet_regex_semantics() {
        let mut ro = Vec::new();
        ro.extend_from_slice(&[1, 0, 0, 0, 0, 0, 0, 0]); // non-zero prefix -> regex branch
        ro.extend_from_slice(b"junk d:\\abc.nss\0more "); // too short (<5 chars before .nss) in separate C string
        ro.extend_from_slice(b"c:\\Build\x80first.nss\\sub\\Target.NSS"); // >=0x80 -> '?' & greedy across .nss!
        ro.push(0x00);
        ro.extend_from_slice(b"sdk_version: 18.0.1\x00");
        ro.extend_from_slice(b"SDK MW+Nintendo+LibA\x00");
        ro.extend_from_slice(b"SDK MW+Nintendo+LibB\x80Suffix\n"); // 0x80 -> '?' and '\n' stops!

        let mut buf = vec![0u8; 32];
        let err = scan_ro_section_info(&ro, false, &mut buf).unwrap_err();
        assert_eq!(err.0, crate::ffi::RYU_STORAGE_ERR_CAPACITY);
        buf.resize(err.1, 0);
        let len = scan_ro_section_info(&ro, false, &mut buf).unwrap();
        let out = std::str::from_utf8(&buf[..len]).unwrap();
        assert_eq!(
            out,
            "    Module: c:\\Build?first.nss\\sub\\Target.NSS\n    FS SDK Version: 18.0.1\n    SDK Libraries: SDK MW+Nintendo+LibA\n                   SDK MW+Nintendo+LibB?Suffix"
        );
    }
}
