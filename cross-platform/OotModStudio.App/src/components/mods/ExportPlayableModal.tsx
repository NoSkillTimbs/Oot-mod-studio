import { useEffect, useState } from "react";
import { AlertTriangle, CheckCircle2, FolderOpen, Package, X } from "lucide-react";
import type { SidecarApi } from "../../lib/api";
import { pickFolderDialog, revealInFileManager } from "../../lib/native";
import type { ModDto } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

interface ExportPlayableModalProps {
  open: boolean;
  api: SidecarApi;
  mods: ModDto[];
  initialMod?: ModDto | null;
  onClose: () => void;
}

interface ExportResultCard {
  ok?: boolean;
  name?: string;
  layout?: string;
  modFolder?: string | null;
  zipPath?: string | null;
  fileCount?: number;
  bytesText?: string;
  summary?: string;
  checks?: string[];
  notes?: string[];
  warnings?: string[];
  problems?: string[];
}

export function ExportPlayableModal({
  open,
  api,
  mods,
  initialMod,
  onClose,
}: ExportPlayableModalProps) {
  const activeJobs = useStudioStore((s) => s.activeJobs);
  const completedJobs = useStudioStore((s) => s.completedJobs);
  const pushToast = useStudioStore((s) => s.pushToast);

  const [sourceMode, setSourceMode] = useState<"mod" | "actor">("mod");
  const [modId, setModId] = useState("");
  const [actor, setActor] = useState("");
  const [playerKind, setPlayerKind] = useState<"Adult" | "Child">("Adult");
  const [name, setName] = useState("");
  const [author, setAuthor] = useState("");
  const [modVersion, setModVersion] = useState("1.0");
  const [layout, setLayout] = useState<"zip" | "eden" | "ryujinx">("zip");
  const [destination, setDestination] = useState("");
  const [includeCharacterSwaps, setIncludeCharacterSwaps] = useState(true);
  const [includeOtherFiles, setIncludeOtherFiles] = useState(false);
  const [verify, setVerify] = useState(true);
  const [jobId, setJobId] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  useEffect(() => {
    if (!open) return;
    const picked = initialMod ?? mods[0] ?? null;
    setModId(picked?.id ?? "");
    setName(picked ? picked.name : "");
    setAuthor(picked?.author ?? "");
    setModVersion(picked?.version || "1.0");
    setSourceMode(mods.length > 0 ? "mod" : "actor");
    setJobId(null);
  }, [open, initialMod, mods]);

  if (!open) return null;

  const runningJob = jobId ? activeJobs[jobId] ?? null : null;
  const finishedJob = jobId ? completedJobs[jobId] ?? null : null;
  const resultCard = (finishedJob?.resultCard as ExportResultCard | undefined) ?? null;

  const handleBrowseDest = async () => {
    const folder = await pickFolderDialog("Choose export destination folder");
    if (folder) setDestination(folder);
  };

  const handleExport = async () => {
    if (sourceMode === "mod" && !modId) {
      pushToast({ tone: "warn", text: "Select a mod to export." });
      return;
    }
    if (sourceMode === "actor" && !actor.trim()) {
      pushToast({ tone: "warn", text: "Enter a character actor name to export." });
      return;
    }
    setSubmitting(true);
    setJobId(null);
    try {
      const res = await api.exportPlayableMod({
        mod: sourceMode === "mod" ? modId : undefined,
        actor: sourceMode === "actor" ? actor.trim() : undefined,
        playerKind,
        name: name.trim() || undefined,
        author: author.trim() || undefined,
        modVersion: modVersion.trim() || undefined,
        layout,
        destination: destination.trim() || undefined,
        includeCharacterSwaps,
        includeOtherFiles,
        verify,
      });
      setJobId(res.jobId);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Export failed" });
    } finally {
      setSubmitting(false);
    }
  };

  const outPath = resultCard?.zipPath || resultCard?.modFolder || null;

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4"
      style={{ background: "rgba(6, 5, 4, 0.72)", backdropFilter: "blur(6px)" }}
      onClick={(e) => {
        if (e.target === e.currentTarget && !runningJob) onClose();
      }}
    >
      <div
        className="w-full max-w-[650px] max-h-[86vh] flex flex-col rounded-lg overflow-hidden shadow-2xl"
        style={{
          background: "var(--back)",
          border: "1.5px solid var(--gold-solid)",
          color: "var(--text)",
        }}
      >
        {/* Header */}
        <div
          className="px-4 py-2.5 flex items-center justify-between border-b shrink-0"
          style={{ background: "var(--surface)", borderColor: "var(--border)" }}
        >
          <div className="flex items-center gap-2">
            <Package size={16} style={{ color: "var(--gold)" }} />
            <h2 className="text-sm font-bold" style={{ color: "var(--gold)" }}>
              Export as Playable Mod
            </h2>
          </div>
          <button
            type="button"
            disabled={Boolean(runningJob)}
            onClick={onClose}
            className="p-1 rounded cursor-pointer disabled:opacity-40"
            style={{ color: "var(--muted)" }}
          >
            <X size={16} />
          </button>
        </div>

        {/* Body */}
        <div className="flex-1 min-h-0 overflow-y-auto p-4 space-y-3 text-xs">
          <p className="text-[11.5px] leading-relaxed" style={{ color: "var(--muted)" }}>
            Packages a standalone playable character mod with its own RESTBL for sharing as a `.zip`
            or dropping directly into Ryujinx / Eden / yuzu.
          </p>

          {/* Source Mode Switch */}
          <div
            className="grid grid-cols-2 p-0.5 rounded text-xs"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            <button
              type="button"
              onClick={() => setSourceMode("mod")}
              className="py-1.5 rounded cursor-pointer font-semibold"
              style={{
                background: sourceMode === "mod" ? "var(--accent)" : "transparent",
                color: sourceMode === "mod" ? "var(--on-accent)" : "var(--muted)",
              }}
            >
              From a library mod
            </button>
            <button
              type="button"
              onClick={() => setSourceMode("actor")}
              className="py-1.5 rounded cursor-pointer font-semibold"
              style={{
                background: sourceMode === "actor" ? "var(--accent)" : "transparent",
                color: sourceMode === "actor" ? "var(--on-accent)" : "var(--muted)",
              }}
            >
              Build fresh character swap
            </button>
          </div>

          {sourceMode === "mod" ? (
            <div className="space-y-1">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Source Mod
              </label>
              <select
                value={modId}
                onChange={(e) => {
                  setModId(e.target.value);
                  const found = mods.find((m) => m.id === e.target.value);
                  if (found) setName(found.name);
                }}
                className="w-full px-2.5 py-1.5 rounded text-xs outline-none"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
              >
                {mods.map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.name} ({m.fileCount} files)
                  </option>
                ))}
              </select>
            </div>
          ) : (
            <div className="grid grid-cols-[1fr_140px] gap-2">
              <div className="space-y-1">
                <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Actor ID
                </label>
                <input
                  type="text"
                  value={actor}
                  onChange={(e) => setActor(e.target.value)}
                  placeholder="e.g. Npc_Hylia_Zelda_Adult"
                  className="w-full px-2.5 py-1.5 rounded text-xs outline-none font-mono"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
                />
              </div>
              <div className="space-y-1">
                <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Replaces
                </label>
                <select
                  value={playerKind}
                  onChange={(e) => setPlayerKind(e.target.value as "Adult" | "Child")}
                  className="w-full px-2.5 py-1.5 rounded text-xs outline-none"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
                >
                  <option value="Adult">Adult Link</option>
                  <option value="Child">Young Link</option>
                </select>
              </div>
            </div>
          )}

          {/* Metadata Row */}
          <div className="grid grid-cols-3 gap-2">
            <div className="space-y-1 col-span-3 sm:col-span-1">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Mod Name
              </label>
              <input
                type="text"
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="Playable Zelda"
                className="w-full px-2.5 py-1.5 rounded text-xs outline-none"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
              />
            </div>
            <div className="space-y-1">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Author
              </label>
              <input
                type="text"
                value={author}
                onChange={(e) => setAuthor(e.target.value)}
                placeholder="Optional"
                className="w-full px-2.5 py-1.5 rounded text-xs outline-none"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
              />
            </div>
            <div className="space-y-1">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Version
              </label>
              <input
                type="text"
                value={modVersion}
                onChange={(e) => setModVersion(e.target.value)}
                className="w-full px-2.5 py-1.5 rounded text-xs outline-none font-mono"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
              />
            </div>
          </div>

          {/* Layout Selector */}
          <div className="space-y-1">
            <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
              Output Layout
            </label>
            <div className="grid grid-cols-3 gap-2">
              {(
                [
                  ["zip", "Shareable .zip", "<Name>/romfs archive"],
                  ["ryujinx", "Ryujinx Folder", "mods/contents/<TID>/…"],
                  ["eden", "Eden / yuzu Folder", "load/<TID>/<Name>/romfs"],
                ] as const
              ).map(([id, title, sub]) => {
                const active = layout === id;
                return (
                  <button
                    key={id}
                    type="button"
                    onClick={() => setLayout(id)}
                    className="p-2 rounded text-left cursor-pointer transition"
                    style={{
                      background: active ? "var(--surface-alt)" : "var(--surface)",
                      border: `1px solid ${active ? "var(--gold-solid)" : "var(--border)"}`,
                    }}
                  >
                    <div className="font-bold text-[11.5px]" style={{ color: active ? "var(--gold)" : "var(--text)" }}>
                      {title}
                    </div>
                    <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                      {sub}
                    </div>
                  </button>
                );
              })}
            </div>
          </div>

          {/* Destination Folder */}
          <div className="space-y-1">
            <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
              Destination Folder (optional — defaults to Studio exports)
            </label>
            <div className="flex gap-1.5">
              <input
                type="text"
                value={destination}
                onChange={(e) => setDestination(e.target.value)}
                placeholder="Default export folder"
                className="flex-1 px-2.5 py-1.5 rounded text-xs outline-none font-mono"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
              />
              <button
                type="button"
                onClick={() => void handleBrowseDest()}
                className="slab-btn !py-1 !px-2.5 !text-xs"
              >
                <FolderOpen size={13} /> Browse…
              </button>
            </div>
          </div>

          {/* Options */}
          <div className="flex flex-wrap gap-4 text-[11.5px] pt-1">
            <label className="flex items-center gap-1.5 cursor-pointer">
              <input
                type="checkbox"
                checked={includeCharacterSwaps}
                onChange={(e) => setIncludeCharacterSwaps(e.target.checked)}
                className="accent-[#10a5a0]"
              />
              Include NPC swaps
            </label>
            <label className="flex items-center gap-1.5 cursor-pointer">
              <input
                type="checkbox"
                checked={includeOtherFiles}
                onChange={(e) => setIncludeOtherFiles(e.target.checked)}
                className="accent-[#10a5a0]"
              />
              Include other mod files
            </label>
            <label className="flex items-center gap-1.5 cursor-pointer">
              <input
                type="checkbox"
                checked={verify}
                onChange={(e) => setVerify(e.target.checked)}
                className="accent-[#10a5a0]"
              />
              Verify export health
            </label>
          </div>

          {/* Running Job Progress */}
          {runningJob && (
            <div
              className="p-3 rounded space-y-2"
              style={{ background: "var(--surface)", border: "1px solid var(--gold-solid)" }}
            >
              <div className="flex items-center justify-between">
                <span className="font-bold" style={{ color: "var(--gold)" }}>
                  {runningJob.title}
                </span>
                <button
                  type="button"
                  onClick={() => void api.cancelJob(runningJob.jobId)}
                  className="slab-btn danger !py-0.5 !px-2 !text-[11px]"
                >
                  Cancel
                </button>
              </div>
              <div className="magic-meter-track w-full">
                {typeof runningJob.fraction === "number" ? (
                  <div
                    className="magic-meter-fill"
                    style={{ width: `${Math.round(runningJob.fraction * 100)}%` }}
                  />
                ) : (
                  <div className="magic-meter-indeterminate" />
                )}
              </div>
              {runningJob.detail && (
                <div className="text-[11px]" style={{ color: "var(--muted)" }}>
                  {runningJob.detail}
                </div>
              )}
            </div>
          )}

          {/* Result Card */}
          {finishedJob && (
            <div
              className="p-3 rounded space-y-1.5"
              style={{
                background: "var(--surface)",
                border: `1px solid ${finishedJob.outcome === "done" ? "var(--good)" : "var(--bad)"}`,
              }}
            >
              <div
                className="flex items-center justify-between gap-2 font-bold"
                style={{ color: finishedJob.outcome === "done" ? "var(--good)" : "var(--bad)" }}
              >
                <span className="inline-flex items-center gap-1.5">
                  <CheckCircle2 size={14} />
                  {finishedJob.outcome === "done"
                    ? `Exported ${resultCard?.name ?? "playable mod"} (${resultCard?.bytesText ?? ""})`
                    : `Export ${finishedJob.outcome}: ${finishedJob.error ?? ""}`}
                </span>
                {outPath && (
                  <button
                    type="button"
                    onClick={() => void revealInFileManager(outPath)}
                    className="slab-btn !py-0.5 !px-2 !text-[11px]"
                  >
                    <FolderOpen size={11} /> Finder
                  </button>
                )}
              </div>
              {resultCard?.summary && <div className="text-[11.5px]">{resultCard.summary}</div>}
              {(resultCard?.problems ?? []).map((p, i) => (
                <div key={`p-${i}`} className="text-[11px]" style={{ color: "var(--bad)" }}>
                  ✕ {p}
                </div>
              ))}
              {(resultCard?.warnings ?? []).map((w, i) => (
                <div key={`w-${i}`} className="text-[11px] flex items-center gap-1" style={{ color: "var(--warn)" }}>
                  <AlertTriangle size={11} /> {w}
                </div>
              ))}
              {(resultCard?.checks ?? []).slice(0, 4).map((c, i) => (
                <div key={`c-${i}`} className="text-[11px]" style={{ color: "var(--good)" }}>
                  ✓ {c}
                </div>
              ))}
            </div>
          )}
        </div>

        {/* Footer */}
        <div
          className="px-4 py-2.5 flex items-center justify-end gap-2 border-t shrink-0"
          style={{ background: "var(--surface)", borderColor: "var(--border)" }}
        >
          <button
            type="button"
            disabled={Boolean(runningJob)}
            onClick={onClose}
            className="slab-btn !py-1.5 !px-3 !text-xs"
          >
            Close
          </button>
          <button
            type="button"
            disabled={submitting || Boolean(runningJob)}
            onClick={() => void handleExport()}
            className="slab-btn primary !py-1.5 !px-3.5 !text-xs disabled:opacity-45"
          >
            <Package size={13} /> {runningJob ? "Exporting…" : "Export Playable"}
          </button>
        </div>
      </div>
    </div>
  );
}
