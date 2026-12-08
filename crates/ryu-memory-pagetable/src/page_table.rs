use std::ptr;
use std::sync::atomic::{AtomicPtr, AtomicU64, Ordering};
use std::sync::Mutex;

pub const PAGE_BITS: usize = 12;
pub const PAGE_SIZE: usize = 1 << PAGE_BITS;
pub const PAGE_MASK: u64 = (PAGE_SIZE as u64) - 1;

pub const LEVEL_BITS: usize = 9;
pub const LEVEL_SIZE: usize = 1 << LEVEL_BITS;
pub const LEVEL_MASK: u64 = (LEVEL_SIZE as u64) - 1;

/// One past the highest page index the four levels can address (2^36 pages = 48-bit VA).
pub const PAGE_INDEX_LIMIT: u64 = 1 << (LEVEL_BITS * 4);

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct RyuContiguousRun {
    pub start_value: u64,
    pub size: u64,
}

#[repr(C)]
pub struct L3Node {
    pub entries: [AtomicU64; LEVEL_SIZE],
}

impl L3Node {
    fn new() -> Self {
        Self {
            entries: std::array::from_fn(|_| AtomicU64::new(0)),
        }
    }
}

#[repr(C)]
pub struct L2Node {
    pub entries: [AtomicPtr<L3Node>; LEVEL_SIZE],
}

impl L2Node {
    fn new() -> Self {
        Self {
            entries: std::array::from_fn(|_| AtomicPtr::new(ptr::null_mut())),
        }
    }
}

#[repr(C)]
pub struct L1Node {
    pub entries: [AtomicPtr<L2Node>; LEVEL_SIZE],
}

impl L1Node {
    fn new() -> Self {
        Self {
            entries: std::array::from_fn(|_| AtomicPtr::new(ptr::null_mut())),
        }
    }
}

/// Concurrent-read-safe 4-level 48-bit VA radix page table.
///
/// Level nodes (`L1Node`, `L2Node`, `L3Node`) are never freed during `unmap`/`unmap_range`
/// (only leaf entries are cleared atomically), eliminating Use-After-Free races when readers
/// traverse concurrently without locks. All allocated nodes are freed in `Drop`.
#[repr(C)]
pub struct Radix48PageTable {
    l0: [AtomicPtr<L1Node>; LEVEL_SIZE],
    write_lock: Mutex<()>,
}

const _: () = {
    assert!(std::mem::size_of::<AtomicU64>() == std::mem::size_of::<u64>());
    assert!(std::mem::align_of::<AtomicU64>() == std::mem::align_of::<u64>());
    assert!(std::mem::size_of::<AtomicPtr<L1Node>>() == std::mem::size_of::<*mut L1Node>());
    assert!(std::mem::align_of::<AtomicPtr<L1Node>>() == std::mem::align_of::<*mut L1Node>());
    assert!(std::mem::size_of::<AtomicPtr<L2Node>>() == std::mem::size_of::<*mut L2Node>());
    assert!(std::mem::align_of::<AtomicPtr<L2Node>>() == std::mem::align_of::<*mut L2Node>());
    assert!(std::mem::size_of::<AtomicPtr<L3Node>>() == std::mem::size_of::<*mut L3Node>());
    assert!(std::mem::align_of::<AtomicPtr<L3Node>>() == std::mem::align_of::<*mut L3Node>());
    assert!(std::mem::size_of::<L3Node>() == LEVEL_SIZE * std::mem::size_of::<u64>());
    assert!(std::mem::align_of::<L3Node>() == std::mem::align_of::<u64>());
    assert!(std::mem::size_of::<L2Node>() == LEVEL_SIZE * std::mem::size_of::<*mut L3Node>());
    assert!(std::mem::align_of::<L2Node>() == std::mem::align_of::<*mut L3Node>());
    assert!(std::mem::size_of::<L1Node>() == LEVEL_SIZE * std::mem::size_of::<*mut L2Node>());
    assert!(std::mem::align_of::<L1Node>() == std::mem::align_of::<*mut L2Node>());
    assert!(std::mem::offset_of!(L3Node, entries) == 0);
    assert!(std::mem::offset_of!(L2Node, entries) == 0);
    assert!(std::mem::offset_of!(L1Node, entries) == 0);
    assert!(std::mem::offset_of!(Radix48PageTable, l0) == 0);
    assert!(std::mem::size_of::<RyuContiguousRun>() == 16);
    assert!(std::mem::offset_of!(RyuContiguousRun, size) == 8);
};

