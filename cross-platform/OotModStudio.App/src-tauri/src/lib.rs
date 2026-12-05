mod sidecar;

use sidecar::{SidecarConnection, SidecarManager};
use tauri::{Emitter, Manager, RunEvent, WindowEvent};

#[tauri::command]
async fn get_sidecar_connection(
    sidecar: tauri::State<'_, SidecarManager>,
) -> Result<SidecarConnection, String> {
    let mgr = sidecar.inner().clone();
    tauri::async_runtime::spawn_blocking(move || mgr.ensure_started())
        .await
        .map_err(|e| format!("Sidecar task panicked: {e}"))?
}

#[tauri::command]
fn get_platform_info() -> serde_json::Value {
    serde_json::json!({
        "os": std::env::consts::OS,
        "arch": std::env::consts::ARCH,
    })
}

pub fn run() {
    let sidecar = SidecarManager::new();
    let sidecar_for_exit = sidecar.clone();

    let app = tauri::Builder::default()
        .manage(sidecar.clone())
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_window_state::Builder::new().build())
        .plugin(tauri_plugin_single_instance::init(|app, argv, _cwd| {
            // Focus existing window and forward any "Open with" file paths to the WebView.
            if let Some(window) = app.get_webview_window("main") {
                let _ = window.unminimize();
                let _ = window.show();
                let _ = window.set_focus();
            }
            let paths: Vec<String> = argv.into_iter().skip(1).collect();
            if !paths.is_empty() {
                let _ = app.emit("oms://open-paths", paths);
            }
        }))
        .invoke_handler(tauri::generate_handler![
            get_sidecar_connection,
            get_platform_info,
        ])
        .setup(move |app| {
            // Start sidecar eagerly in background so it's warm before React mounts.
            let mgr = sidecar.clone();
            std::thread::spawn(move || {
                if let Err(err) = mgr.ensure_started() {
                    eprintln!("[OotModStudio] sidecar warmup error: {err}");
                }
            });

            // Forward native OS file drag-and-drop paths to the WebView.
            if let Some(window) = app.get_webview_window("main") {
                let win_clone = window.clone();
                window.on_window_event(move |event| {
                    if let WindowEvent::DragDrop(drop_event) = event {
                        match drop_event {
                            tauri::DragDropEvent::Enter { paths, .. } => {
                                let strs: Vec<String> = paths
                                    .iter()
                                    .map(|p| p.to_string_lossy().to_string())
                                    .collect();
                                let _ = win_clone.emit("oms://drag-enter", strs);
                            }
                            tauri::DragDropEvent::Leave => {
                                let _ = win_clone.emit("oms://drag-leave", ());
                            }
                            tauri::DragDropEvent::Drop { paths, .. } => {
                                let strs: Vec<String> = paths
                                    .iter()
                                    .map(|p| p.to_string_lossy().to_string())
                                    .collect();
                                let _ = win_clone.emit("oms://drag-drop", strs);
                            }
                            _ => {}
                        }
                    }
                });
            }

            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building OoT Mod Studio");

    app.run(move |_app_handle, event| {
        if let RunEvent::Exit = event {
            sidecar_for_exit.shutdown();
        }
    });
}
