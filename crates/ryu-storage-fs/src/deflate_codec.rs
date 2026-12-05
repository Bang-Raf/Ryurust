pub fn decompress_deflate_block(src: &[u8], dst: &mut [u8]) -> Result<usize, &'static str> {
    if src.is_empty() {
        return Ok(0);
    }
    thread_local! {
        // Reused per thread to avoid re-allocating libdeflate's ~32 KiB state per block.
        static DECOMPRESSOR: std::cell::RefCell<Option<libdeflater::Decompressor>> =
            const { std::cell::RefCell::new(None) };
    }
    DECOMPRESSOR.with(|cell| {
        let mut slot = cell.borrow_mut();
        let decompressor = slot.get_or_insert_with(libdeflater::Decompressor::new);
        decompressor
            .deflate_decompress(src, dst)
            .map_err(|_| "Raw deflate decompression failed")
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use libdeflater::{CompressionLvl, Compressor};

    #[test]
    fn deflate_roundtrip_and_empty() {
        let mut empty_dst = [0u8; 8];
        assert_eq!(decompress_deflate_block(&[], &mut empty_dst), Ok(0));

        let payload: Vec<u8> = (0..16_384).map(|i| ((i * 31) ^ (i >> 3)) as u8).collect();
        let mut comp = Compressor::new(CompressionLvl::fastest());
        let mut compressed = vec![0u8; comp.deflate_compress_bound(payload.len())];
        let comp_len = comp.deflate_compress(&payload, &mut compressed).unwrap();

        let mut restored = vec![0u8; payload.len()];
        let out_len = decompress_deflate_block(&compressed[..comp_len], &mut restored).unwrap();
        assert_eq!(out_len, payload.len());
        assert_eq!(restored, payload);
    }

    #[test]
    fn deflate_rejects_corrupt_and_short_output() {
        let mut out = [0u8; 64];
        assert!(decompress_deflate_block(&[0xff, 0xff, 0xff, 0xff], &mut out).is_err());

        let payload = vec![b'A'; 4096];
        let mut comp = Compressor::new(CompressionLvl::fastest());
        let mut compressed = vec![0u8; comp.deflate_compress_bound(payload.len())];
        let comp_len = comp.deflate_compress(&payload, &mut compressed).unwrap();
        let mut too_small = vec![0u8; 128];
        assert!(decompress_deflate_block(&compressed[..comp_len], &mut too_small).is_err());
    }
}
