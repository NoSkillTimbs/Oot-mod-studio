import { useCallback, useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { SidecarApi } from "./lib/api";
import { connectToSidecar, subscribeNativeDragDrop } from "./lib/native";
import type {
  CatalogStateDto,
  InstallStatusDto,
  JobEventDto,
  ModDto,
  SidecarConnection,
  ThemeMode,
  TopTab,
} from "./lib/types";
import { useStudioStore } from "./store/studioStore";
import { SkyBackdrop } from "./components/shell/SkyBackdrop";
import { HeaderBand } from "./components/shell/HeaderBand";
import { ContextBar } from "./components/shell/ContextBar";
import { ActivityBar } from "./components/shell/ActivityBar";
import { ToastStack } from "./components/shell/ToastStack";
import { CommandPalette } from "./components/shell/CommandPalette";
import { ImportModal } from "./components/import/ImportModal";
import { ExportPlayableModal } from "./components/mods/ExportPlayableModal";
import { ModsView } from "./views/ModsView";
import { CharactersView } from "./views/CharactersView";
import { ItemsView } from "./views/ItemsView";
import { AudioView } from "./views/AudioView";
import { SchedulesView } from "./views/SchedulesView";
import { FilesView } from "./views/FilesView";
import { SettingsView } from "./views/SettingsView";

const TABS_IN_ORDER: TopTab[] = [
  "Mods",
  "Characters",
  "Items",
  "Audio",
  "Schedules",
  "Files",
  "Settings",
];

function formatTime(iso?: string): string {
  try {
    const d = iso ? new Date(iso) : new Date();
    return d.toTimeString().slice(0, 8);
  } catch {
    return new Date().toTimeString().slice(0, 8);
  }
}

export function App() {
  const queryClient = useQueryClient();
  const [connection, setConnection] = useState<SidecarConnection | null>(null);
  const [connectError, setConnectError] = useState<string | null>(null);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [importModalState, setImportModalState] = useState<{
    open: boolean;
    sourcePath?: string | null;
    targetRomfsPath?: string | null;
  }>({ open: false });
  const [exportPlayableState, setExportPlayableState] = useState<{
    open: boolean;
    mod?: ModDto | null;
  }>({ open: false });

  const openImportModal = useCallback(
    (opts: { sourcePath?: string; targetRomfsPath?: string } = {}) => {
      setImportModalState({
        open: true,
        sourcePath: opts.sourcePath ?? null,
        targetRomfsPath: opts.targetRomfsPath ?? null,
      });
    },
    [],
  );

  const activeTab = useStudioStore((s) => s.activeTab);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);
  const setTheme = useStudioStore((s) => s.setTheme);
  const setPreviewOpts = useStudioStore((s) => s.setPreviewOpts);
  const pushLog = useStudioStore((s) => s.pushLog);
  const upsertJob = useStudioStore((s) => s.upsertJob);
  const pushToast = useStudioStore((s) => s.pushToast);
  const setCatalogState = useStudioStore((s) => s.setCatalogState);
  const liveInstallStatus = useStudioStore((s) => s.liveInstallStatus);
  const setLiveInstallStatus = useStudioStore((s) => s.setLiveInstallStatus);
  const dropHint = useStudioStore((s) => s.dropHint);
  const setDropHint = useStudioStore((s) => s.setDropHint);
  const pokeInstallCountdown = useStudioStore((s) => s.pokeInstallCountdown);

  const initSidecar = useCallback(async () => {
    setConnectError(null);
    try {
      const conn = await connectToSidecar();
      setConnection(conn);
      pushLog({
        ts: formatTime(),
        tone: "good",
        text: `Connected to OotModStudio.Server on 127.0.0.1:${conn.port} (${conn.platform}, PID ${conn.pid})`,
      });
    } catch (err) {
      setConnectError(err instanceof Error ? err.message : String(err));
    }
  }, [pushLog]);

  useEffect(() => {
    void initSidecar();
  }, [initSidecar]);

  const api = useMemo(() => (connection ? new SidecarApi(connection) : null), [connection]);

  // Core queries
  const configQuery = useQuery({
    queryKey: ["config"],
    enabled: Boolean(api),
    queryFn: () => api!.getConfig(),
  });

  const readinessQuery = useQuery({
    queryKey: ["readiness"],
    enabled: Boolean(api),
    queryFn: () => api!.getReadiness(),
  });

  const modsQuery = useQuery({
    queryKey: ["mods"],
    enabled: Boolean(api),
    queryFn: () => api!.getMods(),
  });

  const targetsQuery = useQuery({
    queryKey: ["targets"],
    enabled: Boolean(api),
    queryFn: () => api!.getTargets(),
  });

  const gameModesQuery = useQuery({
    queryKey: ["game-modes"],
    enabled: Boolean(api),
    queryFn: () => api!.getGameModes(),
  });

  // Sync saved theme & preview preferences from backend config
  useEffect(() => {
    const cfg = configQuery.data;
    if (!cfg) return;
    setTheme(cfg.theme === "dark" ? "dark" : "hyrule");
    setPreviewOpts({
      textured: cfg.previewTextured ?? true,
      skeleton: cfg.previewSkeleton ?? false,
      light3d: Boolean(cfg.light3d),
    });
  }, [configQuery.data, setTheme, setPreviewOpts]);

  const refreshAll = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: ["config"] });
    void queryClient.invalidateQueries({ queryKey: ["readiness"] });
    void queryClient.invalidateQueries({ queryKey: ["mods"] });
    void queryClient.invalidateQueries({ queryKey: ["targets"] });
    void queryClient.invalidateQueries({ queryKey: ["catalog"] });
  }, [queryClient]);

  // Subscribe to Bearer-authenticated SSE event stream
  useEffect(() => {
    if (!api) return;
    return api.subscribeEvents(
      (type, data) => {
        if (type === "log" && data && typeof data === "object") {
          const d = data as { ts?: string; tone?: "info" | "good" | "warn" | "bad"; text?: string; jobKey?: string };
          if (d.text) {
            pushLog({
              ts: formatTime(d.ts),
              tone: d.tone ?? "info",
              text: d.text,
              jobKey: d.jobKey,
            });
          }
        } else if (type === "job.started" || type === "job.progress" || type === "job.ended") {
          const job = data as JobEventDto;
          upsertJob(job);
          if (type === "job.ended") {
            if (job.outcome === "done") {
              pushToast({ tone: "good", text: `${job.title} finished.` });
            } else if (job.outcome === "failed") {
              pushToast({ tone: "bad", text: `${job.title} failed: ${job.error ?? "unknown error"}` });
            } else if (job.outcome === "cancelled") {
              pushToast({ tone: "info", text: `${job.title} cancelled.` });
            }
            void queryClient.invalidateQueries({ queryKey: ["mods"] });
            void queryClient.invalidateQueries({ queryKey: ["readiness"] });
          }
        } else if (type === "mods.changed") {
          void queryClient.invalidateQueries({ queryKey: ["mods"] });
        } else if (type === "config.changed") {
          refreshAll();
        } else if (type === "mode.changed") {
          void queryClient.invalidateQueries({ queryKey: ["game-modes"] });
          refreshAll();
        } else if (type === "install.state" && data && typeof data === "object") {
          setLiveInstallStatus(data as InstallStatusDto);
        } else if (type === "catalog.state" && data && typeof data === "object") {
          setCatalogState(data as CatalogStateDto);
          if ((data as CatalogStateDto).state === "ready") {
            void queryClient.invalidateQueries({ queryKey: ["catalog"] });
          }
        } else if (type === "toast" && data && typeof data === "object") {
          const t = data as { tone?: "info" | "good" | "warn" | "bad"; text?: string; undoToken?: string };
          if (t.text) pushToast({ tone: t.tone ?? "info", text: t.text, undoToken: t.undoToken });
        }
      },
      () => {
        // transient reconnects are silent
      },
    );
  }, [api, pushLog, upsertJob, pushToast, setCatalogState, setLiveInstallStatus, queryClient, refreshAll]);

  // Native OS file drag-and-drop & single-instance "Open with"
  const handleDroppedPaths = useCallback(
    async (paths: string[]) => {
      if (!api || paths.length === 0) return;
      try {
        const { items } = await api.identifyDrop(paths);
        for (const item of items) {
          if (item.kind === "NupDump") {
            await api.patchConfig({ gameNup: item.path });
            pushToast({ tone: "good", text: `Game dump set: ${item.path.split(/[/\\]/).pop()}` });
            refreshAll();
          } else if (item.kind === "FolderMod" || item.kind === "ArchiveMod") {
            setActiveTab("Mods");
            await api.importMod(item.path);
            pushToast({ tone: "info", text: `Importing ${item.path.split(/[/\\]/).pop()}…` });
          } else if (item.kind === "SourceModel" || item.kind === "OtrPack") {
            openImportModal({ sourcePath: item.path });
            pushToast({
              tone: "info",
              text: `Opened 3D import wizard for ${item.path.split(/[/\\]/).pop()}.`,
            });
          } else {
            pushToast({
              tone: "warn",
              text: `${item.path.split(/[/\\]/).pop()}: ${item.reason ?? `detected as ${item.kind}`}`,
            });
          }
        }
      } catch (err) {
        pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Drop failed" });
      }
    },
    [api, openImportModal, pushToast, refreshAll, setActiveTab],
  );

  useEffect(() => {
    if (!api) return;
    let cleanup = () => {};
    void subscribeNativeDragDrop({
      onEnter: (paths) => {
        const first = paths[0]?.split(/[/\\]/).pop() ?? "file";
        setDropHint(
          paths.length === 1
            ? `Drop ${first} to import or configure game dump`
            : `Drop ${paths.length} items to import`,
        );
      },
      onLeave: () => setDropHint(null),
      onDrop: (paths) => {
        setDropHint(null);
        void handleDroppedPaths(paths);
      },
      onOpenPaths: (paths) => {
        void handleDroppedPaths(paths);
      },
    }).then((fn) => {
      cleanup = fn;
    });
    return () => cleanup();
  }, [api, handleDroppedPaths, setDropHint]);

  const handleInstallNow = useCallback(async () => {
    if (!api) return;
    try {
      await api.startInstall(true);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Install failed" });
    }
  }, [api, pushToast]);

  const handleSwitchTheme = useCallback(
    async (next: ThemeMode) => {
      setTheme(next);
      if (api) {
        try {
          await api.patchConfig({ theme: next });
        } catch {
          // ignore
        }
      }
    },
    [api, setTheme],
  );

  // Global keyboard shortcuts (⌘/Ctrl+1..7, ⌘/Ctrl+K, ⌘/Ctrl+I)
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const mod = e.metaKey || e.ctrlKey;
      if (!mod) return;
      const lower = e.key.toLowerCase();
      if (lower === "k") {
        e.preventDefault();
        setPaletteOpen((v) => !v);
        return;
      }
      if (lower === "i") {
        e.preventDefault();
        void handleInstallNow();
        return;
      }
      if (e.key >= "1" && e.key <= "7") {
        const idx = Number(e.key) - 1;
        if (TABS_IN_ORDER[idx]) {
          e.preventDefault();
          setActiveTab(TABS_IN_ORDER[idx]);
        }
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [setActiveTab, handleInstallNow]);

  const mods = modsQuery.data?.mods ?? [];
  const workingMod = mods.find((m) => m.isWorking) ?? null;
  const installStatus = liveInstallStatus ?? modsQuery.data?.installStatus ?? null;

  const handleToggleMod = async (mod: ModDto) => {
    if (!api) return;
    try {
      await api.patchMod(mod.id, { enabled: !mod.enabled });
      await queryClient.invalidateQueries({ queryKey: ["mods"] });
      if ((targetsQuery.data?.targets ?? []).some((t) => t.enabled)) {
        pokeInstallCountdown();
      }
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not toggle mod" });
    }
  };

  const handleSelectWorkingMod = async (id: string | null) => {
    if (!api) return;
    try {
      await api.setWorkingMod(id);
      await queryClient.invalidateQueries({ queryKey: ["mods"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not set working mod" });
    }
  };

  const handleCreateMod = async (name: string) => {
    if (!api) return;
    try {
      await api.createMod(name);
      await queryClient.invalidateQueries({ queryKey: ["mods"] });
      pushToast({ tone: "good", text: `Created mod "${name}".` });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not create mod" });
    }
  };

  const handleImportMod = async (path: string) => {
    if (!api) return;
    try {
      await api.importMod(path);
      pushToast({ tone: "info", text: `Importing ${path.split(/[/\\]/).pop()}…` });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not import mod" });
    }
  };

  const handleReorderMod = async (id: string, newIndex: number) => {
    if (!api) return;
    try {
      await api.reorderMods({ id, newIndex });
      await queryClient.invalidateQueries({ queryKey: ["mods"] });
      if ((targetsQuery.data?.targets ?? []).some((t) => t.enabled)) {
        pokeInstallCountdown();
      }
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not reorder mod" });
    }
  };

  const handleDeleteMod = async (mod: ModDto) => {
    if (!api) return;
    try {
      await api.deleteMod(mod.id);
      await queryClient.invalidateQueries({ queryKey: ["mods"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not delete mod" });
    }
  };

  const handleUndo = async (token: string) => {
    if (!api) return;
    try {
      await api.undoModDelete(token);
      await queryClient.invalidateQueries({ queryKey: ["mods"] });
      pushToast({ tone: "good", text: "Restored mod." });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Undo failed" });
    }
  };

  const handleCancelJob = async (jobId: string) => {
    if (!api) return;
    try {
      await api.cancelJob(jobId);
    } catch {
      // ignore if already ended
    }
  };

  const handleSelectGameMode = async (modeId: string) => {
    if (!api) return;
    try {
      const res = await api.setGameMode(modeId);
      await queryClient.invalidateQueries({ queryKey: ["game-modes"] });
      pushToast({
        tone: "good",
        text: `Switched mode to ${res.mode.title || res.mode.game} (${res.mode.platform}).`,
      });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not switch game mode" });
    }
  };

  return (
    <div className="relative w-full h-full flex flex-col overflow-hidden">
      <SkyBackdrop />

      {/* Drag-and-Drop Hint Banner */}
      {dropHint && (
        <div
          className="fixed top-0 inset-x-0 z-50 h-9 flex items-center justify-center text-sm font-bold shadow-lg"
          style={{ background: "var(--gold)", color: "var(--back)" }}
        >
          {dropHint}
        </div>
      )}

      <HeaderBand
        onOpenCommandPalette={() => setPaletteOpen(true)}
        gameModes={gameModesQuery.data?.modes ?? []}
        currentModeId={gameModesQuery.data?.currentMode}
        onSelectGameMode={(id) => void handleSelectGameMode(id)}
      />

      <ContextBar
        mods={mods}
        workingMod={workingMod}
        installStatus={installStatus}
        readiness={readinessQuery.data ?? null}
        onSelectWorkingMod={(id) => void handleSelectWorkingMod(id)}
        onInstallNow={() => void handleInstallNow()}
      />

      {/* Main Content Workspace */}
      <main className="relative z-10 flex-1 min-h-0 flex flex-col overflow-hidden">
        {connectError ? (
          <div className="flex-1 flex flex-col items-center justify-center p-6 text-center gap-3">
            <div className="text-base font-bold" style={{ color: "var(--bad)" }}>
              Could not start OotModStudio.Server sidecar
            </div>
            <p className="text-xs max-w-md font-mono" style={{ color: "var(--muted)" }}>
              {connectError}
            </p>
            <button type="button" onClick={() => void initSidecar()} className="slab-btn primary">
              Retry Connection
            </button>
          </div>
        ) : !api ? (
          <div className="flex-1 flex flex-col items-center justify-center gap-3">
            <div className="magic-meter-track w-52">
              <div className="magic-meter-indeterminate" />
            </div>
            <span className="text-xs" style={{ color: "var(--muted)" }}>
              Starting .NET 10 OotModStudio sidecar…
            </span>
          </div>
        ) : activeTab === "Mods" ? (
          <ModsView
            api={api}
            mods={mods}
            onToggleMod={(m) => void handleToggleMod(m)}
            onSelectWorkingMod={(id) => void handleSelectWorkingMod(id)}
            onCreateMod={(name) => void handleCreateMod(name)}
            onImportMod={(p) => void handleImportMod(p)}
            onReorderMod={(id, idx) => void handleReorderMod(id, idx)}
            onDeleteMod={(m) => void handleDeleteMod(m)}
            onInstallNow={() => void handleInstallNow()}
            onOpenImport={openImportModal}
            onOpenExportPlayable={(m) => setExportPlayableState({ open: true, mod: m })}
          />
        ) : activeTab === "Characters" ? (
          <CharactersView
            api={api}
            workingMod={workingMod}
            onOpenImport={openImportModal}
          />
        ) : activeTab === "Items" ? (
          <ItemsView
            api={api}
            workingMod={workingMod}
            onOpenImport={openImportModal}
          />
        ) : activeTab === "Audio" ? (
          <AudioView api={api} workingMod={workingMod} />
        ) : activeTab === "Schedules" ? (
          <SchedulesView api={api} workingMod={workingMod} />
        ) : activeTab === "Files" ? (
          <FilesView api={api} workingMod={workingMod} />
        ) : (
          <SettingsView
            api={api}
            config={configQuery.data ?? null}
            readiness={readinessQuery.data ?? null}
            targets={targetsQuery.data?.targets ?? []}
            onRefreshAll={refreshAll}
          />
        )}
      </main>

      <ActivityBar connection={connection} onCancelJob={(id) => void handleCancelJob(id)} />

      <ToastStack onUndo={(token) => void handleUndo(token)} />

      <CommandPalette
        open={paletteOpen}
        onClose={() => setPaletteOpen(false)}
        mods={mods}
        onInstallNow={() => void handleInstallNow()}
        onSwitchTheme={(t) => void handleSwitchTheme(t)}
      />

      {api && (
        <>
          <ImportModal
            open={importModalState.open}
            api={api}
            mods={mods}
            workingMod={workingMod}
            initialSourcePath={importModalState.sourcePath}
            initialTargetRomfsPath={importModalState.targetRomfsPath}
            onClose={() => setImportModalState((prev) => ({ ...prev, open: false }))}
          />
          <ExportPlayableModal
            open={exportPlayableState.open}
            api={api}
            mods={mods}
            initialMod={exportPlayableState.mod}
            onClose={() => setExportPlayableState((prev) => ({ ...prev, open: false }))}
          />
        </>
      )}
    </div>
  );
}
