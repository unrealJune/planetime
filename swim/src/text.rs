//! Short names kept in place: a callsign is compared, hashed and copied as one machine word.

use std::fmt;

/// Up to `N` of `A-Z`, `0-9` and `-`. Anything else, and anything longer, is no name at all: half a callsign is
/// another aircraft's. What is in here can go into JSON as it is.
#[derive(Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct Text<const N: usize>([u8; N]);

pub type Callsign = Text<8>;
pub type Registration = Text<8>;
pub type Code = Text<4>;

impl<const N: usize> Text<N> {
    pub const NONE: Self = Self([0; N]);

    #[inline]
    pub fn new(raw: &[u8]) -> Self {
        let raw = raw.trim_ascii();
        if raw.len() > N {
            return Self::NONE;
        }
        let mut text = [0; N];
        for (to, &from) in text.iter_mut().zip(raw) {
            let upper = from.to_ascii_uppercase();
            if !(upper.is_ascii_uppercase() || upper.is_ascii_digit() || upper == b'-') {
                return Self::NONE;
            }
            *to = upper;
        }
        Self(text)
    }

    #[inline]
    pub fn is_none(&self) -> bool {
        self.0[0] == 0
    }

    #[inline]
    pub fn is_some(&self) -> bool {
        self.0[0] != 0
    }

    #[inline]
    pub fn or(self, other: Self) -> Self {
        if self.is_some() { self } else { other }
    }

    /// Without dashes: the FAA writes CFABC for what is painted on as C-FABC.
    pub fn plain(&self) -> Self {
        let mut text = [0; N];
        for (to, &from) in text.iter_mut().zip(self.bytes().iter().filter(|&&byte| byte != b'-')) {
            *to = from;
        }
        Self(text)
    }

    /// Both are known and they are not the same.
    #[inline]
    pub fn contradicts(&self, other: &Self) -> bool {
        self.is_some() && other.is_some() && self != other
    }

    #[inline]
    pub fn bytes(&self) -> &[u8] {
        &self.0[..self.len()]
    }

    #[inline]
    pub fn len(&self) -> usize {
        const { assert!(N <= 8) };
        let mut word = [0; 8];
        word[..N].copy_from_slice(&self.0);
        // What is not text is zeros, and they are all at the end.
        8 - u64::from_le_bytes(word).leading_zeros() as usize / 8
    }

    #[inline]
    pub fn is_empty(&self) -> bool {
        self.is_none()
    }

    /// The text and then zeros.
    #[inline]
    pub fn padded(&self) -> &[u8; N] {
        &self.0
    }

    pub fn as_str(&self) -> &str {
        std::str::from_utf8(self.bytes()).unwrap_or("")
    }
}

impl<const N: usize> Default for Text<N> {
    fn default() -> Self {
        Self::NONE
    }
}

impl<const N: usize> fmt::Debug for Text<N> {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{:?}", self.as_str())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keeps_names_and_refuses_the_rest() {
        assert_eq!(Callsign::new(b" dal2824 ").as_str(), "DAL2824");
        assert_eq!(Callsign::new(b"C-FABC").as_str(), "C-FABC");
        assert!(Callsign::new(b"").is_none());
        assert!(Callsign::new(b"TOOLONG123").is_none());
        assert!(Callsign::new(b"A\"B").is_none());
        assert!(Callsign::new(b"???").is_none());
    }
}
