//! FIPS 180-4 SHA-256 with runtime x86_64 SHA-NI acceleration and scalar fallback.

const H0: [u32; 8] = [
    0x6a09_e667,
    0xbb67_ae85,
    0x3c6e_f372,
    0xa54f_f53a,
    0x510e_527f,
    0x9b05_688c,
    0x1f83_d9ab,
    0x5be0_cd19,
];

const K: [u32; 64] = [
    0x428a_2f98,
    0x7137_4491,
    0xb5c0_fbcf,
    0xe9b5_dba5,
    0x3956_c25b,
    0x59f1_11f1,
    0x923f_82a4,
    0xab1c_5ed5,
    0xd807_aa98,
    0x1283_5b01,
    0x2431_85be,
    0x550c_7dc3,
    0x72be_5d74,
    0x80de_b1fe,
    0x9bdc_06a7,
    0xc19b_f174,
    0xe49b_69c1,
    0xefbe_4786,
    0x0fc1_9dc6,
    0x240c_a1cc,
    0x2de9_2c6f,
    0x4a74_84aa,
    0x5cb0_a9dc,
    0x76f9_88da,
    0x983e_5152,
    0xa831_c66d,
    0xb003_27c8,
    0xbf59_7fc7,
    0xc6e0_0bf3,
    0xd5a7_9147,
    0x06ca_6351,
    0x1429_2967,
    0x27b7_0a85,
    0x2e1b_2138,
    0x4d2c_6dfc,
    0x5338_0d13,
    0x650a_7354,
    0x766a_0abb,
    0x81c2_c92e,
    0x9272_2c85,
    0xa2bf_e8a1,
    0xa81a_664b,
    0xc24b_8b70,
    0xc76c_51a3,
    0xd192_e819,
    0xd699_0624,
    0xf40e_3585,
    0x106a_a070,
    0x19a4_c116,
    0x1e37_6c08,
    0x2748_774c,
    0x34b0_bcb5,
    0x391c_0cb3,
    0x4ed8_aa4a,
    0x5b9c_ca4f,
    0x682e_6ff3,
    0x748f_82ee,
    0x78a5_636f,
    0x84c8_7814,
    0x8cc7_0208,
    0x90be_fffa,
    0xa450_6ceb,
    0xbef9_a3f7,
    0xc671_78f2,
];

/// Compute the SHA-256 digest of `data`.
pub fn sha256_digest(data: &[u8]) -> [u8; 32] {
    #[cfg(target_arch = "x86_64")]
    {
        if is_x86_feature_detected!("sha")
            && is_x86_feature_detected!("sse4.1")
            && is_x86_feature_detected!("ssse3")
        {
            // SAFETY: Runtime feature checks confirmed SHA-NI, SSE4.1, and SSSE3 support.
            return unsafe { sha256_digest_shani(data) };
        }
    }
    sha256_digest_scalar(data)
}

fn sha256_digest_with_compressor(
    data: &[u8],
    compress_blocks: unsafe fn(&mut [u32; 8], &[[u8; 64]]),
) -> [u8; 32] {
    let mut state = H0;
    let (blocks, tail) = data.as_chunks::<64>();
    if !blocks.is_empty() {
        // SAFETY: Caller provides a block compressor valid for the current CPU target.
        unsafe { compress_blocks(&mut state, blocks) };
    }

    let bit_len = (data.len() as u64) << 3;
    let mut pad_blocks = [[0u8; 64]; 2];
    pad_blocks[0][..tail.len()].copy_from_slice(tail);
    pad_blocks[0][tail.len()] = 0x80;

    let final_block_count = if tail.len() >= 56 { 2 } else { 1 };
    pad_blocks[final_block_count - 1][56..64].copy_from_slice(&bit_len.to_be_bytes());

    // SAFETY: `final_block_count` is 1 or 2, within `pad_blocks.len()`.
    unsafe { compress_blocks(&mut state, &pad_blocks[..final_block_count]) };

    let mut out = [0u8; 32];
    for (dst, word) in out.as_chunks_mut::<4>().0.iter_mut().zip(state) {
        *dst = word.to_be_bytes();
    }
    out
}

pub(crate) fn sha256_digest_scalar(data: &[u8]) -> [u8; 32] {
    sha256_digest_with_compressor(data, compress_blocks_scalar_wrapper)
}

