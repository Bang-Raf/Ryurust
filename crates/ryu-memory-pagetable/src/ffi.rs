use crate::page_table::{Radix48PageTable, RyuContiguousRun};
use std::slice;

pub const RYU_PAGETABLE_OK: i32 = 0;
pub const RYU_PAGETABLE_ERR_NULL_PTR: i32 = -1;

pub const RYU_MEMORY_PAGETABLE_VERSION: u32 = 0x0001_0000;

#[no_mangle]
pub extern "C" fn ryu_memory_pagetable_version() -> u32 {
    RYU_MEMORY_PAGETABLE_VERSION
}

/// # Safety
/// Always sound to call; release the returned handle with `ryu_pagetable_destroy`.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_create() -> *mut Radix48PageTable {
    Box::into_raw(Box::new(Radix48PageTable::new()))
}

/// # Safety
/// `pt` must be null or a handle from `ryu_pagetable_create` that has not been
/// destroyed yet; it must not be used after this call.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_destroy(pt: *mut Radix48PageTable) {
    if !pt.is_null() {
        drop(Box::from_raw(pt));
    }
}

/// Returns 0 (the unmapped value) when `pt` is null.
///
/// # Safety
/// `pt` must be null or a live handle from `ryu_pagetable_create`, with no concurrent
/// mutating call (`map`/`unmap`/`destroy`) on it.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_read(pt: *const Radix48PageTable, va: u64) -> u64 {
    if pt.is_null() {
        return 0;
    }
    (*pt).read(va)
}

/// # Safety
/// `pt` must be null (no-op) or a live handle from `ryu_pagetable_create`.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_map(pt: *mut Radix48PageTable, va: u64, value: u64) {
    if !pt.is_null() {
        (*pt).map_concurrent(va, value);
    }
}

/// # Safety
/// `pt` must be null (no-op) or a live handle from `ryu_pagetable_create`.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_unmap(pt: *mut Radix48PageTable, va: u64) {
    if !pt.is_null() {
        (*pt).unmap_concurrent(va);
    }
}

/// # Safety
/// `pt` must be null (no-op) or a live handle from `ryu_pagetable_create`.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_map_range(
    pt: *mut Radix48PageTable,
    va: u64,
    size: u64,
    host_ptr_base: u64,
) {
    if !pt.is_null() {
        (*pt).map_range_concurrent(va, size, host_ptr_base);
    }
}

/// # Safety
/// `pt` must be null (no-op) or a live handle from `ryu_pagetable_create`.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_unmap_range(pt: *mut Radix48PageTable, va: u64, size: u64) {
    if !pt.is_null() {
        (*pt).unmap_range_concurrent(va, size);
    }
}

/// # Safety
/// `pt` must be null or a live handle with no concurrent mutating call. `vas` must be
/// valid for reads and `out_values` for writes of `count` `u64`s, and the two buffers
/// must not overlap.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_read_batch(
    pt: *const Radix48PageTable,
    vas: *const u64,
    count: usize,
    out_values: *mut u64,
) -> i32 {
    if pt.is_null() || vas.is_null() || out_values.is_null() {
        return RYU_PAGETABLE_ERR_NULL_PTR;
    }
    if count == 0 {
        return RYU_PAGETABLE_OK;
    }

    let va_slice = slice::from_raw_parts(vas, count);
    let out_slice = slice::from_raw_parts_mut(out_values, count);

    for i in 0..count {
        out_slice[i] = (*pt).read(va_slice[i]);
    }

    RYU_PAGETABLE_OK
}

/// # Safety
/// `pt` must be null or a live handle with no concurrent mutating call.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_is_range_nonzero(
    pt: *const Radix48PageTable,
    start_va: u64,
    page_count: u64,
) -> bool {
    if pt.is_null() {
        return page_count == 0;
    }
    (*pt).is_range_nonzero(start_va, page_count)
}

/// # Safety
/// `pt` must be null or a live handle with no concurrent mutating call.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_is_contiguous(
    pt: *const Radix48PageTable,
    start_va: u64,
    page_count: u64,
) -> bool {
    if pt.is_null() {
        return page_count <= 1;
    }
    (*pt).is_contiguous(start_va, page_count)
}

