//! Constants for Nvidia Tegra X1 Block-Linear texture memory layout.

pub const GOB_STRIDE: usize = 64;
pub const GOB_HEIGHT: usize = 8;
pub const GOB_SIZE: usize = GOB_STRIDE * GOB_HEIGHT; // 512 bytes

pub const HOST_STRIDE_ALIGNMENT: usize = 4;

#[inline(always)]
pub const fn align_up(value: usize, alignment: usize) -> usize {
    if alignment.is_power_of_two() {
        (value + alignment - 1) & !(alignment - 1)
    } else {
        value.div_ceil(alignment) * alignment
    }
}

#[inline(always)]
pub const fn align_down(value: usize, alignment: usize) -> usize {
    value & !(alignment - 1)
}

#[inline(always)]
pub const fn div_round_up(value: usize, divisor: usize) -> usize {
    value.div_ceil(divisor)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn align_up_handles_non_power_of_two() {
        assert_eq!(align_up(137, 5), 140);
        assert_eq!(align_up(140, 5), 140);
        assert_eq!(align_up(0, 5), 0);
        assert_eq!(align_up(137, 16), 144);
        assert_eq!(align_up(144, 16), 144);
    }
}
