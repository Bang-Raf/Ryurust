use twox_hash::xxhash3_128::Hasher as XxHash3_128;

#[inline(always)]
fn hash_xxh3_128(bytes: &[u8]) -> (u64, u64) {
    let val = XxHash3_128::oneshot(bytes);
    ((val & 0xFFFF_FFFF_FFFF_FFFF) as u64, (val >> 64) as u64)
}

#[derive(Clone, Copy)]
struct HleEntry {
    id: u32,
    len: usize,
    slot: usize,
    low: u64,
    high: u64,
}

const HLE_TABLE: [HleEntry; 13] = [
    HleEntry {
        id: 1, // BindShaderProgram
        len: 0x68,
        slot: 0,
        low: 0x5d5e_fb91_2369_f60b,
        high: 0x6913_1ed5_019f_08ef,
    },
    HleEntry {
        id: 2, // ClearColor
        len: 0x28,
        slot: 1,
        low: 0xA9FB_28D1_DC43_645A,
        high: 0xB177_E5D2_EAE6_7FB0,
    },
    HleEntry {
        id: 3, // ClearDepthStencil
        len: 0x24,
        slot: 2,
        low: 0x1B96_CB77_D487_9F4F,
        high: 0x8557_032F_E0C9_65FB,
    },
    HleEntry {
        id: 4, // DrawArraysInstanced
        len: 0x48,
        slot: 3,
        low: 0x197F_B416_269D_BC26,
        high: 0x3428_8C01_DDA8_2202,
    },
    HleEntry {
        id: 5, // DrawElements
        len: 0x20,
        slot: 4,
        low: 0x3D7F_32AE_6C27_02A7,
        high: 0x9353_C9F4_1C1A_244D,
    },
    HleEntry {
        id: 6, // DrawElementsInstanced
        len: 0x5c,
        slot: 5,
        low: 0x1A50_1FD3_D54E_C8E0,
        high: 0x6CF5_70CF_79DA_74D6,
    },
    HleEntry {
        id: 7, // DrawElementsIndirect
        len: 0x7c,
        slot: 6,
        low: 0x86A3_E8E9_03AF_8F45,
        high: 0xD35B_BA07_C238_60A4,
    },
    HleEntry {
        id: 8, // MultiDrawElementsIndirectCount
        len: 0x19C,
        slot: 7,
        low: 0x890A_F57E_D3FB_1C37,
        high: 0x35D0_C95C_61F5_386F,
    },
    HleEntry {
        id: 9, // UpdateBlendState
        len: 0x28,
        slot: 1,
        low: 0x40F6_D4E7_B08D_7640,
        high: 0x8216_7BEE_AECB_959F,
    },
    HleEntry {
        id: 10, // UpdateColorMasks
        len: 0x24,
        slot: 2,
        low: 0x9EE3_2420_B844_1DFD,
        high: 0x6E77_2475_9A57_333E,
    },
    HleEntry {
        id: 11, // UpdateUniformBufferState
        len: 0x20,
        slot: 4,
        low: 0x8EE6_6706_049C_B0B0,
        high: 0x51C1_CF90_6EC8_6F7C,
    },
    HleEntry {
        id: 12, // UpdateUniformBufferStateCbu
        len: 0x18,
        slot: 8,
        low: 0xA459_2676_A3E5_81A0,
        high: 0xA39E_77FE_19FE_04AC,
    },
    HleEntry {
        id: 13, // UpdateUniformBufferStateCbuV2
        len: 0x18,
        slot: 8,
        low: 0x392F_A750_4899_83D4,
        high: 0x35BA_CE45_5155_D2C3,
    },
];

/// Matches MME binary macro code against `MacroHLETable` prefix XXH3-128 signatures.
/// Returns `0` (`None`) or `1..=13` matching `MacroHLEFunctionName`.
pub fn match_hle_function(code: &[i32]) -> u32 {
    if code.is_empty() {
        return 0;
    }

    #[cfg(target_endian = "little")]
    let code_bytes: &[u8] = {
        let len = code.len().min(128);
        // SAFETY: `code` is valid for `len` `i32` words; alignment of `u8` is 1.
        unsafe { std::slice::from_raw_parts(code.as_ptr().cast::<u8>(), len * 4) }
    };
    #[cfg(not(target_endian = "little"))]
    let code_bytes: [u8; 512] = {
        let mut buf = [0u8; 512];
        for (i, w) in code.iter().take(128).enumerate() {
            buf[i * 4..(i + 1) * 4].copy_from_slice(&w.to_le_bytes());
        }
        buf
    };
    #[cfg(not(target_endian = "little"))]
    let code_bytes = &code_bytes[..code.len().min(128) * 4];

    let mut cached: [Option<(u64, u64)>; 9] = [None; 9];

    for entry in HLE_TABLE {
        if code_bytes.len() < entry.len {
            continue;
        }
        let hash = if let Some(h) = cached[entry.slot] {
            h
        } else {
            let h = hash_xxh3_128(&code_bytes[..entry.len]);
            cached[entry.slot] = Some(h);
            h
        };

        if hash == (entry.low, entry.high) {
            return entry.id;
        }
    }

    0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hle_table_invariants_and_lookup() {
        for entry in HLE_TABLE {
            assert_eq!(entry.len % 4, 0);
            assert!(entry.len <= 512);
            assert!(entry.slot < 9);
            assert!(entry.id >= 1 && entry.id <= 13);
        }

        // Verify hash computation helper & miss on unmatched buffer
        let zeros = [0i32; 128];
        assert_eq!(match_hle_function(&zeros), 0);

        let sample = [0x1234_5678i32; 64];
        #[cfg(target_endian = "little")]
        let expected = {
            let bytes = unsafe { std::slice::from_raw_parts(sample.as_ptr().cast::<u8>(), 0x68) };
            hash_xxh3_128(bytes)
        };
        #[cfg(not(target_endian = "little"))]
        let expected = hash_xxh3_128(&[0u8; 0x68]);
        assert_ne!(expected, (0, 0));
        // Synthetic program cannot accidentally match a valid 128-bit HLE signature.
        assert_eq!(match_hle_function(&sample), 0);
    }
}
