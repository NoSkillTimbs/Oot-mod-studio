use rand::RngCore;
use serde::{Deserialize, Serialize};
use std::io::{BufRead, BufReader};
use std::path::{Path, PathBuf};
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::{Arc, Mutex};
use std::time::Duration;

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SidecarConnection {
    pub base_url: String,
    pub token: String,
    pub port: u16,
    pub pid: u32,
    pub protocol_version: u32,
    pub platform: String,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ReadyHandshake {
    ready: bool,
    port: u16,
    pid: u32,
    protocol_version: u32,
    platform: String,
}

struct RunningSidecar {
    child: Child,
    /// Keeping stdin open lets the .NET server detect parent death immediately via stdin EOF.
    _stdin: Option<ChildStdin>,
    connection: SidecarConnection,
}

#[derive(Clone, Default)]
pub struct SidecarManager {
    inner: Arc<Mutex<Option<RunningSidecar>>>,
}

impl SidecarManager {
    pub fn new() -> Self {
        Self::default()
    }

    #[allow(dead_code)]
    pub fn connection(&self) -> Option<SidecarConnection> {
        self.inner.lock().ok()?.as_ref().map(|s| s.connection.clone())
    }

    /// Starts the .NET 10 OotModStudio.Server sidecar if not already running and waits for its
    /// single-line JSON ready handshake on stdout.
    pub fn ensure_started(&self) -> Result<SidecarConnection, String> {
        {
            let mut guard = self.inner.lock().map_err(|_| "Sidecar mutex poisoned".to_string())?;
            if let Some(ref mut running) = *guard {
                match running.child.try_wait() {
                    Ok(None) => return Ok(running.connection.clone()),
                    _ => {
                        *guard = None;
                    }
                }
            }
        }

        let token = generate_token();
        let parent_pid = std::process::id().to_string();
        let mut cmd = build_sidecar_command(&parent_pid)?;
        cmd.env("OMS_AUTH_TOKEN", &token)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::inherit());

        let mut child = cmd
            .spawn()
            .map_err(|e| format!("Failed to spawn OotModStudio.Server sidecar: {e}"))?;

        let stdin = child.stdin.take();
        let stdout = child
            .stdout
            .take()
            .ok_or_else(|| "Sidecar stdout pipe unavailable".to_string())?;

        // Read until the single-line JSON ready handshake arrives.
        let mut reader = BufReader::new(stdout);
        let mut line = String::new();
        let handshake: ReadyHandshake = loop {
            line.clear();
            let n = reader
                .read_line(&mut line)
                .map_err(|e| format!("Failed reading sidecar handshake: {e}"))?;
            if n == 0 {
                let status = child.try_wait().ok().flatten();
                return Err(format!(
                    "OotModStudio.Server exited before sending ready handshake ({status:?})"
                ));
            }
            let trimmed = line.trim();
            if trimmed.starts_with('{') {
                if let Ok(parsed) = serde_json::from_str::<ReadyHandshake>(trimmed) {
                    if parsed.ready {
                        break parsed;
                    }
                }
            }
        };

        // Drain any remaining stdout asynchronously so the sidecar never blocks on a full pipe.
        std::thread::spawn(move || {
            let mut sink = String::new();
            while reader.read_line(&mut sink).unwrap_or(0) > 0 {
                sink.clear();
            }
        });

        let connection = SidecarConnection {
            base_url: format!("http://127.0.0.1:{}", handshake.port),
            token,
            port: handshake.port,
            pid: handshake.pid,
            protocol_version: handshake.protocol_version,
            platform: handshake.platform,
        };

        let mut guard = self.inner.lock().map_err(|_| "Sidecar mutex poisoned".to_string())?;
        *guard = Some(RunningSidecar {
            child,
            _stdin: stdin,
            connection: connection.clone(),
        });

        Ok(connection)
    }

    /// Gracefully shuts down the sidecar via POST /api/v1/shutdown + dropping stdin, then kills
    /// if it does not exit within 2 seconds.
    pub fn shutdown(&self) {
        let taken = self.inner.lock().ok().and_then(|mut g| g.take());
        let Some(mut running) = taken else {
            return;
        };

        // 1. Ask ASP.NET Core to stop cleanly (drains ModWrites gate).
        let url = format!("{}/api/v1/shutdown", running.connection.base_url);
        let token = running.connection.token.clone();
        let _ = reqwest::blocking::Client::builder()
            .no_proxy()
            .timeout(Duration::from_millis(750))
            .build()
            .and_then(|c| c.post(url).bearer_auth(token).send());

        // 2. Drop stdin so the sidecar's stdin-EOF watchdog also triggers immediately.
        drop(running._stdin);

        // 3. Wait up to 2s for clean exit before force-killing.
        for _ in 0..40 {
            if let Ok(Some(_)) = running.child.try_wait() {
                return;
            }
            std::thread::sleep(Duration::from_millis(50));
        }

        let _ = running.child.kill();
        let _ = running.child.wait();
    }
}

fn generate_token() -> String {
    let mut bytes = [0u8; 32];
    rand::rng().fill_bytes(&mut bytes);
    let mut out = String::with_capacity(64);
    for b in bytes {
        use std::fmt::Write;
        let _ = write!(&mut out, "{b:02x}");
    }
    out
}

