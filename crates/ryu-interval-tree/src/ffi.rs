use crate::tree::*;
use std::slice;

pub const RYU_INTERVAL_TREE_VERSION: u32 = 0x0001_0001;

#[no_mangle]
pub extern "C" fn ryu_interval_tree_version() -> u32 {
    RYU_INTERVAL_TREE_VERSION
}

/// Allocates an empty tree; free it with `ryu_interval_tree_destroy`.
#[no_mangle]
pub extern "C" fn ryu_interval_tree_create() -> *mut FlatIntervalTree {
    Box::into_raw(Box::new(FlatIntervalTree::new()))
}

/// Frees a tree. Null is ignored.
///
/// # Safety
/// `tree` must be null or a handle from `ryu_interval_tree_create` that has not
/// been destroyed yet; it must not be used again afterwards.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_destroy(tree: *mut FlatIntervalTree) {
    if !tree.is_null() {
        // SAFETY: non-null and, per the contract, a live `Box` from `_create`.
        drop(Box::from_raw(tree));
    }
}

/// Removes every interval. Null `tree` is a no-op.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`, not
/// used concurrently from another thread.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_clear(tree: *mut FlatIntervalTree) {
    // SAFETY: `as_mut` handles null; otherwise the handle is live and unaliased.
    if let Some(t) = tree.as_mut() {
        t.clear();
    }
}

/// Inserts `[start, end)` with `value`. Null `tree` is a no-op.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`, not
/// used concurrently from another thread.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_insert(
    tree: *mut FlatIntervalTree,
    start: u64,
    end: u64,
    value: u64,
) {
    // SAFETY: `as_mut` handles null; otherwise the handle is live and unaliased.
    if let Some(t) = tree.as_mut() {
        t.insert(start, end, value);
    }
}

/// Removes one copy of the exact `(start, end, value)` entry. Returns 1 if one
/// was removed, 0 if none matched, -1 if `tree` is null.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`, not
/// used concurrently from another thread.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_remove(
    tree: *mut FlatIntervalTree,
    start: u64,
    end: u64,
    value: u64,
) -> i32 {
    // SAFETY: `as_mut` handles null; otherwise the handle is live and unaliased.
    if let Some(t) = tree.as_mut() {
        if t.remove(start, end, value) {
            1
        } else {
            0
        }
    } else {
        -1
    }
}

/// Writes up to `max_out` values of intervals overlapping `[start, end)` to
/// `out_buf` (ascending start order) and returns the total overlap count, which
/// may exceed `max_out`. Null or zero-sized `out_buf` only counts. Null `tree`
/// returns 0.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`. A
/// non-null `out_buf` must be valid for writes of `max_out` `u64`s and must not
/// overlap the tree.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_find_overlaps(
    tree: *const FlatIntervalTree,
    start: u64,
    end: u64,
    out_buf: *mut u64,
    max_out: usize,
) -> usize {
    // SAFETY: `as_ref` handles null; otherwise the handle is live.
    if let Some(t) = tree.as_ref() {
        if out_buf.is_null() || max_out == 0 {
            return t.count_overlaps(start, end);
        }

        // SAFETY: `out_buf` is non-null and `max_out > 0` here; the caller
        // guarantees it is valid for `max_out` writes and unaliased.
        let slice = slice::from_raw_parts_mut(out_buf, max_out);
        t.find_overlaps_slice(start, end, slice)
    } else {
        0
    }
}

/// Find all intervals whose exact start address equals `start`, writing up to
/// `max_out` values into `out_buf` and returning the total match count.
///
/// If `out_buf` is null or `max_out == 0`, returns the total match count without
/// writing to `out_buf`.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`. If
/// `out_buf` is non-null and `max_out > 0`, `out_buf` must be valid for
/// `max_out` aligned `u64` writes and must not alias anything else.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_find_by_start(
    tree: *const FlatIntervalTree,
    start: u64,
    out_buf: *mut u64,
    max_out: usize,
) -> usize {
    // SAFETY: `as_ref` handles null; otherwise the handle is live.
    if let Some(t) = tree.as_ref() {
        if out_buf.is_null() || max_out == 0 {
            return t.find_by_start(start, &mut []);
        }

        // SAFETY: `out_buf` is non-null and `max_out > 0` here; the caller
        // guarantees it is valid for `max_out` writes and unaliased.
        let slice = slice::from_raw_parts_mut(out_buf, max_out);
        t.find_by_start(start, slice)
    } else {
        0
    }
}

/// Number of stored intervals; 0 for a null `tree`.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`.
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_len(tree: *const FlatIntervalTree) -> usize {
    // SAFETY: `as_ref` handles null; otherwise the handle is live.
    if let Some(t) = tree.as_ref() {
        t.len()
    } else {
        0
    }
}

/// Returns the read-only node arena pointer and writes the arena slot count and
/// current root node index (`u32::MAX` when empty) for inline queries without P/Invoke.
///
/// # Safety
/// `tree` must be null or a live handle from `ryu_interval_tree_create`. Non-null
/// `out_arena_len` / `out_root` must be valid for writes. The returned pointer is
/// invalidated by any subsequent mutating call (`insert`, `remove`, `clear`, `destroy`).
#[no_mangle]
pub unsafe extern "C" fn ryu_interval_tree_arena_view(
    tree: *const FlatIntervalTree,
    out_arena_len: *mut usize,
    out_root: *mut u32,
) -> *const RyuIntervalNode {
    if let Some(t) = tree.as_ref() {
        let (ptr, arena_len, root) = t.arena_view();
        if !out_arena_len.is_null() {
            *out_arena_len = arena_len;
        }
        if !out_root.is_null() {
            *out_root = root;
        }
        ptr
    } else {
        if !out_arena_len.is_null() {
            *out_arena_len = 0;
        }
        if !out_root.is_null() {
            *out_root = u32::MAX;
        }
        std::ptr::null()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr::{null, null_mut};

    #[test]
    fn arena_view_handles_null_and_mutations() {
        let mut len = 99usize;
        let mut root = 99u32;
        // SAFETY: passing null tree with valid out pointers is explicitly supported.
        unsafe {
            let p = ryu_interval_tree_arena_view(null(), &mut len, &mut root);
            assert!(p.is_null());
            assert_eq!(len, 0);
            assert_eq!(root, u32::MAX);
        }

        let tree = ryu_interval_tree_create();
        assert!(!tree.is_null());
        // SAFETY: `tree` is a live handle just allocated above and freed below.
        unsafe {
            assert!(ryu_interval_tree_arena_view(tree, &mut len, &mut root).is_null());
            assert_eq!(len, 0);
            assert_eq!(root, u32::MAX);

            for i in 0..64u64 {
                ryu_interval_tree_insert(tree, i * 0x1000, i * 0x1000 + 0x1800, i + 10);
            }
            let ptr = ryu_interval_tree_arena_view(tree, &mut len, &mut root);
            assert!(!ptr.is_null());
            assert_eq!(len, 64);
            assert!((root as usize) < len);

            assert_eq!(
                ryu_interval_tree_remove(tree, 5 * 0x1000, 5 * 0x1000 + 0x1800, 15),
                1
            );
            let _ = ryu_interval_tree_arena_view(tree, &mut len, &mut root);
            assert!((root as usize) < len);

            ryu_interval_tree_clear(tree);
            assert!(ryu_interval_tree_arena_view(tree, null_mut(), &mut root).is_null());
            assert_eq!(root, u32::MAX);
            ryu_interval_tree_destroy(tree);
        }
    }
}
