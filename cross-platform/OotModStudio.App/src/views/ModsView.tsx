import { useEffect, useMemo, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import {
  AlertTriangle,
  Archive,
  ArrowDown,
  ArrowUp,
  CheckCircle2,
  FolderOpen,
  Package,
  Plus,
  Power,
  Search,
  ShieldCheck,
  Trash2,
  Upload,
} from "lucide-react";
import type { SidecarApi } from "../lib/api";
import { pickFileDialog, pickFolderDialog, revealInFileManager } from "../lib/native";
import type { ModCheckResponse, ModDto } from "../lib/types";
import { useStudioStore } from "../store/studioStore";
import { PreviewFrame } from "../components/preview/PreviewFrame";
import { SidePanel } from "../components/shell/SidePanel";

interface ModsViewProps {
  api: SidecarApi;
  mods: ModDto[];
  onToggleMod: (mod: ModDto) => void;
  onSelectWorkingMod: (id: string) => void;
  onCreateMod: (name: string) => void;
  onImportMod: (path: string) => void;
  onReorderMod: (id: string, newIndex: number) => void;
  onDeleteMod: (mod: ModDto) => void;
  onInstallNow: () => void;
  onOpenImport: (opts: { sourcePath?: string; targetRomfsPath?: string }) => void;
  onOpenExportPlayable: (mod: ModDto) => void;
}

export function ModsView({
  api,
  mods,
  onToggleMod,
  onSelectWorkingMod,
  onCreateMod,
  onImportMod,
  onReorderMod,
  onDeleteMod,
  onInstallNow,
  onOpenImport,
  onOpenExportPlayable,
}: ModsViewProps) {
  const selectedModId = useStudioStore((s) => s.selectedModId);
  const setSelectedModId = useStudioStore((s) => s.setSelectedModId);
  const previewOpts = useStudioStore((s) => s.previewOpts);
  const countdownEndsAt = useStudioStore((s) => s.countdownEndsAt);
  const countdownSwitches = useStudioStore((s) => s.countdownSwitches);
  const clearCountdown = useStudioStore((s) => s.clearInstallCountdown);
  const pushToast = useStudioStore((s) => s.pushToast);

  const [filter, setFilter] = useState("");
  const [newModPrompt, setNewModPrompt] = useState(false);
  const [newModName, setNewModName] = useState("");
  const [pickedModelPath, setPickedModelPath] = useState<string | null>(null);
  const [hiddenParts, setHiddenParts] = useState<Set<string>>(new Set());
  const [secondsLeft, setSecondsLeft] = useState(0);
  const [checkResult, setCheckResult] = useState<ModCheckResponse | null>(null);
  const [checkingMod, setCheckingMod] = useState(false);
  const [zippingMod, setZippingMod] = useState(false);

  // 7-second InstallCountdown ticker
  useEffect(() => {
    if (!countdownEndsAt) {
      setSecondsLeft(0);
      return;
    }
    const tick = () => {
      const left = Math.ceil((countdownEndsAt - Date.now()) / 1000);
      if (left <= 0) {
        clearCountdown();
        onInstallNow();
      } else {
        setSecondsLeft(left);
      }
    };
    tick();
    const id = window.setInterval(tick, 250);
    return () => window.clearInterval(id);
  }, [countdownEndsAt, clearCountdown, onInstallNow]);

  const selectedMod = useMemo(() => {
    if (mods.length === 0) return null;
    return (
      mods.find((m) => m.id === selectedModId) ??
      mods.find((m) => m.isWorking) ??
      mods[0]
    );
  }, [mods, selectedModId]);

  useEffect(() => {
    if (selectedMod && selectedMod.id !== selectedModId) {
      setSelectedModId(selectedMod.id);
    }
  }, [selectedMod, selectedModId, setSelectedModId]);

  // Pick first previewable model choice when mod changes
  useEffect(() => {
    setPickedModelPath(selectedMod?.modelChoices?.[0]?.romfsPath ?? null);
    setHiddenParts(new Set());
    setCheckResult(null);
  }, [selectedMod?.id]);

  const handleCheckMod = async (mod: ModDto) => {
    setCheckingMod(true);
    try {
      const res = await api.checkMod({ mod: mod.id });
      setCheckResult(res);
      pushToast({
        tone: res.summary.problems > 0 ? "bad" : res.summary.warnings > 0 ? "warn" : "good",
        text: `Mod check: ${res.summary.problems} problem(s), ${res.summary.warnings} warning(s).`,
      });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Mod check failed" });
    } finally {
      setCheckingMod(false);
    }
  };

  const handleExportZip = async (mod: ModDto) => {
    const dest = await pickFolderDialog(`Export "${mod.name}" as .zip to folder`);
    if (!dest) return;
    setZippingMod(true);
    try {
      const res = await api.exportModZip({ mod: mod.id, destination: dest });
      pushToast({
        tone: "good",
        text: `Exported ${res.folderName}.zip (${res.sizeText}).`,
      });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Export .zip failed" });
    } finally {
      setZippingMod(false);
    }
  };

  const activeModelPath = pickedModelPath ?? selectedMod?.modelChoices?.[0]?.romfsPath ?? null;
  const maxTexSize = previewOpts.light3d ? 1024 : 0;

  const {
    data: glbBuffer,
    isFetching: glbLoading,
    error: glbError,
  } = useQuery({
    queryKey: ["preview-glb", "mod", selectedMod?.id, activeModelPath, maxTexSize],
    enabled: Boolean(selectedMod && activeModelPath),
    staleTime: 60_000,
    queryFn: ({ signal }) =>
      api.fetchPreviewGlb({
        path: activeModelPath!,
        scope: "mod",
        mod: selectedMod!.id,
        maxTexSize,
        signal,
      }),
  });

  const { data: meta } = useQuery({
    queryKey: ["preview-meta", "mod", selectedMod?.id, activeModelPath],
    enabled: Boolean(selectedMod && activeModelPath),
    staleTime: 60_000,
    queryFn: ({ signal }) =>
      api.fetchPreviewMeta({
        path: activeModelPath!,
        scope: "mod",
        mod: selectedMod!.id,
        signal,
      }),
  });

  const hiddenMeshes = useMemo(() => {
    const out = new Set<string>();
    if (!meta) return out;
    for (const g of meta.partGroups) {
      if (hiddenParts.has(g.part)) {
        for (const mesh of g.meshes) out.add(mesh);
      }
    }
    return out;
  }, [meta, hiddenParts]);

  const filtered = useMemo(() => {
    const q = filter.trim().toLowerCase();
    if (!q) return mods;
    return mods.filter(
      (m) =>
        m.name.toLowerCase().includes(q) ||
        m.id.toLowerCase().includes(q) ||
        (m.author?.toLowerCase().includes(q) ?? false),
    );
  }, [mods, filter]);

  const ownMods = filtered.filter((m) => !m.isImported);
  const importedMods = filtered.filter((m) => m.isImported);

  const handleImportClick = async () => {
    const picked = await pickFileDialog({
      title: "Import mod archive (.zip, .7z, .rar)",
      filters: [{ name: "Mod Archives", extensions: ["zip", "7z", "rar"] }],
    });
    if (picked) onImportMod(picked);
  };

  const handleCreateSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    const trimmed = newModName.trim();
    if (!trimmed) return;
    onCreateMod(trimmed);
    setNewModName("");
    setNewModPrompt(false);
  };

  const renderTile = (m: ModDto, group: ModDto[], groupIdx: number) => {
    const isSel = selectedMod?.id === m.id;
    return (
      <div
        key={m.id}
        role="button"
        tabIndex={0}
        onClick={() => {
          setSelectedModId(m.id);
          onSelectWorkingMod(m.id);
        }}
        onKeyDown={(e) => {
          if (e.key === " ") {
            e.preventDefault();
            onToggleMod(m);
          }
        }}
        className={`mod-tile ${m.enabled ? "on" : ""} ${m.isWorking ? "working" : ""} ${isSel ? "selected" : ""}`}
        title={`${m.name} — Click to work on it, power icon to toggle`}
      >
        <div className="flex items-center justify-between gap-1 text-[11px]">
          <span className="tile-muted font-semibold truncate">
            {m.order + 1}
            {m.isWorking ? " ✎" : ""}
          </span>
          <div className="flex items-center gap-1">
            {m.clashes.length > 0 && (
              <span
                className="px-1 text-[10px] rounded-sm"
                style={{
                  background: "var(--surface)",
                  border: "1px solid var(--warn)",
                  color: "var(--warn)",
                }}
                title={`${m.clashes.length} clash(es)`}
              >
                ⚠
              </span>
            )}
            <button
              type="button"
              className="power-ring"
              onClick={(e) => {
                e.stopPropagation();
                onToggleMod(m);
              }}
              title={m.enabled ? "Switch off" : "Switch on"}
            >
              <Power size={11} strokeWidth={2.6} />
            </button>
          </div>
        </div>

        <div className="font-bold text-[12.5px] leading-tight my-1 line-clamp-2">{m.name}</div>

        <div className="flex items-center justify-between gap-1">
          <span className="tile-muted text-[10.5px] truncate">
            {m.fileCount > 0
              ? `${m.fileCount} file${m.fileCount === 1 ? "" : "s"}`
              : m.codePatchCount > 0
                ? `${m.codePatchCount} patch${m.codePatchCount === 1 ? "" : "es"}`
                : "Empty mod"}
          </span>
          {isSel && group.length > 1 && (
            <div className="flex items-center gap-0.5" onClick={(e) => e.stopPropagation()}>
              {groupIdx > 0 && (
                <button
                  type="button"
                  onClick={() => onReorderMod(m.id, group[groupIdx - 1].order)}
                  title="Move up in load order"
                  className="p-0.5 rounded hover:bg-black/20 cursor-pointer"
                >
                  <ArrowUp size={11} />
                </button>
              )}
              {groupIdx < group.length - 1 && (
                <button
                  type="button"
                  onClick={() => onReorderMod(m.id, group[groupIdx + 1].order)}
                  title="Move down in load order"
                  className="p-0.5 rounded hover:bg-black/20 cursor-pointer"
                >
                  <ArrowDown size={11} />
                </button>
              )}
            </div>
          )}
        </div>
      </div>
    );
  };

  const previewDesc = selectedMod
    ? [
        activeModelPath ? `Showing ${activeModelPath.split("/").pop()}` : null,
        selectedMod.summary ||
          `${selectedMod.fileCount} files${selectedMod.codePatchCount ? ` · ${selectedMod.codePatchCount} code patches` : ""}`,
        `${selectedMod.author ? `by ${selectedMod.author} · ` : ""}${selectedMod.enabled ? "On" : "Off"}`,
      ]
        .filter(Boolean)
        .join("\n")
    : "Pick a mod on the left or drop a .zip / mod folder onto this window.";

  return (
    <div className="flex-1 min-h-0 flex gap-3 px-3 pb-2.5 pt-0.5">
      {/* LEFT: Mod Library */}
      <SidePanel
        title="Mod Library"
        className="w-[330px] shrink-0"
        headerRight={
          <>
            <button
              type="button"
              onClick={handleImportClick}
              className="slab-btn !py-1 !px-2 !text-[11.5px]"
              title="Import mod archive"
            >
              <Upload size={12} /> Import
            </button>
            <button
              type="button"
              onClick={() => setNewModPrompt((v) => !v)}
              className="slab-btn primary !py-1 !px-2.5 !text-[11.5px]"
            >
              <Plus size={12} /> New
            </button>
          </>
        }
      >
        {/* Inline New Mod Box */}
        {newModPrompt && (
          <form onSubmit={handleCreateSubmit} className="mb-2.5 flex gap-1.5 shrink-0">
            <input
              type="text"
              autoFocus
              value={newModName}
              onChange={(e) => setNewModName(e.target.value)}
              placeholder="New mod name…"
              className="flex-1 px-2.5 py-1 rounded text-xs outline-none"
              style={{
                background: "var(--surface)",
                border: "1px solid var(--gold-solid)",
                color: "var(--text)",
              }}
            />
            <button type="submit" className="slab-btn primary !py-1 !px-2.5 !text-xs">
              Create
            </button>
          </form>
        )}

        {/* 7s InstallCountdown Strip */}
        {countdownEndsAt && secondsLeft > 0 && (
          <div
            className="mb-2.5 px-2.5 py-1.5 rounded text-xs flex items-center justify-between gap-2 shrink-0"
            style={{
              background: "color-mix(in srgb, var(--surface) 82%, var(--warn) 18%)",
              border: "1px solid var(--warn)",
              color: "var(--text)",
            }}
          >
            <span className="truncate">
              Installing in <strong>{secondsLeft}s</strong> ({countdownSwitches} switch
              {countdownSwitches === 1 ? "" : "es"})…
            </span>
            <div className="flex items-center gap-2 shrink-0">
              <button
                type="button"
                onClick={() => {
                  clearCountdown();
                  onInstallNow();
                }}
                className="font-bold underline cursor-pointer"
                style={{ color: "var(--gold)" }}
              >
                Install now
              </button>
              <button
                type="button"
                onClick={clearCountdown}
                className="underline cursor-pointer"
                style={{ color: "var(--muted)" }}
              >
                Cancel
              </button>
            </div>
          </div>
        )}

        {/* Search box */}
        <div
          className="mb-2.5 px-2.5 py-1.5 rounded text-xs flex items-center gap-2 shrink-0"
          style={{
            background: "var(--surface)",
            border: "1px solid var(--border)",
            color: "var(--muted)",
          }}
        >
          <Search size={13} />
          <input
            type="text"
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
            placeholder="Find a mod…"
            className="bg-transparent outline-none flex-1 text-xs"
            style={{ color: "var(--text)" }}
          />
        </div>

        {/* Two-column ModTile grid */}
        {mods.length === 0 ? (
          <div className="flex-1 flex flex-col items-center justify-center text-center p-4 gap-3">
            <p className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
              No mods yet. Create one, import a downloaded archive, or drag a mod folder / .zip onto
              this window.
            </p>
            <div className="flex gap-2">
              <button type="button" onClick={handleImportClick} className="slab-btn primary">
                Import mod…
              </button>
              <button
                type="button"
                onClick={() => useStudioStore.getState().setActiveTab("Characters")}
                className="slab-btn"
              >
                Browse Characters
              </button>
            </div>
          </div>
        ) : (
          <div className="flex-1 min-h-0 grid grid-cols-2 gap-2.5 overflow-y-auto pr-0.5">
            <div className="space-y-2">
              <div className="text-[11.5px] font-bold tracking-wide" style={{ color: "var(--gold)" }}>
                Your mods · {ownMods.length}
              </div>
              {ownMods.length === 0 ? (
                <div className="text-[11px] leading-snug" style={{ color: "var(--muted)" }}>
                  Your own mods load above imported ones.
                </div>
              ) : (
                ownMods.map((m, idx) => renderTile(m, ownMods, idx))
              )}
            </div>

            <div className="space-y-2">
              <div className="text-[11.5px] font-bold tracking-wide" style={{ color: "var(--gold)" }}>
                Imported · {importedMods.length}
              </div>
              {importedMods.length === 0 ? (
                <div className="text-[11px] leading-snug" style={{ color: "var(--muted)" }}>
                  Downloaded mods appear here.
                </div>
              ) : (
                importedMods.map((m, idx) => renderTile(m, importedMods, idx))
              )}
            </div>
          </div>
        )}
      </SidePanel>

      {/* CENTER: 3D Preview Stage */}
      <PreviewFrame
        title={selectedMod?.name ?? "No mod selected"}
        description={previewDesc}
        badge={
          meta
            ? `${meta.stats.triangles.toLocaleString()} tris · ${meta.stats.bones} bones · WebGL2`
            : activeModelPath
              ? activeModelPath.split("/").pop()
              : undefined
        }
        glbBuffer={glbBuffer ?? null}
        loading={glbLoading}
        error={glbError instanceof Error ? glbError.message : null}
        emptyLabel={
          selectedMod
            ? "This mod does not contain a previewable 3D model (.bfres). Browse Characters to preview vanilla & load-order models."
            : "Pick a mod on the left to inspect its files and 3D models."
        }
        hiddenMeshes={hiddenMeshes}
        topSlot={
          selectedMod && selectedMod.modelChoices.length > 1 ? (
            <select
              value={activeModelPath ?? ""}
              onChange={(e) => setPickedModelPath(e.target.value)}
              className="text-xs px-2.5 py-1 rounded outline-none"
              style={{
                background: "var(--surface)",
                border: "1px solid var(--border)",
                color: "var(--text)",
              }}
            >
              {selectedMod.modelChoices.map((c) => (
                <option key={c.romfsPath} value={c.romfsPath}>
                  {c.name} ({c.romfsPath})
                </option>
              ))}
            </select>
          ) : null
        }
      />

      {/* RIGHT: Mod Details + Parts */}
      <SidePanel
        title="Details"
        className="w-[285px] shrink-0"
        headerRight={
          selectedMod && (
            <span
              className="text-[11px] font-semibold px-2 py-0.5 rounded"
              style={{
                background: selectedMod.enabled ? "var(--accent)" : "var(--surface-alt)",
                color: selectedMod.enabled ? "var(--on-accent)" : "var(--muted)",
              }}
            >
              {selectedMod.enabled ? "Enabled" : "Disabled"}
            </span>
          )
        }
      >
        {!selectedMod ? (
          <div className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
            Select a mod tile to view its files, load-order clashes, actions, and visible 3D parts.
          </div>
        ) : (
          <div className="space-y-3 text-xs overflow-y-auto pr-0.5 flex-1">
            {/* Status card */}
            <div
              className="p-2.5 rounded space-y-1"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Status
              </div>
              <div>
                Load order #{selectedMod.order + 1} (
                {selectedMod.isImported ? "Imported" : "Your mods"})
              </div>
              <div style={{ color: "var(--muted)" }}>
                {selectedMod.fileCount} files · {selectedMod.modelChoices.length} previewable models
              </div>
              {selectedMod.clashes.length > 0 ? (
                <div className="mt-1.5 space-y-1">
                  {selectedMod.clashes.slice(0, 3).map((c, idx) => (
                    <div
                      key={idx}
                      className="px-2 py-1 rounded text-[11px]"
                      style={{
                        background: "rgba(255,190,90,0.12)",
                        border: "1px solid var(--warn)",
                        color: "var(--warn)",
                      }}
                    >
                      ⚠ {c.what} ({c.outcome}
                      {c.winner ? ` · winner: ${c.winner}` : ""})
                    </div>
                  ))}
                </div>
              ) : (
                <div className="pt-1 text-[11px]" style={{ color: "var(--good)" }}>
                  ✓ No file clashes detected
                </div>
              )}
            </div>

            {/* Actions */}
            <div className="space-y-1.5">
              <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Actions
              </div>
              <div className="grid grid-cols-2 gap-1.5">
                <button type="button" onClick={onInstallNow} className="slab-btn primary">
                  Install now
                </button>
                <button
                  type="button"
                  onClick={() => void revealInFileManager(selectedMod.folder)}
                  className="slab-btn"
                >
                  <FolderOpen size={12} /> Finder
                </button>
                <button
                  type="button"
                  onClick={() => onToggleMod(selectedMod)}
                  className="slab-btn"
                >
                  {selectedMod.enabled ? "Turn off" : "Turn on"}
                </button>
                <button
                  type="button"
                  onClick={() => onDeleteMod(selectedMod)}
                  className="slab-btn danger"
                >
                  <Trash2 size={12} /> Delete
                </button>
                <button
                  type="button"
                  disabled={checkingMod}
                  onClick={() => void handleCheckMod(selectedMod)}
                  className="slab-btn"
                >
                  <ShieldCheck size={12} /> {checkingMod ? "Checking…" : "Check Mod"}
                </button>
                <button
                  type="button"
                  disabled={zippingMod}
                  onClick={() => void handleExportZip(selectedMod)}
                  className="slab-btn"
                >
                  <Archive size={12} /> {zippingMod ? "Zipping…" : "Export .zip"}
                </button>
              </div>
              <button
                type="button"
                onClick={() => onOpenExportPlayable(selectedMod)}
                className="slab-btn primary w-full !py-1.5 !text-[11px]"
              >
                <Package size={12} /> Export Playable Mod…
              </button>
              <button
                type="button"
                onClick={() => onOpenImport({ targetRomfsPath: activeModelPath ?? undefined })}
                className="slab-btn w-full !py-1.5 !text-[11px]"
              >
                <Upload size={12} /> Import custom 3D model…
              </button>
            </div>

            {/* Mod Health Check Findings */}
            {checkResult && (
              <div
                className="p-2.5 rounded space-y-1.5"
                style={{
                  background: "var(--surface)",
                  border: `1px solid ${
                    checkResult.summary.problems > 0
                      ? "var(--bad)"
                      : checkResult.summary.warnings > 0
                        ? "var(--warn)"
                        : "var(--good)"
                  }`,
                }}
              >
                <div className="flex items-center justify-between text-[11px] font-bold">
                  <span
                    className="inline-flex items-center gap-1"
                    style={{
                      color:
                        checkResult.summary.problems > 0
                          ? "var(--bad)"
                          : checkResult.summary.warnings > 0
                            ? "var(--warn)"
                            : "var(--good)",
                    }}
                  >
                    {checkResult.summary.problems > 0 || checkResult.summary.warnings > 0 ? (
                      <AlertTriangle size={12} />
                    ) : (
                      <CheckCircle2 size={12} />
                    )}
                    Health Check
                  </span>
                  <span className="font-mono text-[10px]" style={{ color: "var(--muted)" }}>
                    {checkResult.summary.problems}P · {checkResult.summary.warnings}W ·{" "}
                    {checkResult.summary.infos}I
                  </span>
                </div>
                {checkResult.findings.length === 0 ? (
                  <div className="text-[11px]" style={{ color: "var(--good)" }}>
                    ✓ No crashes, RESTBL issues, or ZsDic problems found.
                  </div>
                ) : (
                  <div className="max-h-[160px] overflow-y-auto space-y-1 pr-0.5">
                    {checkResult.findings.map((f, idx) => (
                      <div
                        key={idx}
                        className="p-1.5 rounded text-[10.5px] space-y-0.5"
                        style={{
                          background: "var(--panel)",
                          borderLeft: `2.5px solid ${
                            f.level === "Problem"
                              ? "var(--bad)"
                              : f.level === "Warning"
                                ? "var(--warn)"
                                : "var(--accent)"
                          }`,
                        }}
                      >
                        <div className="font-semibold">{f.text}</div>
                        {f.file && (
                          <div className="font-mono text-[9.5px] truncate" style={{ color: "var(--muted)" }}>
                            {f.file}
                          </div>
                        )}
                        {f.fix && (
                          <div className="text-[10px]" style={{ color: "var(--gold)" }}>
                            Fix: {f.fix}
                          </div>
                        )}
                      </div>
                    ))}
                  </div>
                )}
              </div>
            )}

            {/* Visible Parts (from PreviewModelMeta.partGroups) */}
            {meta && meta.partGroups.length > 0 && (
              <div
                className="p-2.5 rounded space-y-1.5"
                style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Visible Parts ({meta.partGroups.length})
                </div>
                <div className="max-h-[210px] overflow-y-auto space-y-1 pr-1">
                  {meta.partGroups.map((g) => {
                    const checked = !hiddenParts.has(g.part);
                    return (
                      <label
                        key={g.part}
                        className="flex items-center justify-between gap-2 py-0.5 cursor-pointer text-[11.5px]"
                      >
                        <span className="truncate">{g.part}</span>
                        <input
                          type="checkbox"
                          checked={checked}
                          onChange={() =>
                            setHiddenParts((prev) => {
                              const next = new Set(prev);
                              if (next.has(g.part)) next.delete(g.part);
                              else next.add(g.part);
                              return next;
                            })
                          }
                          className="accent-[#10a5a0] cursor-pointer"
                        />
                      </label>
                    );
                  })}
                </div>
              </div>
            )}
          </div>
        )}
      </SidePanel>
    </div>
  );
}