fn build_sidecar_command(parent_pid: &str) -> Result<Command, String> {
    // 1. Explicit env override for testing or custom packaging.
    if let Ok(explicit) = std::env::var("OMS_SERVER_BIN") {
        let p = PathBuf::from(&explicit);
        if p.exists() {
            return Ok(make_direct_or_dotnet(&p, parent_pid));
        }
    }

    // 2. Bundled binary next to the Tauri executable (macOS .app/Contents/MacOS/ or Windows bin dir).
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let bundled_candidates = [
                dir.join("OotModStudio.Server"),
                dir.join("OotModStudio.Server.exe"),
                dir.join("OotModStudio.Server.dll"),
            ];
            for candidate in bundled_candidates {
                if candidate.exists() {
                    return Ok(make_direct_or_dotnet(&candidate, parent_pid));
                }
            }
        }
    }

    // 3. Dev-mode resolution relative to CARGO_MANIFEST_DIR or current working directory.
    let mut roots: Vec<PathBuf> = Vec::new();
    if let Ok(cwd) = std::env::current_dir() {
        roots.push(cwd.clone());
        if let Some(p) = cwd.parent() {
            roots.push(p.to_path_buf());
            if let Some(pp) = p.parent() {
                roots.push(pp.to_path_buf());
            }
        }
    }
    roots.push(PathBuf::from(env!("CARGO_MANIFEST_DIR")));

    for root in roots {
        for base in [
            root.join("OotModStudio.Server"),
            root.join("..").join("OotModStudio.Server"),
            root.join("..").join("..").join("OotModStudio.Server"),
            root.join("cross-platform").join("OotModStudio.Server"),
        ] {
            for rel in [
                "bin/Debug/net10.0/OotModStudio.Server.dll",
                "bin/Release/net10.0/OotModStudio.Server.dll",
                "bin/Debug/net10.0/OotModStudio.Server",
                "bin/Release/net10.0/OotModStudio.Server",
            ] {
                let candidate = base.join(rel);
                if candidate.exists() {
                    return Ok(make_direct_or_dotnet(&candidate, parent_pid));
                }
            }
            let csproj = base.join("OotModStudio.Server.csproj");
            if csproj.exists() {
                let mut cmd = Command::new("dotnet");
                cmd.arg("run")
                    .arg("--no-launch-profile")
                    .arg("--project")
                    .arg(&csproj)
                    .arg("--")
                    .arg("--port")
                    .arg("0")
                    .arg("--parent-pid")
                    .arg(parent_pid);
                return Ok(cmd);
            }
        }
    }

    Err(
        "Could not locate OotModStudio.Server binary or project. Build cross-platform/OotModStudio.Server first or set OMS_SERVER_BIN."
            .to_string(),
    )
}

fn make_direct_or_dotnet(path: &Path, parent_pid: &str) -> Command {
    if path.extension().and_then(|e| e.to_str()) == Some("dll") {
        let mut cmd = Command::new("dotnet");
        cmd.arg(path)
            .arg("--port")
            .arg("0")
            .arg("--parent-pid")
            .arg(parent_pid);
        cmd
    } else {
        let mut cmd = Command::new(path);
        cmd.arg("--port")
            .arg("0")
            .arg("--parent-pid")
            .arg(parent_pid);
        cmd
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn live_sidecar_handshake_auth_and_clean_shutdown() {
        let mgr = SidecarManager::new();
        let conn = mgr
            .ensure_started()
            .expect("SidecarManager should spawn OotModStudio.Server and read ready JSON");

        assert!(conn.port > 0, "ephemeral port must be > 0");
        assert_eq!(conn.protocol_version, 1);
        assert_eq!(conn.token.len(), 64);
        assert!(mgr.connection().is_some());

        let client = reqwest::blocking::Client::builder()
            .no_proxy()
            .timeout(Duration::from_secs(5))
            .build()
            .unwrap();

        // 1. Unauthenticated request must be rejected with 401.
        let unauth = client
            .get(format!("{}/api/v1/health", conn.base_url))
            .send()
            .expect("health request failed");
        assert_eq!(unauth.status().as_u16(), 401);

        // 2. Authenticated health, readiness, config, and mods must all return 200 OK.
        let health: serde_json::Value = client
            .get(format!("{}/api/v1/health", conn.base_url))
            .bearer_auth(&conn.token)
            .send()
            .expect("auth health failed")
            .error_for_status()
            .unwrap()
            .json()
            .unwrap();
        assert_eq!(health["ok"], serde_json::Value::Bool(true));
        assert_eq!(health["protocolVersion"], serde_json::json!(1));

        let readiness: serde_json::Value = client
            .get(format!("{}/api/v1/readiness", conn.base_url))
            .bearer_auth(&conn.token)
            .send()
            .expect("readiness failed")
            .error_for_status()
            .unwrap()
            .json()
            .unwrap();
        assert!(readiness["rows"].is_array());

        let config: serde_json::Value = client
            .get(format!("{}/api/v1/config", conn.base_url))
            .bearer_auth(&conn.token)
            .send()
            .expect("config failed")
            .error_for_status()
            .unwrap()
            .json()
            .unwrap();
        assert!(config["theme"].is_string());

        let mods: serde_json::Value = client
            .get(format!("{}/api/v1/mods", conn.base_url))
            .bearer_auth(&conn.token)
            .send()
            .expect("mods failed")
            .error_for_status()
            .unwrap()
            .json()
            .unwrap();
        assert!(mods["mods"].is_array());
        assert!(mods["installStatus"].is_object());

        // 3. Clean shutdown must succeed and clear connection state.
        mgr.shutdown();
        assert!(mgr.connection().is_none());
    }
}

