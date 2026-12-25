use flate2::{write::DeflateEncoder, Compression};
use sha2::{Digest, Sha256};
use std::{env, fs, io::{self, Write}, path::PathBuf};

fn main() -> io::Result<()> {
    let source = env::var_os("BARS_EMBEDDED_MANAGER").expect("BARS_EMBEDDED_MANAGER");
    println!("cargo:rerun-if-env-changed=BARS_EMBEDDED_MANAGER");
    println!("cargo:rerun-if-changed={}", source.to_string_lossy());
    let bytes = fs::read(source)?;
    let output = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let mut encoder = DeflateEncoder::new(fs::File::create(output.join("manager.deflate"))?, Compression::best());
    encoder.write_all(&bytes)?;
    encoder.finish()?;
    fs::write(output.join("manager_metadata.rs"), format!(
        "const IMAGE_SHA256: &str = {:?};\nconst IMAGE_SIZE: u64 = {};\n",
        format!("{:x}", Sha256::digest(&bytes)), bytes.len()))
}
