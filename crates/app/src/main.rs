#![cfg_attr(all(windows, not(debug_assertions)), windows_subsystem = "windows")]

#[cfg(any(windows, test))]
mod image_store;
#[cfg(windows)]
mod native_host;
#[cfg(windows)]
mod runtime;

#[cfg(not(windows))]
fn main() {}

#[cfg(any(windows, test))]
use margin_win32::ipc::{self, Request};

#[cfg(any(windows, test))]
enum Role {
    Native,
    Register,
    Client(Request),
    Plugin,
    Standalone,
    Invalid,
}

/// argv excludes the executable. Never let an untrusted Chrome origin fall through to a resident.
#[cfg(any(windows, test))]
fn classify(args: &[String], plugin_stdin: bool) -> Role {
    if margin_protocols::native_messaging::is_chrome_native_host_args(args)
        || args == ["--native-host"]
    {
        return Role::Native;
    }
    match args {
        [a] if a == "--register-native-host" => Role::Register,
        [a] if a == "--winshun" => Role::Plugin,
        [a] => ipc::cli_command(a).map_or(Role::Invalid, Role::Client),
        [] if plugin_stdin => Role::Plugin,
        [] => Role::Standalone,
        _ => Role::Invalid,
    }
}

#[cfg(windows)]
fn main() -> std::process::ExitCode {
    match start() {
        Ok(()) => std::process::ExitCode::SUCCESS,
        Err(_) => std::process::ExitCode::FAILURE,
    }
}

#[cfg(windows)]
fn start() -> std::io::Result<()> {
    use std::{env, io};
    let exe = env::current_exe()?;
    let args: Vec<_> = env::args_os()
        .skip(1)
        .map(|s| s.to_string_lossy().into_owned())
        .collect();
    let role = classify(
        &args,
        args.is_empty() && exe.with_file_name("plugin.json").is_file() && native_host::redirected(),
    );
    if matches!(role, Role::Invalid) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let store = margin_storage_win::SettingsStore::new()?;
    let dir = store.local_dir();
    let plugin = matches!(role, Role::Plugin);
    let startup = match role {
        Role::Native => return native_host::relay(dir),
        Role::Register => return ipc::register_chrome_host(dir, &exe),
        Role::Client(cmd) => match ipc::request(dir, &cmd) {
            Ok(value) if value["ok"] == false => return Err(io::ErrorKind::NotConnected.into()),
            Ok(value) => {
                if matches!(cmd, Request::Status) {
                    native_host::print_status(&value);
                }
                return Ok(());
            }
            Err(e) if matches!(cmd, Request::Status | Request::Quit) => return Err(e),
            Err(_) => Some(cmd),
        },
        Role::Plugin | Role::Standalone => None,
        Role::Invalid => unreachable!(),
    };
    // Mutex ownership (including release) stays on this thread, surrounding all resident resources.
    let Some(_guard) = ipc::acquire_instance(dir, plugin)? else {
        if plugin {
            return Err(io::ErrorKind::AlreadyExists.into());
        }
        let cmd = startup.unwrap_or(Request::Quick);
        // A simultaneous cold start may still be binding the pipe.
        for _ in 0..20 {
            match ipc::request(dir, &cmd) {
                Ok(value) if value["ok"] == false => return Err(io::ErrorKind::NotConnected.into()),
                Ok(_) => return Ok(()),
                Err(e) if e.kind() == io::ErrorKind::NotFound => {
                    std::thread::sleep(std::time::Duration::from_millis(50))
                }
                Err(e) => return Err(e),
            }
        }
        return Err(io::ErrorKind::TimedOut.into());
    };
    runtime::run(store, plugin, startup)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn role_precedence_and_exact_origin() {
        let origin = format!(
            "chrome-extension://{}/",
            margin_contract::PINNED_WEB_EXTENSION_ID
        );
        assert!(matches!(
            classify(&[origin, "--parent-window=0".into()], true),
            Role::Native
        ));
        assert!(matches!(
            classify(&["--native-host".into()], true),
            Role::Native
        ));
        assert!(matches!(
            classify(&["chrome-extension://other/".into()], true),
            Role::Invalid
        ));
        assert!(matches!(
            classify(&["--quick".into()], true),
            Role::Client(Request::Quick)
        ));
        assert!(matches!(
            classify(&["--winshun".into()], false),
            Role::Plugin
        ));
        assert!(matches!(classify(&[], true), Role::Plugin));
        assert!(matches!(classify(&[], false), Role::Standalone));
    }
}
