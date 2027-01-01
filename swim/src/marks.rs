//! Finds every `<`, `>`, `"` and `'` of a message, 64 bytes at a time.
//!
//! Everything that [`xml`](crate::xml) does afterwards goes from mark to mark, and never looks for anything byte by
//! byte. This is the idea of simdjson, for XML.

/// Each of the four marks sits at its own low nibble. A byte is a mark when the table has that same byte for it.
const TABLE: [u8; 16] = {
    let mut table = [0; 16];
    table[0] = 1;
    table[(b'<' & 15) as usize] = b'<';
    table[(b'>' & 15) as usize] = b'>';
    table[(b'"' & 15) as usize] = b'"';
    table[(b'\'' & 15) as usize] = b'\'';
    table
};

/// The places of all marks, in order.
pub fn find(bytes: &[u8], marks: &mut Vec<u32>) {
    marks.clear();
    assert!(bytes.len() < u32::MAX as usize - 64);
    #[cfg(target_arch = "aarch64")]
    // SAFETY: every 64-bit ARM has NEON.
    unsafe {
        each_block(bytes, marks, |block| neon(block));
    }
    #[cfg(target_arch = "x86_64")]
    {
        #[target_feature(enable = "avx2,bmi1,lzcnt,popcnt")]
        fn with_avx2(bytes: &[u8], marks: &mut Vec<u32>) {
            // SAFETY: this function is only called where AVX2 is.
            each_block(bytes, marks, |block| unsafe { avx2(block) });
        }
        if is_x86_feature_detected!("avx2") && is_x86_feature_detected!("bmi1") {
            // SAFETY: just asked.
            unsafe { with_avx2(bytes, marks) };
        } else {
            each_block(bytes, marks, plainly);
        }
    }
    #[cfg(not(any(target_arch = "aarch64", target_arch = "x86_64")))]
    each_block(bytes, marks, plainly);
}

#[inline(always)]
fn each_block(bytes: &[u8], marks: &mut Vec<u32>, mask: impl Fn(&[u8; 64]) -> u64) {
    let (blocks, rest) = bytes.as_chunks::<64>();
    let mut base = 0;
    for block in blocks {
        push(marks, base, mask(block));
        base += 64;
    }
    if !rest.is_empty() {
        let mut block = [0; 64];
        block[..rest.len()].copy_from_slice(rest);
        push(marks, base, mask(&block));
    }
}

/// Writes eight at once whether or not there are as many, which spares the processor from guessing how many.
#[inline(always)]
fn push(marks: &mut Vec<u32>, base: u32, mut mask: u64) {
    let (count, length) = (mask.count_ones() as usize, marks.len());
    marks.reserve(64);
    // SAFETY: there is room for 64 more, which is all a mask can hold, and the new length covers what was written.
    unsafe {
        let mut to = marks.as_mut_ptr().add(length);
        let end = to.add(count);
        while to < end {
            for lane in 0..8 {
                to.add(lane).write(base.wrapping_add(mask.trailing_zeros()));
                mask &= mask.wrapping_sub(1);
            }
            to = to.add(8);
        }
        marks.set_len(length + count);
    }
}

/// Where a name begins, after its prefix, and where it ends: at white space, or else at `length`.
#[inline(always)]
pub fn name(bytes: &[u8], length: usize) -> (usize, usize) {
    if let Some(head) = bytes.first_chunk::<32>() {
        let (colons, spaces) = name_marks(head);
        let end = (spaces | 1 << length.min(63)).trailing_zeros();
        // Otherwise it ends further away than we can see from here.
        if end <= 32 {
            let before = colons & ((1u64 << end) - 1);
            return (64 - before.leading_zeros() as usize, end as usize);
        }
    }
    let inside = &bytes[..length];
    let end = inside.iter().position(|&byte| byte <= b' ').unwrap_or(length);
    (inside[..end].iter().rposition(|&byte| byte == b':').map_or(0, |colon| colon + 1), end)
}

/// The colons and the white space among the first 32 bytes.
#[cfg(target_arch = "aarch64")]
#[inline(always)]
fn name_marks(head: &[u8; 32]) -> (u64, u64) {
    use std::arch::aarch64::*;
    // SAFETY: every 64-bit ARM has NEON, and the reads stay within the array.
    unsafe {
        let bits = vld1q_u8([1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128].as_ptr());
        let (low, high) = (vld1q_u8(head.as_ptr()), vld1q_u8(head.as_ptr().add(16)));
        let (colon, space) = (vdupq_n_u8(b':'), vdupq_n_u8(b' '));
        let colons = vpaddq_u8(vandq_u8(vceqq_u8(low, colon), bits), vandq_u8(vceqq_u8(high, colon), bits));
        let spaces = vpaddq_u8(vandq_u8(vcleq_u8(low, space), bits), vandq_u8(vcleq_u8(high, space), bits));
        // One bit for each byte, first for the colons and then for the spaces.
        let both = vpaddq_u8(colons, spaces);
        let both = vgetq_lane_u64::<0>(vreinterpretq_u64_u8(vpaddq_u8(both, both)));
        (both & 0xFFFF_FFFF, both >> 32)
    }
}

