//! Live flights over the United States from the FAA's SWIM feeds. See README.md.

pub mod fake;
pub mod feeds;
pub mod hash;
pub mod http;
pub mod json;
pub mod keep;
#[doc(hidden)]
pub mod marks;
pub mod news;
pub mod num;
pub mod sky;
pub mod solace;
pub mod tail;
pub mod text;
pub mod xml;
