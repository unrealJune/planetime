//! Hashing for keys that are already a number or fit into one. The feeds are the FAA's, so nobody is choosing them
//! to collide.

use std::hash::{BuildHasherDefault, Hasher};

#[derive(Default, Clone, Copy)]
pub struct Quick(u64);

pub type Map<K, V> = std::collections::HashMap<K, V, BuildHasherDefault<Quick>>;
pub type Set<K> = std::collections::HashSet<K, BuildHasherDefault<Quick>>;

impl Quick {
    #[inline]
    fn add(&mut self, word: u64) {
        let product = (self.0 ^ word) as u128 * 0x9E37_79B9_7F4A_7C15u128;
        self.0 = (product as u64) ^ ((product >> 64) as u64);
    }
}

impl Hasher for Quick {
    #[inline]
    fn write(&mut self, bytes: &[u8]) {
        for chunk in bytes.chunks(8) {
            let mut word = [0; 8];
            word[..chunk.len()].copy_from_slice(chunk);
            self.add(u64::from_le_bytes(word));
        }
    }

    #[inline]
    fn write_u32(&mut self, value: u32) {
        self.add(value as u64);
    }

    #[inline]
    fn write_u64(&mut self, value: u64) {
        self.add(value);
    }

    #[inline]
    fn write_usize(&mut self, _: usize) {
        // The length in front of an array, which is always the same here.
    }

    #[inline]
    fn finish(&self) -> u64 {
        self.0
    }
}