unsafe fn compress_blocks_scalar_wrapper(state: &mut [u32; 8], blocks: &[[u8; 64]]) {
    compress_blocks_scalar(state, blocks);
}

fn compress_blocks_scalar(state: &mut [u32; 8], blocks: &[[u8; 64]]) {
    for block in blocks {
        let mut w = [0u32; 64];
        for (idx, chunk) in block.as_chunks::<4>().0.iter().enumerate() {
            w[idx] = u32::from_be_bytes(*chunk);
        }
        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16]
                .wrapping_add(s0)
                .wrapping_add(w[i - 7])
                .wrapping_add(s1);
        }

        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = *state;
        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let ch = (e & f) ^ ((!e) & g);
            let temp1 = h
                .wrapping_add(s1)
                .wrapping_add(ch)
                .wrapping_add(K[i])
                .wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let maj = (a & b) ^ (a & c) ^ (b & c);
            let temp2 = s0.wrapping_add(maj);

            h = g;
            g = f;
            f = e;
            e = d.wrapping_add(temp1);
            d = c;
            c = b;
            b = a;
            a = temp1.wrapping_add(temp2);
        }

        state[0] = state[0].wrapping_add(a);
        state[1] = state[1].wrapping_add(b);
        state[2] = state[2].wrapping_add(c);
        state[3] = state[3].wrapping_add(d);
        state[4] = state[4].wrapping_add(e);
        state[5] = state[5].wrapping_add(f);
        state[6] = state[6].wrapping_add(g);
        state[7] = state[7].wrapping_add(h);
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sha,sse4.1,ssse3")]
unsafe fn sha256_digest_shani(data: &[u8]) -> [u8; 32] {
    sha256_digest_with_compressor(data, compress_blocks_shani)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sha,sse4.1,ssse3")]
unsafe fn compress_blocks_shani(state: &mut [u32; 8], blocks: &[[u8; 64]]) {
    use std::arch::x86_64::*;

    #[inline(always)]
    unsafe fn k_vec(base: usize) -> __m128i {
        _mm_loadu_si128(K.as_ptr().add(base).cast::<__m128i>())
    }

    let shuf_bswap = _mm_set_epi8(12, 13, 14, 15, 8, 9, 10, 11, 4, 5, 6, 7, 0, 1, 2, 3);
    let mut state0 = _mm_set_epi32(
        state[0] as i32,
        state[1] as i32,
        state[4] as i32,
        state[5] as i32,
    );
    let mut state1 = _mm_set_epi32(
        state[2] as i32,
        state[3] as i32,
        state[6] as i32,
        state[7] as i32,
    );

    for block in blocks {
        let abef_save = state0;
        let cdgh_save = state1;

        let ptr = block.as_ptr().cast::<__m128i>();
        let mut w0 = _mm_shuffle_epi8(_mm_loadu_si128(ptr), shuf_bswap);
        let mut w1 = _mm_shuffle_epi8(_mm_loadu_si128(ptr.add(1)), shuf_bswap);
        let mut w2 = _mm_shuffle_epi8(_mm_loadu_si128(ptr.add(2)), shuf_bswap);
        let mut w3 = _mm_shuffle_epi8(_mm_loadu_si128(ptr.add(3)), shuf_bswap);

        // Rounds 0..3
        let mut msg = _mm_add_epi32(w0, k_vec(0));
        state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
        msg = _mm_shuffle_epi32(msg, 0x0E);
        state0 = _mm_sha256rnds2_epu32(state0, state1, msg);

        // Rounds 4..7
        msg = _mm_add_epi32(w1, k_vec(4));
        state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
        msg = _mm_shuffle_epi32(msg, 0x0E);
        state0 = _mm_sha256rnds2_epu32(state0, state1, msg);
        w0 = _mm_sha256msg1_epu32(w0, w1);

        // Rounds 8..11
        msg = _mm_add_epi32(w2, k_vec(8));
        state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
        msg = _mm_shuffle_epi32(msg, 0x0E);
        state0 = _mm_sha256rnds2_epu32(state0, state1, msg);
        w1 = _mm_sha256msg1_epu32(w1, w2);

        // Rounds 12..15 + schedule 16..63 (rolling 4-vector window w0..w3)
        let mut k_off = 12usize;
        while k_off <= 48 {
            msg = _mm_add_epi32(w3, k_vec(k_off));
            state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
            let tmp = _mm_alignr_epi8(w3, w2, 4);
            w0 = _mm_add_epi32(w0, tmp);
            w0 = _mm_sha256msg2_epu32(w0, w3);
            msg = _mm_shuffle_epi32(msg, 0x0E);
            state0 = _mm_sha256rnds2_epu32(state0, state1, msg);
            w2 = _mm_sha256msg1_epu32(w2, w3);

            // Rotate (w0, w1, w2, w3) <- (w1, w2, w3, new_w0)
            let next = w0;
            w0 = w1;
            w1 = w2;
            w2 = w3;
            w3 = next;
            k_off += 4;
        }

        // At this point after k_off = 48 rotation:
        // w0 = msg1(W40..43, W44..47), w1 = msg1(W44..47, W48..51),
        // w2 = W48..51,                w3 = W52..55.

        // Rounds 52..55 (use w3 = W52..55, finish w0 -> W56..59)
        msg = _mm_add_epi32(w3, k_vec(52));
        state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
        let tmp = _mm_alignr_epi8(w3, w2, 4);
        w0 = _mm_add_epi32(w0, tmp);
        w0 = _mm_sha256msg2_epu32(w0, w3);
        msg = _mm_shuffle_epi32(msg, 0x0E);
        state0 = _mm_sha256rnds2_epu32(state0, state1, msg);

        // Rounds 56..59 (use w0 = W56..59, finish w1 -> W60..63)
        msg = _mm_add_epi32(w0, k_vec(56));
        state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
        let tmp2 = _mm_alignr_epi8(w0, w3, 4);
        w1 = _mm_add_epi32(w1, tmp2);
        w1 = _mm_sha256msg2_epu32(w1, w0);
        msg = _mm_shuffle_epi32(msg, 0x0E);
        state0 = _mm_sha256rnds2_epu32(state0, state1, msg);

        // Rounds 60..63 (use w1 = W60..63)
        msg = _mm_add_epi32(w1, k_vec(60));
        state1 = _mm_sha256rnds2_epu32(state1, state0, msg);
        msg = _mm_shuffle_epi32(msg, 0x0E);
        state0 = _mm_sha256rnds2_epu32(state0, state1, msg);

        state0 = _mm_add_epi32(state0, abef_save);
        state1 = _mm_add_epi32(state1, cdgh_save);
    }

    let abef = [
        _mm_extract_epi32(state0, 3) as u32,
        _mm_extract_epi32(state0, 2) as u32,
        _mm_extract_epi32(state0, 1) as u32,
        _mm_extract_epi32(state0, 0) as u32,
    ];
    let cdgh = [
        _mm_extract_epi32(state1, 3) as u32,
        _mm_extract_epi32(state1, 2) as u32,
        _mm_extract_epi32(state1, 1) as u32,
        _mm_extract_epi32(state1, 0) as u32,
    ];
    state[0] = abef[0];
    state[1] = abef[1];
    state[2] = cdgh[0];
    state[3] = cdgh[1];
    state[4] = abef[2];
    state[5] = abef[3];
    state[6] = cdgh[2];
    state[7] = cdgh[3];
}

#[cfg(test)]
mod tests {
    use super::*;

    fn to_hex(bytes: &[u8; 32]) -> String {
        let mut s = String::with_capacity(64);
        for b in bytes {
            use std::fmt::Write;
            let _ = write!(s, "{b:02x}");
        }
        s
    }

    #[test]
    fn nist_fips_180_4_vectors() {
        assert_eq!(
            to_hex(&sha256_digest(b"")),
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
        );
        assert_eq!(
            to_hex(&sha256_digest(b"abc")),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
        assert_eq!(
            to_hex(&sha256_digest(
                b"abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"
            )),
            "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"
        );
        // Exactly 64 bytes
        let b64 = [b'a'; 64];
        assert_eq!(sha256_digest(&b64), sha256_digest_scalar(&b64));
    }

    #[test]
    fn shani_matches_scalar_1mib() {
        let mut buf = vec![0u8; 1024 * 1024 + 13];
        let mut s = 0x1234_5678u32;
        for byte in &mut buf {
            s = s.wrapping_mul(1664525).wrapping_add(1013904223);
            *byte = (s >> 24) as u8;
        }
        assert_eq!(sha256_digest(&buf), sha256_digest_scalar(&buf));
    }
}