/// Coalesces `page_count` consecutive pages starting at `start_va` into contiguous
/// `(start_value, size)` runs, writing up to `out_cap` entries and returning total run count.
///
/// # Safety
/// `pt` must be a live handle with no concurrent mutating call. When `out_cap > 0`,
/// `out_runs` must be valid for writes of `out_cap` `RyuContiguousRun` elements.
#[no_mangle]
pub unsafe extern "C" fn ryu_pagetable_coalesce_runs(
    pt: *const Radix48PageTable,
    start_va: u64,
    page_count: u64,
    out_runs: *mut RyuContiguousRun,
    out_cap: usize,
) -> usize {
    if pt.is_null() {
        return 0;
    }
    let out_slice = if out_runs.is_null() || out_cap == 0 {
        &mut []
    } else {
        slice::from_raw_parts_mut(out_runs, out_cap)
    };
    (*pt).coalesce_runs(start_va, page_count, out_slice)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn version_matches_constant() {
        assert_eq!(ryu_memory_pagetable_version(), RYU_MEMORY_PAGETABLE_VERSION);
    }

    #[test]
    fn null_pointers_are_rejected() {
        unsafe {
            ryu_pagetable_destroy(ptr::null_mut());
            assert_eq!(ryu_pagetable_read(ptr::null(), 0x1000), 0);
            ryu_pagetable_map(ptr::null_mut(), 0x1000, 1);
            ryu_pagetable_unmap(ptr::null_mut(), 0x1000);
            ryu_pagetable_map_range(ptr::null_mut(), 0x1000, 0x2000, 1);
            ryu_pagetable_unmap_range(ptr::null_mut(), 0x1000, 0x2000);

            let pt = ryu_pagetable_create();
            let vas = [0x1000u64; 2];
            let mut out = [0u64; 2];
            assert_eq!(
                ryu_pagetable_read_batch(ptr::null(), vas.as_ptr(), 2, out.as_mut_ptr()),
                RYU_PAGETABLE_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_pagetable_read_batch(pt, ptr::null(), 2, out.as_mut_ptr()),
                RYU_PAGETABLE_ERR_NULL_PTR
            );
            assert_eq!(
                ryu_pagetable_read_batch(pt, vas.as_ptr(), 2, ptr::null_mut()),
                RYU_PAGETABLE_ERR_NULL_PTR
            );
            ryu_pagetable_destroy(pt);
        }
    }

    #[test]
    fn range_queries_and_coalesce_runs_match_semantics() {
        unsafe {
            let pt = ryu_pagetable_create();
            assert!(ryu_pagetable_is_range_nonzero(pt, 0x1000, 0));
            assert!(!ryu_pagetable_is_range_nonzero(pt, 0x1000, 1));
            assert!(ryu_pagetable_is_contiguous(pt, 0x1000, 0));
            assert!(ryu_pagetable_is_contiguous(pt, 0x1000, 1));
            assert!(!ryu_pagetable_is_contiguous(pt, 0x1000, 2));

            // Map contiguous 514 pages crossing an L3 boundary (512 entries per L3 node).
            let base_va = 510 * 4096u64;
            let base_pa = 0x1_0000_0000u64;
            ryu_pagetable_map_range(pt, base_va, 514 * 4096, base_pa);
            assert!(ryu_pagetable_is_range_nonzero(pt, base_va, 514));
            assert!(ryu_pagetable_is_contiguous(pt, base_va, 514));

            let mut runs = [RyuContiguousRun {
                start_value: 0,
                size: 0,
            }; 8];
            let count =
                ryu_pagetable_coalesce_runs(pt, base_va, 514, runs.as_mut_ptr(), runs.len());
            assert_eq!(count, 1);
            assert_eq!(
                runs[0],
                RyuContiguousRun {
                    start_value: base_pa,
                    size: 514 * 4096
                }
            );

            // Punch a discontiguous mapping in the middle (page index 512).
            ryu_pagetable_map(pt, 512 * 4096, 0x2_0000_0000);
            assert!(ryu_pagetable_is_range_nonzero(pt, base_va, 514));
            assert!(!ryu_pagetable_is_contiguous(pt, base_va, 514));

            let count2 =
                ryu_pagetable_coalesce_runs(pt, base_va, 514, runs.as_mut_ptr(), runs.len());
            assert_eq!(count2, 3);
            assert_eq!(
                runs[0],
                RyuContiguousRun {
                    start_value: base_pa,
                    size: 2 * 4096
                }
            );
            assert_eq!(
                runs[1],
                RyuContiguousRun {
                    start_value: 0x2_0000_0000,
                    size: 4096
                }
            );
            assert_eq!(
                runs[2],
                RyuContiguousRun {
                    start_value: base_pa + 3 * 4096,
                    size: 511 * 4096
                }
            );

            // Truncated output capacity still returns total run count.
            let count_trunc = ryu_pagetable_coalesce_runs(pt, base_va, 514, runs.as_mut_ptr(), 1);
            assert_eq!(count_trunc, 3);

            // Unmap one page: is_range_nonzero returns false, unmapped slots stay separate.
            ryu_pagetable_unmap(pt, 512 * 4096);
            assert!(!ryu_pagetable_is_range_nonzero(pt, base_va, 514));
            let count3 =
                ryu_pagetable_coalesce_runs(pt, 511 * 4096, 3, runs.as_mut_ptr(), runs.len());
            assert_eq!(count3, 3);
            assert_eq!(
                runs[1],
                RyuContiguousRun {
                    start_value: 0,
                    size: 4096
                }
            );

            // Zero physical address at start of contiguous run.
            ryu_pagetable_map_range(pt, 0x8000_0000, 3 * 4096, 0);
            assert!(!ryu_pagetable_is_range_nonzero(pt, 0x8000_0000, 3));
            assert!(ryu_pagetable_is_contiguous(pt, 0x8000_0000, 3));
            let count4 =
                ryu_pagetable_coalesce_runs(pt, 0x8000_0000, 3, runs.as_mut_ptr(), runs.len());
            assert_eq!(count4, 1);
            assert_eq!(
                runs[0],
                RyuContiguousRun {
                    start_value: 0,
                    size: 3 * 4096
                }
            );

            ryu_pagetable_destroy(pt);
        }
    }
}
