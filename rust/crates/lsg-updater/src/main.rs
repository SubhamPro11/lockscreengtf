use std::process::ExitCode;

use lsg_updater::{default_updates_dir, parse_args, run_updater};

fn main() -> ExitCode {
    let args = match parse_args(std::env::args()) {
        Ok(parsed) => parsed,
        Err(err) => {
            eprintln!("lsg-updater: {err}");
            return ExitCode::from(2);
        }
    };

    let updates_dir = match default_updates_dir() {
        Ok(dir) => dir,
        Err(err) => {
            eprintln!("lsg-updater: {err}");
            return ExitCode::from(3);
        }
    };

    let res = run_updater(&args, &updates_dir, 30_000);
    if res.status == "success" || res.status == "restart_required" {
        ExitCode::SUCCESS
    } else {
        ExitCode::from(1)
    }
}
