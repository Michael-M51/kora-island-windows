// Prevents additional console window on Windows in release, DO NOT REMOVE!!
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use clap::Parser;
use kora_voice_lib::CliArgs;

fn main() {
    kora_voice_lib::run(CliArgs::parse())
}
