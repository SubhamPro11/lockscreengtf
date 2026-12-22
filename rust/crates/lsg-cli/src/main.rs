use std::process::ExitCode;

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    match args.first().map(String::as_str) {
        None | Some("-h" | "--help" | "help") => {
            println!("lsg {} - LockscreenGif CLI", env!("CARGO_PKG_VERSION"));
            println!("Usage: lsg <subcommand>");
            println!("Subcommands: catalog, hash, release-check");
            ExitCode::SUCCESS
        }
        Some("-V" | "--version") => {
            println!("lsg {}", env!("CARGO_PKG_VERSION"));
            ExitCode::SUCCESS
        }
        Some("hash") => {
            let Some(path) = args.get(1) else {
                eprintln!("Usage: lsg hash <file>");
                return ExitCode::from(2);
            };
            match std::fs::read(path) {
                Ok(bytes) => {
                    println!("{}", lsg_core::sha256::sha256_bytes_hex(&bytes));
                    ExitCode::SUCCESS
                }
                Err(e) => {
                    eprintln!("lsg hash: {e}");
                    ExitCode::from(1)
                }
            }
        }
        Some(other) => {
            eprintln!("Unknown or not-yet-implemented subcommand: {other}");
            ExitCode::from(2)
        }
    }
}
