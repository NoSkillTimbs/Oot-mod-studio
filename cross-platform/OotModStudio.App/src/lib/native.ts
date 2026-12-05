import { invoke } from "@tauri-apps/api/core";
import { listen, type UnlistenFn } from "@tauri-apps/api/event";
import { open } from "@tauri-apps/plugin-dialog";
import { revealItemInDir } from "@tauri-apps/plugin-opener";
import type { SidecarConnection } from "./types";

export function isTauriRuntime(): boolean {
  return typeof window !== "undefined" && "__TAURI_INTERNALS__" in window;
}

export async function connectToSidecar(): Promise<SidecarConnection> {
  if (isTauriRuntime()) {
    return invoke<SidecarConnection>("get_sidecar_connection");
  }
  // Browser dev fallback (vite dev / Playwright visual audits without Tauri shell)
  const params =
    typeof window !== "undefined" ? new URLSearchParams(window.location.search) : null;
  const qpPort = params?.get("port")?.trim() || "";
  const qpUrl = params?.get("url")?.trim() || "";
  const qpToken = params?.get("token")?.trim() || "";

  if (typeof sessionStorage !== "undefined") {
    if (qpPort) sessionStorage.setItem("oms.dev.port", qpPort);
    if (qpUrl) sessionStorage.setItem("oms.dev.url", qpUrl);
    if (qpToken) sessionStorage.setItem("oms.dev.token", qpToken);
  }

  const storedPort =
    typeof sessionStorage !== "undefined" ? sessionStorage.getItem("oms.dev.port") || "" : "";
  const storedUrl =
    typeof sessionStorage !== "undefined" ? sessionStorage.getItem("oms.dev.url") || "" : "";
  const storedToken =
    typeof sessionStorage !== "undefined" ? sessionStorage.getItem("oms.dev.token") || "" : "";

  const envPort = import.meta.env.VITE_OMS_PORT || "";
  const portStr = qpPort || storedPort || envPort;
  const baseUrl =
    qpUrl ||
    storedUrl ||
    (portStr ? `http://127.0.0.1:${portStr}` : "") ||
    import.meta.env.VITE_OMS_URL ||
    "http://127.0.0.1:5050";
  const token = qpToken || storedToken || import.meta.env.VITE_OMS_TOKEN || "";

  return {
    baseUrl,
    token,
    port: Number(new URL(baseUrl).port) || 5050,
    pid: 0,
    protocolVersion: 1,
    platform: "browser-dev",
  };
}

export async function pickFileDialog(opts: {
  title: string;
  filters?: { name: string; extensions: string[] }[];
}): Promise<string | null> {
  if (!isTauriRuntime()) {
    const entered = window.prompt(opts.title);
    return entered?.trim() || null;
  }
  const selected = await open({
    title: opts.title,
    multiple: false,
    directory: false,
    filters: opts.filters,
  });
  return typeof selected === "string" ? selected : null;
}

export async function pickFolderDialog(title: string): Promise<string | null> {
  if (!isTauriRuntime()) {
    const entered = window.prompt(title);
    return entered?.trim() || null;
  }
  const selected = await open({
    title,
    multiple: false,
    directory: true,
  });
  return typeof selected === "string" ? selected : null;
}

export async function revealInFileManager(path: string): Promise<void> {
  if (!isTauriRuntime()) return;
  await revealItemInDir(path);
}

export async function subscribeNativeDragDrop(handlers: {
  onEnter: (paths: string[]) => void;
  onLeave: () => void;
  onDrop: (paths: string[]) => void;
  onOpenPaths: (paths: string[]) => void;
}): Promise<() => void> {
  if (!isTauriRuntime()) return () => {};
  const unlisteners: UnlistenFn[] = [];
  unlisteners.push(await listen<string[]>("oms://drag-enter", (e) => handlers.onEnter(e.payload)));
  unlisteners.push(await listen("oms://drag-leave", () => handlers.onLeave()));
  unlisteners.push(await listen<string[]>("oms://drag-drop", (e) => handlers.onDrop(e.payload)));
  unlisteners.push(await listen<string[]>("oms://open-paths", (e) => handlers.onOpenPaths(e.payload)));
  return () => {
    for (const u of unlisteners) u();
  };
}
