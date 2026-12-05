import { CheckCircle2, AlertTriangle, FolderOpen, Radar, Trash2, Plus } from "lucide-react";
import type { SidecarApi } from "../lib/api";
import { pickFileDialog, pickFolderDialog } from "../lib/native";
import type { ReadinessResponse, StudioConfigDto, TargetDto, ThemeMode } from "../lib/types";
import { useStudioStore } from "../store/studioStore";
import { SidePanel } from "../components/shell/SidePanel";

interface SettingsViewProps {
  api: SidecarApi;
  config: StudioConfigDto | null;
  readiness: ReadinessResponse | null;
  targets: TargetDto[];
  onRefreshAll: () => void;
}

export function SettingsView({
  api,
  config,
  readiness,
  targets,
  onRefreshAll,
}: SettingsViewProps) {
  const theme = useStudioStore((s) => s.theme);
  const setTheme = useStudioStore((s) => s.setTheme);
  const previewOpts = useStudioStore((s) => s.previewOpts);
  const setPreviewOpts = useStudioStore((s) => s.setPreviewOpts);
  const pushToast = useStudioStore((s) => s.pushToast);

  const updateConfig = async (patch: Partial<StudioConfigDto>, successMsg?: string) => {
    try {
      await api.patchConfig(patch);
      onRefreshAll();
      if (successMsg) pushToast({ tone: "good", text: successMsg });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Failed to save settings" });
    }
  };

  const handleThemeSwitch = (mode: ThemeMode) => {
    setTheme(mode);
    void updateConfig({ theme: mode });
  };

  const handlePickNup = async () => {
    const p = await pickFileDialog({
      title: "Select Ocarina of Time Switch 2 game dump (.nup)",
      filters: [{ name: "Switch 2 NUP Dump", extensions: ["nup"] }],
    });
    if (p) await updateConfig({ gameNup: p }, "Game dump updated.");
  };

  const handlePickRomfs = async () => {
    const p = await pickFolderDialog("Select extracted game romfs folder");
    if (p) await updateConfig({ gameRomfs: p }, "Game romfs folder updated.");
  };

  const handlePickLibrary = async () => {
    const p = await pickFolderDialog("Select Mod Library folder");
    if (p) await updateConfig({ modLibrary: p }, "Mod library folder updated.");
  };

  const handleDetectTargets = async () => {
    try {
      const res = await api.detectTargets();
      onRefreshAll();
      pushToast({
        tone: res.added > 0 ? "good" : "info",
        text:
          res.added > 0
            ? `Found and added ${res.added} emulator target(s).`
            : "No new emulators found (existing targets unchanged).",
      });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Detect failed" });
    }
  };

  const handleAddTargetFolder = async () => {
    const p = await pickFolderDialog("Select emulator mod folder (e.g. Ryujinx mods/contents/0400486024DEC000)");
    if (!p) return;
    const isRyujinx = p.toLowerCase().includes("ryujinx");
    try {
      await api.addTarget({
        name: isRyujinx ? "Ryujinx" : p.split(/[/\\]/).filter(Boolean).pop() || "Custom Emulator",
        path: p,
        layout: isRyujinx ? "Ryujinx" : "Eden",
        enabled: true,
      });
      onRefreshAll();
      pushToast({ tone: "good", text: "Emulator target added." });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Could not add target" });
    }
  };

  return (
    <div className="flex-1 min-h-0 flex gap-3 px-3 pb-2.5 pt-0.5 overflow-hidden">
      {/* LEFT: Setup Readiness Checklist */}
      <SidePanel title="Setup Checklist" className="w-[360px] shrink-0">
        <div className="space-y-2.5 overflow-y-auto pr-0.5 flex-1">
          <p className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
            Everything OoT Mod Studio reads stays locally on your Mac. Complete these steps to
            browse models, manage mods, and install to Ryujinx.
          </p>

          {(readiness?.rows ?? []).map((row) => {
            const done = row.state === "ready";
            const warn = row.state === "warning";
            return (
              <div
                key={row.key}
                className="p-3 rounded space-y-1.5"
                style={{
                  background: "var(--surface)",
                  border: `1px solid ${done ? "var(--border)" : warn ? "var(--warn)" : "var(--gold-solid)"}`,
                }}
              >
                <div className="flex items-center justify-between gap-2">
                  <div className="flex items-center gap-2 font-bold text-xs">
                    {done ? (
                      <CheckCircle2 size={15} style={{ color: "var(--good)" }} />
                    ) : (
                      <AlertTriangle size={15} style={{ color: "var(--warn)" }} />
                    )}
                    <span>{row.label}</span>
                  </div>
                  {row.action === "pick_dump" && (
                    <button type="button" onClick={handlePickNup} className="slab-btn primary !py-0.5 !px-2 !text-[11px]">
                      Choose .nup…
                    </button>
                  )}
                  {row.action === "pick_library" && (
                    <button type="button" onClick={handlePickLibrary} className="slab-btn primary !py-0.5 !px-2 !text-[11px]">
                      Choose…
                    </button>
                  )}
                  {row.action === "detect_targets" && (
                    <button type="button" onClick={handleDetectTargets} className="slab-btn primary !py-0.5 !px-2 !text-[11px]">
                      Detect
                    </button>
                  )}
                </div>
                <div className="text-[11px] break-all leading-snug" style={{ color: "var(--muted)" }}>
                  {row.detail}
                </div>
              </div>
            );
          })}

          {readiness?.capabilities && (
            <div
              className="p-2.5 rounded text-[11px] space-y-1"
              style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
            >
              <div className="font-bold" style={{ color: "var(--gold)" }}>
                Host Capabilities
              </div>
              <div>Platform: {readiness.capabilities.platform}</div>
              <div>Assimp (M2 import): {readiness.capabilities.hasAssimp ? "Available" : "Not installed yet (brew install assimp)"}</div>
              <div>Blender: {readiness.capabilities.hasBlender ? "Detected" : "Not detected"}</div>
            </div>
          )}
        </div>
      </SidePanel>

      {/* RIGHT: Main Settings Cards */}
      <SidePanel title="Settings" className="flex-1 min-w-0">
        <div className="space-y-4 overflow-y-auto pr-1 flex-1 max-w-[780px]">
          {/* Appearance */}
          <section
            className="p-3.5 rounded space-y-3"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            <h3 className="text-sm font-bold" style={{ color: "var(--gold)" }}>
              Appearance &amp; 3D Preview
            </h3>
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div>
                <div className="text-xs font-semibold">Theme Palette</div>
                <div className="text-[11px]" style={{ color: "var(--muted)" }}>
                  Hyrule (carved wood &amp; gold) or Dark (File-Select night sky &amp; steel-blue)
                </div>
              </div>
              <div className="inline-flex rounded p-0.5" style={{ background: "var(--back)", border: "1px solid var(--border)" }}>
                <button
                  type="button"
                  onClick={() => handleThemeSwitch("hyrule")}
                  className="px-3 py-1 rounded text-xs font-bold cursor-pointer"
                  style={{
                    background: theme === "hyrule" ? "var(--accent)" : "transparent",
                    color: theme === "hyrule" ? "var(--on-accent)" : "var(--muted)",
                  }}
                >
                  Hyrule
                </button>
                <button
                  type="button"
                  onClick={() => handleThemeSwitch("dark")}
                  className="px-3 py-1 rounded text-xs font-bold cursor-pointer"
                  style={{
                    background: theme === "dark" ? "var(--accent)" : "transparent",
                    color: theme === "dark" ? "var(--on-accent)" : "var(--muted)",
                  }}
                >
                  Dark
                </button>
              </div>
            </div>

            <label className="flex items-center justify-between gap-3 cursor-pointer pt-1">
              <div>
                <div className="text-xs font-semibold">Light 3D Preview Mode</div>
                <div className="text-[11px]" style={{ color: "var(--muted)" }}>
                  Cap preview textures at 1024 px, disable MSAA, and limit to 30 fps for lower GPU usage.
                </div>
              </div>
              <input
                type="checkbox"
                checked={previewOpts.light3d}
                onChange={(e) => {
                  const val = e.target.checked;
                  setPreviewOpts({ light3d: val });
                  void updateConfig({ light3d: val });
                }}
                className="accent-[#10a5a0] w-4 h-4 cursor-pointer"
              />
            </label>
          </section>

          {/* Game Files */}
          <section
            className="p-3.5 rounded space-y-3"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            <h3 className="text-sm font-bold" style={{ color: "var(--gold)" }}>
              Game Files &amp; Library
            </h3>

            {[
              { label: "Game dump (.nup)", value: config?.gameNup, onPick: handlePickNup },
              { label: "Extracted romfs (optional)", value: config?.gameRomfs, onPick: handlePickRomfs },
              { label: "Mod library folder", value: config?.modLibrary, onPick: handlePickLibrary },
            ].map((item) => (
              <div key={item.label} className="space-y-1">
                <div className="text-xs font-semibold">{item.label}</div>
                <div className="flex gap-2">
                  <input
                    type="text"
                    readOnly
                    value={item.value ?? ""}
                    placeholder="Not configured"
                    className="flex-1 px-2.5 py-1.5 rounded text-xs outline-none font-mono"
                    style={{
                      background: "var(--back)",
                      border: "1px solid var(--border)",
                      color: item.value ? "var(--text)" : "var(--muted)",
                    }}
                  />
                  <button type="button" onClick={item.onPick} className="slab-btn">
                    <FolderOpen size={13} /> Browse…
                  </button>
                </div>
              </div>
            ))}
          </section>

          {/* Emulator Targets */}
          <section
            className="p-3.5 rounded space-y-3"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            <div className="flex items-center justify-between gap-2">
              <div>
                <h3 className="text-sm font-bold" style={{ color: "var(--gold)" }}>
                  Emulator Install Targets
                </h3>
                <div className="text-[11px]" style={{ color: "var(--muted)" }}>
                  macOS Ryujinx installs to ~/Library/Application Support/Ryujinx/mods/contents/0400486024DEC000
                </div>
              </div>
              <div className="flex gap-1.5">
                <button type="button" onClick={handleDetectTargets} className="slab-btn primary">
                  <Radar size={13} /> Detect
                </button>
                <button type="button" onClick={handleAddTargetFolder} className="slab-btn">
                  <Plus size={13} /> Add folder…
                </button>
              </div>
            </div>

            {targets.length === 0 ? (
              <div className="text-xs py-2" style={{ color: "var(--muted)" }}>
                No targets configured yet. Click <strong>Detect</strong> to locate Ryujinx automatically.
              </div>
            ) : (
              <div className="space-y-2">
                {targets.map((t) => (
                  <div
                    key={`${t.index}-${t.path}`}
                    className="p-2.5 rounded flex items-center justify-between gap-3"
                    style={{ background: "var(--back)", border: "1px solid var(--border)" }}
                  >
                    <label className="flex items-center gap-2.5 min-w-0 cursor-pointer flex-1">
                      <input
                        type="checkbox"
                        checked={t.enabled}
                        onChange={async () => {
                          await api.patchTarget(t.index, { enabled: !t.enabled });
                          onRefreshAll();
                        }}
                        className="accent-[#10a5a0] w-4 h-4 cursor-pointer shrink-0"
                      />
                      <div className="min-w-0">
                        <div className="text-xs font-bold truncate">
                          {t.name}{" "}
                          <span className="font-normal text-[11px]" style={{ color: "var(--muted)" }}>
                            ({t.layout})
                          </span>
                        </div>
                        <div className="text-[11px] font-mono truncate" style={{ color: "var(--muted)" }}>
                          {t.path}
                        </div>
                      </div>
                    </label>
                    <button
                      type="button"
                      onClick={async () => {
                        await api.deleteTarget(t.index);
                        onRefreshAll();
                      }}
                      className="slab-btn danger !p-1.5"
                      title="Remove target"
                    >
                      <Trash2 size={13} />
                    </button>
                  </div>
                ))}
              </div>
            )}
          </section>
        </div>
      </SidePanel>
    </div>
  );
}
