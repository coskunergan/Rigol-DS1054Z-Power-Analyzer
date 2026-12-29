//! Rigol Power Analyzer, a Rust port of the C# program of Fırat Deveci for Linux and the DS1000Z series. GPL-3.0.
#![allow(clippy::neg_cmp_op_on_partial_ord)]

pub mod demo;
pub mod emission;
pub mod fft;
pub mod i18n;
pub mod limits;
pub mod power;
pub mod quad;
pub mod scope;
pub mod session;
pub mod wave;
mod words;
pub mod excel;
pub mod file;
pub mod palette;
pub mod pdf;
pub mod plot;
pub mod prefs;
pub mod ui;
pub mod report;