// SAFETY: all level pointers and leaf entries use atomic operations with Acquire/Release
// ordering, nodes live until `Drop`, and mutations serialize on `write_lock`.
unsafe impl Send for Radix48PageTable {}
unsafe impl Sync for Radix48PageTable {}

impl Default for Radix48PageTable {
    fn default() -> Self {
        Self::new()
    }
}

impl Radix48PageTable {
    pub fn new() -> Self {
        Self {
            l0: std::array::from_fn(|_| AtomicPtr::new(ptr::null_mut())),
            write_lock: Mutex::new(()),
        }
    }

    /// Returns a lock-free readable base pointer to the L0 directory array.
    /// Callers holding this pointer across writes must mutate via `*_concurrent`
    /// methods (not `&mut self`) until readers finish before `Drop`.
    #[inline(always)]
    pub fn l0_ptr(&self) -> *const *mut L1Node {
        self.l0.as_ptr().cast::<*mut L1Node>()
    }

    #[inline(always)]
    pub fn read(&self, va: u64) -> u64 {
        let l3_idx = ((va >> PAGE_BITS) & LEVEL_MASK) as usize;
        let l2_idx = ((va >> (PAGE_BITS + LEVEL_BITS)) & LEVEL_MASK) as usize;
        let l1_idx = ((va >> (PAGE_BITS + LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
        let l0_idx = ((va >> (PAGE_BITS + LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

        // SAFETY: every non-null node pointer published with Release lives until `Drop`.
        unsafe {
            let l1 = self.l0[l0_idx].load(Ordering::Acquire);
            if l1.is_null() {
                return 0;
            }
            let l2 = (*l1).entries[l1_idx].load(Ordering::Acquire);
            if l2.is_null() {
                return 0;
            }
            let l3 = (*l2).entries[l2_idx].load(Ordering::Acquire);
            if l3.is_null() {
                return 0;
            }
            (*l3).entries[l3_idx].load(Ordering::Acquire)
        }
    }

    #[inline(always)]
    pub fn read_mut(&mut self, va: u64) -> u64 {
        self.read(va)
    }

    #[inline]
    unsafe fn ensure_l3(&self, l0_idx: usize, l1_idx: usize, l2_idx: usize) -> *mut L3Node {
        let mut l1 = self.l0[l0_idx].load(Ordering::Relaxed);
        if l1.is_null() {
            l1 = Box::into_raw(Box::new(L1Node::new()));
            self.l0[l0_idx].store(l1, Ordering::Release);
        }

        let mut l2 = (*l1).entries[l1_idx].load(Ordering::Relaxed);
        if l2.is_null() {
            l2 = Box::into_raw(Box::new(L2Node::new()));
            (*l1).entries[l1_idx].store(l2, Ordering::Release);
        }

        let mut l3 = (*l2).entries[l2_idx].load(Ordering::Relaxed);
        if l3.is_null() {
            l3 = Box::into_raw(Box::new(L3Node::new()));
            (*l2).entries[l2_idx].store(l3, Ordering::Release);
        }
        l3
    }

    pub fn map(&mut self, va: u64, value: u64) {
        self.map_concurrent(va, value);
    }

    pub fn map_concurrent(&self, va: u64, value: u64) {
        let _guard = self.write_lock.lock().unwrap_or_else(|e| e.into_inner());
        let l3_idx = ((va >> PAGE_BITS) & LEVEL_MASK) as usize;
        let l2_idx = ((va >> (PAGE_BITS + LEVEL_BITS)) & LEVEL_MASK) as usize;
        let l1_idx = ((va >> (PAGE_BITS + LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
        let l0_idx = ((va >> (PAGE_BITS + LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

        // SAFETY: `write_lock` serializes writers and `ensure_l3` allocates any missing nodes.
        unsafe {
            let l3 = self.ensure_l3(l0_idx, l1_idx, l2_idx);
            (*l3).entries[l3_idx].store(value, Ordering::Release);
        }
    }

    #[inline]
    fn page_count(size: u64) -> u64 {
        size / (PAGE_SIZE as u64) + u64::from(size & PAGE_MASK != 0)
    }

    #[inline]
    fn page_span(va: u64, size: u64) -> (u64, u64) {
        let first = va >> PAGE_BITS;
        let end = first
            .saturating_add(Self::page_count(size))
            .min(PAGE_INDEX_LIMIT);
        (first, end)
    }

    pub fn map_range(&mut self, va: u64, size: u64, host_ptr_base: u64) {
        self.map_range_concurrent(va, size, host_ptr_base);
    }

    pub fn map_range_concurrent(&self, va: u64, size: u64, host_ptr_base: u64) {
        let _guard = self.write_lock.lock().unwrap_or_else(|e| e.into_inner());
        let (mut page, end) = Self::page_span(va, size);
        let first = page;
        while page < end {
            let l3_start = (page & LEVEL_MASK) as usize;
            let l2_idx = ((page >> LEVEL_BITS) & LEVEL_MASK) as usize;
            let l1_idx = ((page >> (LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
            let l0_idx = ((page >> (LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

            let l3_count = (LEVEL_SIZE - l3_start).min((end - page) as usize);
            // SAFETY: `write_lock` serializes writers and `ensure_l3` returns a valid `L3Node`.
            unsafe {
                let l3 = self.ensure_l3(l0_idx, l1_idx, l2_idx);
                for i in 0..l3_count {
                    let offset = (page - first + (i as u64)) << PAGE_BITS;
                    (*l3).entries[l3_start + i]
                        .store(host_ptr_base.wrapping_add(offset), Ordering::Release);
                }
            }
            page += l3_count as u64;
        }
    }

    pub fn unmap(&mut self, va: u64) {
        self.unmap_concurrent(va);
    }

    pub fn unmap_concurrent(&self, va: u64) {
        let _guard = self.write_lock.lock().unwrap_or_else(|e| e.into_inner());
        let l3_idx = ((va >> PAGE_BITS) & LEVEL_MASK) as usize;
        let l2_idx = ((va >> (PAGE_BITS + LEVEL_BITS)) & LEVEL_MASK) as usize;
        let l1_idx = ((va >> (PAGE_BITS + LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
        let l0_idx = ((va >> (PAGE_BITS + LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

        // SAFETY: every non-null node pointer lives until `Drop`; leaf entries are cleared
        // atomically so concurrent readers never observe freed memory.
        unsafe {
            let l1 = self.l0[l0_idx].load(Ordering::Relaxed);
            if l1.is_null() {
                return;
            }
            let l2 = (*l1).entries[l1_idx].load(Ordering::Relaxed);
            if l2.is_null() {
                return;
            }
            let l3 = (*l2).entries[l2_idx].load(Ordering::Relaxed);
            if l3.is_null() {
                return;
            }
            (*l3).entries[l3_idx].store(0, Ordering::Release);
        }
    }

    pub fn unmap_range(&mut self, va: u64, size: u64) {
        self.unmap_range_concurrent(va, size);
    }

    pub fn unmap_range_concurrent(&self, va: u64, size: u64) {
        let _guard = self.write_lock.lock().unwrap_or_else(|e| e.into_inner());
        let (mut page, end) = Self::page_span(va, size);

        while page < end {
            let l3_start = (page & LEVEL_MASK) as usize;
            let l2_idx = ((page >> LEVEL_BITS) & LEVEL_MASK) as usize;
            let l1_idx = ((page >> (LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
            let l0_idx = ((page >> (LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

            let skip_to = |span_bits: usize| ((page >> span_bits) + 1) << span_bits;

            let l1 = self.l0[l0_idx].load(Ordering::Relaxed);
            if l1.is_null() {
                page = skip_to(LEVEL_BITS * 3);
                continue;
            }
            // SAFETY: `l1` is non-null and owned by this table until `Drop`.
            let l2 = unsafe { (*l1).entries[l1_idx].load(Ordering::Relaxed) };
            if l2.is_null() {
                page = skip_to(LEVEL_BITS * 2);
                continue;
            }
            // SAFETY: `l2` is non-null and owned by this table until `Drop`.
            let l3 = unsafe { (*l2).entries[l2_idx].load(Ordering::Relaxed) };
            if l3.is_null() {
                page = skip_to(LEVEL_BITS);
                continue;
            }

            let l3_count = (LEVEL_SIZE - l3_start).min((end - page) as usize);
            // SAFETY: `l3` is non-null and `l3_start + l3_count <= LEVEL_SIZE`.
            unsafe {
                for i in 0..l3_count {
                    (*l3).entries[l3_start + i].store(0, Ordering::Release);
                }
            }
            page += l3_count as u64;
        }
    }

    pub fn is_range_nonzero(&self, start_va: u64, page_count: u64) -> bool {
        if page_count == 0 {
            return true;
        }
        let mut page = start_va >> PAGE_BITS;
        let end = page.saturating_add(page_count).min(PAGE_INDEX_LIMIT);

        while page < end {
            let l3_start = (page & LEVEL_MASK) as usize;
            let l2_idx = ((page >> LEVEL_BITS) & LEVEL_MASK) as usize;
            let l1_idx = ((page >> (LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
            let l0_idx = ((page >> (LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

            // SAFETY: every non-null node pointer published with Release lives until `Drop`.
            unsafe {
                let l1 = self.l0[l0_idx].load(Ordering::Acquire);
                if l1.is_null() {
                    return false;
                }
                let l2 = (*l1).entries[l1_idx].load(Ordering::Acquire);
                if l2.is_null() {
                    return false;
                }
                let l3 = (*l2).entries[l2_idx].load(Ordering::Acquire);
                if l3.is_null() {
                    return false;
                }

                let l3_count = (LEVEL_SIZE - l3_start).min((end - page) as usize);
                for i in 0..l3_count {
                    if (*l3).entries[l3_start + i].load(Ordering::Acquire) == 0 {
                        return false;
                    }
                }
                page += l3_count as u64;
            }
        }

        true
    }

    pub fn is_contiguous(&self, start_va: u64, page_count: u64) -> bool {
        if page_count <= 1 {
            return true;
        }
        let mut page = start_va >> PAGE_BITS;
        let end = page.saturating_add(page_count).min(PAGE_INDEX_LIMIT);
        let mut expected: Option<u64> = None;

        while page < end {
            let l3_start = (page & LEVEL_MASK) as usize;
            let l2_idx = ((page >> LEVEL_BITS) & LEVEL_MASK) as usize;
            let l1_idx = ((page >> (LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
            let l0_idx = ((page >> (LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

            let skip_to = |span_bits: usize| (((page >> span_bits) + 1) << span_bits).min(end);

            // SAFETY: every non-null node pointer published with Release lives until `Drop`.
            unsafe {
                let l1 = self.l0[l0_idx].load(Ordering::Acquire);
                if l1.is_null() {
                    let next_page = skip_to(LEVEL_BITS * 3);
                    if (next_page - page) >= 2 || expected.is_some_and(|e| e != 0) {
                        return false;
                    }
                    expected = Some(PAGE_SIZE as u64);
                    page = next_page;
                    continue;
                }
                let l2 = (*l1).entries[l1_idx].load(Ordering::Acquire);
                if l2.is_null() {
                    let next_page = skip_to(LEVEL_BITS * 2);
                    if (next_page - page) >= 2 || expected.is_some_and(|e| e != 0) {
                        return false;
                    }
                    expected = Some(PAGE_SIZE as u64);
                    page = next_page;
                    continue;
                }
                let l3 = (*l2).entries[l2_idx].load(Ordering::Acquire);
                if l3.is_null() {
                    let next_page = skip_to(LEVEL_BITS);
                    if (next_page - page) >= 2 || expected.is_some_and(|e| e != 0) {
                        return false;
                    }
                    expected = Some(PAGE_SIZE as u64);
                    page = next_page;
                    continue;
                }

                let l3_count = (LEVEL_SIZE - l3_start).min((end - page) as usize);
                for i in 0..l3_count {
                    let val = (*l3).entries[l3_start + i].load(Ordering::Acquire);
                    if let Some(exp) = expected {
                        if val != exp {
                            return false;
                        }
                    }
                    expected = Some(val.wrapping_add(PAGE_SIZE as u64));
                }
                page += l3_count as u64;
            }
        }

        true
    }

    pub fn coalesce_runs(
        &self,
        start_va: u64,
        page_count: u64,
        out_runs: &mut [RyuContiguousRun],
    ) -> usize {
        if page_count == 0 {
            return 0;
        }
        let mut page = start_va >> PAGE_BITS;
        let end = page.saturating_add(page_count).min(PAGE_INDEX_LIMIT);
        let mut current: Option<(u64, u64)> = None;
        let mut total_runs = 0usize;

        #[inline(always)]
        fn push_run(
            out_runs: &mut [RyuContiguousRun],
            total: &mut usize,
            start_value: u64,
            size: u64,
        ) {
            if *total < out_runs.len() {
                out_runs[*total] = RyuContiguousRun { start_value, size };
            }
            *total += 1;
        }

        #[inline(always)]
        fn handle_zeros(
            current: &mut Option<(u64, u64)>,
            out_runs: &mut [RyuContiguousRun],
            total: &mut usize,
            mut zero_pages: u64,
        ) {
            if zero_pages == 0 {
                return;
            }
            if let Some((start, size)) = current.take() {
                if start.wrapping_add(size) == 0 {
                    push_run(out_runs, total, start, size + (PAGE_SIZE as u64));
                    zero_pages -= 1;
                } else {
                    push_run(out_runs, total, start, size);
                }
            }
            if zero_pages > 0 {
                let standalone = zero_pages - 1;
                let writable = standalone.min(out_runs.len().saturating_sub(*total) as u64);
                for _ in 0..writable {
                    out_runs[*total] = RyuContiguousRun {
                        start_value: 0,
                        size: PAGE_SIZE as u64,
                    };
                    *total += 1;
                }
                *total += (standalone - writable) as usize;
                *current = Some((0, PAGE_SIZE as u64));
            }
        }

        while page < end {
            let l3_start = (page & LEVEL_MASK) as usize;
            let l2_idx = ((page >> LEVEL_BITS) & LEVEL_MASK) as usize;
            let l1_idx = ((page >> (LEVEL_BITS * 2)) & LEVEL_MASK) as usize;
            let l0_idx = ((page >> (LEVEL_BITS * 3)) & LEVEL_MASK) as usize;

            let skip_to = |span_bits: usize| (((page >> span_bits) + 1) << span_bits).min(end);

            // SAFETY: every non-null node pointer published with Release lives until `Drop`.
            unsafe {
                let l1 = self.l0[l0_idx].load(Ordering::Acquire);
                if l1.is_null() {
                    let next_page = skip_to(LEVEL_BITS * 3);
                    handle_zeros(&mut current, out_runs, &mut total_runs, next_page - page);
                    page = next_page;
                    continue;
                }
                let l2 = (*l1).entries[l1_idx].load(Ordering::Acquire);
                if l2.is_null() {
                    let next_page = skip_to(LEVEL_BITS * 2);
                    handle_zeros(&mut current, out_runs, &mut total_runs, next_page - page);
                    page = next_page;
                    continue;
                }
                let l3 = (*l2).entries[l2_idx].load(Ordering::Acquire);
                if l3.is_null() {
                    let next_page = skip_to(LEVEL_BITS);
                    handle_zeros(&mut current, out_runs, &mut total_runs, next_page - page);
                    page = next_page;
                    continue;
                }

                let l3_count = (LEVEL_SIZE - l3_start).min((end - page) as usize);
                for i in 0..l3_count {
                    let val = (*l3).entries[l3_start + i].load(Ordering::Acquire);
                    match &mut current {
                        Some((start, size)) => {
                            if start.wrapping_add(*size) == val {
                                *size += PAGE_SIZE as u64;
                            } else {
                                let prev_start = *start;
                                let prev_size = *size;
                                *start = val;
                                *size = PAGE_SIZE as u64;
                                push_run(out_runs, &mut total_runs, prev_start, prev_size);
                            }
                        }
                        None => {
                            current = Some((val, PAGE_SIZE as u64));
                        }
                    }
                }
                page += l3_count as u64;
            }
        }

        if let Some((start, size)) = current {
            push_run(out_runs, &mut total_runs, start, size);
        }

        total_runs
    }
}

impl Drop for Radix48PageTable {
    fn drop(&mut self) {
        for slot in self.l0.iter_mut() {
            let l1 = *slot.get_mut();
            if !l1.is_null() {
                // SAFETY: exclusive `&mut self` in Drop guarantees no readers remain.
                unsafe {
                    for l1_idx in 0..LEVEL_SIZE {
                        let l2 = *(*l1).entries[l1_idx].get_mut();
                        if !l2.is_null() {
                            for l2_idx in 0..LEVEL_SIZE {
                                let l3 = *(*l2).entries[l2_idx].get_mut();
                                if !l3.is_null() {
                                    drop(Box::from_raw(l3));
                                }
                            }
                            drop(Box::from_raw(l2));
                        }
                    }
                    drop(Box::from_raw(l1));
                }
                *slot.get_mut() = ptr::null_mut();
            }
        }
    }
}