#[cfg(target_arch = "x86_64")]
#[inline(always)]
fn name_marks(head: &[u8; 32]) -> (u64, u64) {
    use std::arch::x86_64::*;
    // SAFETY: every 64-bit x86 has SSE2, and the reads stay within the array.
    unsafe {
        let (colon, space) = (_mm_set1_epi8(b':' as i8), _mm_set1_epi8(b' ' as i8));
        let part = |at: usize| {
            let bytes = _mm_loadu_si128(head.as_ptr().add(at).cast());
            let colons = _mm_movemask_epi8(_mm_cmpeq_epi8(bytes, colon)) as u32 as u64;
            let spaces = _mm_movemask_epi8(_mm_cmpeq_epi8(_mm_min_epu8(bytes, space), bytes)) as u32 as u64;
            (colons, spaces)
        };
        let (low, high) = (part(0), part(16));
        (low.0 | high.0 << 16, low.1 | high.1 << 16)
    }
}

#[cfg(not(any(target_arch = "aarch64", target_arch = "x86_64")))]
#[inline(always)]
fn name_marks(head: &[u8; 32]) -> (u64, u64) {
    let mark = |is: fn(u8) -> bool| head.iter().enumerate().fold(0, |mask, (at, &byte)| mask | (is(byte) as u64) << at);
    (mark(|byte| byte == b':'), mark(|byte| byte <= b' '))
}

#[cfg(target_arch = "aarch64")]
#[inline(always)]
unsafe fn neon(block: &[u8; 64]) -> u64 {
    use std::arch::aarch64::*;
    unsafe {
        let (table, low) = (vld1q_u8(TABLE.as_ptr()), vdupq_n_u8(15));
        let bits = vld1q_u8([1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128].as_ptr());
        let part = |at: usize| {
            let bytes = vld1q_u8(block.as_ptr().add(at));
            vandq_u8(vceqq_u8(vqtbl1q_u8(table, vandq_u8(bytes, low)), bytes), bits)
        };
        let sums = vpaddq_u8(vpaddq_u8(part(0), part(16)), vpaddq_u8(part(32), part(48)));
        vgetq_lane_u64::<0>(vreinterpretq_u64_u8(vpaddq_u8(sums, sums)))
    }
}

#[cfg(target_arch = "x86_64")]
#[inline]
#[target_feature(enable = "avx2")]
unsafe fn avx2(block: &[u8; 64]) -> u64 {
    use std::arch::x86_64::*;
    unsafe {
        let table = _mm256_broadcastsi128_si256(_mm_loadu_si128(TABLE.as_ptr().cast()));
        let part = |at: usize| {
            let bytes = _mm256_loadu_si256(block.as_ptr().add(at).cast());
            _mm256_movemask_epi8(_mm256_cmpeq_epi8(_mm256_shuffle_epi8(table, bytes), bytes)) as u32 as u64
        };
        part(0) | part(32) << 32
    }
}

#[allow(dead_code)]
#[inline(always)]
fn plainly(block: &[u8; 64]) -> u64 {
    let mut mask = 0;
    for (at, &byte) in block.iter().enumerate() {
        mask |= ((byte == TABLE[(byte & 15) as usize]) as u64) << at;
    }
    mask
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn finds_all_marks_and_nothing_else() {
        // Every byte, at every place in a block, with every length.
        let bytes: Vec<u8> = (0..1_000u32).map(|n| if n % 7 == 0 { b"<>\"'"[n as usize / 7 % 4] } else { (n * 31 % 256) as u8 }).collect();
        let mut marks = vec![];
        for from in 0..70 {
            for to in (from..bytes.len()).step_by(13) {
                let bytes = &bytes[from..to];
                find(bytes, &mut marks);
                let expected: Vec<u32> = (0..bytes.len()).filter(|&at| b"<>\"'".contains(&bytes[at])).map(|at| at as u32).collect();
                assert_eq!(marks, expected);
                let (blocks, _) = bytes.as_chunks::<64>();
                for (index, block) in blocks.iter().enumerate() {
                    let count = expected.iter().filter(|&&at| at as usize / 64 == index).count();
                    assert_eq!(plainly(block).count_ones() as usize, count);
                }
            }
        }
    }

    #[test]
    fn finds_names_wherever_they_end() {
        let naive = |bytes: &[u8], length: usize| {
            let end = bytes[..length].iter().position(|&byte| byte <= b' ').unwrap_or(length);
            (bytes[..end].iter().rposition(|&byte| byte == b':').map_or(0, |colon| colon + 1), end)
        };
        for text in [
            "ns5:flight a='b:c'>",
            "gufi>",
            "n:x",
            "a:b:c d>",
            "aVeryLongNameThatGoesOnAndOnAndOn>",
            "pre:aVeryLongNameThatGoesOnAndOnAndOnAndOnAndOnAndOnAndOn x='1'>",
            "",
        ] {
            for padding in [0, 40] {
                let bytes = [text.as_bytes(), &vec![b'~'; padding]].concat();
                for length in 0..=text.len() {
                    assert_eq!(name(&bytes, length), naive(&bytes, length), "{text} {length}");
                }
            }
        }
    }
}
