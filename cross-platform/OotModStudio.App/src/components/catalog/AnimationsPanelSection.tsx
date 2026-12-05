import { useMemo, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Download, Film, Pause, Play, Repeat, Search, Square, Upload } from "lucide-react";
import type { SidecarApi } from "../../lib/api";
import { pickFileDialog, pickFolderDialog } from "../../lib/native";
import type { AnimationClipDto, ModDto } from "../../lib/types";
import type { AnimationPlaybackControl } from "../preview/ModelViewport3D";
import { useStudioStore } from "../../store/studioStore";

export interface SelectedAnimationClip {
  setPath: string;
  setName: string;
  cutscene: boolean;
  clip: AnimationClipDto;
}

interface AnimationsPanelSectionProps {
  api: SidecarApi;
  romfsPath: string;
  actorOrModel: string;
  scope: "loadorder" | "game";
  workingMod: ModDto | null;
  selectedClip: SelectedAnimationClip | null;
  onSelectClip: (clip: SelectedAnimationClip | null) => void;
}

export function AnimationsPanelSection({
  api,
  romfsPath,
  actorOrModel,
  scope,
  workingMod,
  selectedClip,
  onSelectClip,
}: AnimationsPanelSectionProps) {
  const pushToast = useStudioStore((s) => s.pushToast);

  const [filter, setFilter] = useState("");
  const [showCutscenes, setShowCutscenes] = useState(true);
  const [importOpen, setImportOpen] = useState(false);
  const [importSource, setImportSource] = useState("");
  const [importName, setImportName] = useState("");
  const [importReplace, setImportReplace] = useState(true);
  const [importLoop, setImportLoop] = useState(true);
  const [importInPlace, setImportInPlace] = useState(false);
  const [importMatchRest, setImportMatchRest] = useState(true);
  const [busy, setBusy] = useState(false);

  const { data: animRes, isLoading, error } = useQuery({
    queryKey: ["preview-animations", scope, romfsPath],
    enabled: Boolean(romfsPath),
    staleTime: 120_000,
    queryFn: ({ signal }) => api.getAnimations({ path: romfsPath, scope, signal }),
  });

  const filteredSets = useMemo(() => {
    const sets = animRes?.sets ?? [];
    const q = filter.trim().toLowerCase();
    return sets
      .filter((s) => showCutscenes || !s.cutscene)
      .map((s) => ({
        ...s,
        clips: q
          ? s.clips.filter(
              (c) => c.name.toLowerCase().includes(q) || s.name.toLowerCase().includes(q),
            )
          : s.clips,
      }))
      .filter((s) => s.clips.length > 0);
  }, [animRes, filter, showCutscenes]);

  const totalClips = useMemo(
    () => (animRes?.sets ?? []).reduce((sum, s) => sum + s.clips.length, 0),
    [animRes],
  );

  const handleExport = async (format: "glb" | "game") => {
    if (!selectedClip) {
      pushToast({ tone: "warn", text: "Pick an animation clip first to export." });
      return;
    }
    const folder = await pickFolderDialog(`Export animation as ${format.toUpperCase()} to folder`);
    if (!folder) return;
    setBusy(true);
    try {
      await api.exportAnimations({
        actorOrModel,
        mod: workingMod?.id,
        clips: [
          {
            setPath: selectedClip.setPath,
            clip: selectedClip.clip.name,
            cutscene: selectedClip.cutscene,
          },
        ],
        folder,
        format,
        withModel: format === "glb",
      });
      pushToast({ tone: "info", text: `Exporting ${selectedClip.clip.name} (${format.toUpperCase()})…` });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Export failed" });
    } finally {
      setBusy(false);
    }
  };

  const handlePickImportFile = async () => {
    const picked = await pickFileDialog({
      title: "Choose animation file (.glb, .gltf, .fbx, .dae, .bfres)",
      filters: [{ name: "Animation Files", extensions: ["glb", "gltf", "fbx", "dae", "bfres"] }],
    });
    if (picked) {
      setImportSource(picked);
      setImportOpen(true);
    }
  };

  const handleSubmitImport = async () => {
    if (!workingMod) {
      pushToast({ tone: "warn", text: "Select a working mod in the top bar first." });
      return;
    }
    const targetArchive = selectedClip?.setPath ?? animRes?.sets?.[0]?.setPath;
    if (!importSource || !targetArchive) {
      pushToast({ tone: "warn", text: "Need both a source file and a target animation archive." });
      return;
    }
    setBusy(true);
    try {
      await api.importAnimation({
        source: importSource,
        targetModel: romfsPath,
        targetArchive,
        mod: workingMod.id,
        name: importReplace ? undefined : importName.trim() || undefined,
        replace: importReplace ? selectedClip?.clip.name : undefined,
        loop: importLoop,
        inPlace: importInPlace,
        matchRestPose: importMatchRest,
      });
      pushToast({ tone: "info", text: `Importing animation into "${workingMod.name}"…` });
      setImportOpen(false);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Animation import failed" });
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex-1 min-h-0 flex flex-col gap-2 text-xs">
      {/* Search + Cutscenes Toggle */}
      <div className="space-y-1.5 shrink-0">
        <div className="flex items-center justify-between text-[11px]">
          <span className="font-bold" style={{ color: "var(--gold)" }}>
            Clips ({totalClips})
          </span>
          <label className="inline-flex items-center gap-1 text-[10.5px] cursor-pointer" style={{ color: "var(--muted)" }}>
            <input
              type="checkbox"
              checked={showCutscenes}
              onChange={(e) => setShowCutscenes(e.target.checked)}
              className="accent-[#10a5a0] cursor-pointer"
            />
            Cutscenes
          </label>
        </div>
        <div
          className="px-2 py-1 rounded flex items-center gap-1.5"
          style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
        >
          <Search size={12} />
          <input
            type="text"
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
            placeholder="Filter animations (wait, run, attack…)"
            className="bg-transparent outline-none flex-1 text-[11.5px]"
            style={{ color: "var(--text)" }}
          />
        </div>
      </div>

      {/* Grouped Clip List */}
      <div
        className="flex-1 min-h-0 overflow-y-auto rounded p-1 space-y-2"
        style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
      >
        {isLoading ? (
          <div className="p-2 text-[11px]" style={{ color: "var(--muted)" }}>
            Loading animation sets…
          </div>
        ) : error ? (
          <div className="p-2 text-[11px]" style={{ color: "var(--bad)" }}>
            {error instanceof Error ? error.message : "Failed to load animations"}
          </div>
        ) : filteredSets.length === 0 ? (
          <div className="p-2 text-[11px]" style={{ color: "var(--muted)" }}>
            {totalClips === 0
              ? "No animation clips indexed for this model."
              : "No clips match the current filter."}
          </div>
        ) : (
          filteredSets.map((set) => (
            <div key={set.setPath} className="space-y-0.5">
              <div className="px-1.5 py-0.5 flex items-center justify-between gap-1 text-[10.5px] font-bold" style={{ color: "var(--gold)" }}>
                <span className="truncate">{set.name}</span>
                <span className="shrink-0 text-[9.5px] font-normal" style={{ color: "var(--muted)" }}>
                  {set.cutscene ? "Cutscene · " : ""}
                  {set.clips.length}
                </span>
              </div>
              {set.clips.map((clip) => {
                const active =
                  selectedClip?.setPath === set.setPath && selectedClip?.clip.name === clip.name;
                return (
                  <button
                    key={`${set.setPath}::${clip.name}`}
                    type="button"
                    onClick={() =>
                      onSelectClip(
                        active
                          ? null
                          : { setPath: set.setPath, setName: set.name, cutscene: set.cutscene, clip },
                      )
                    }
                    className="w-full text-left px-2 py-1 rounded cursor-pointer flex items-center justify-between gap-2 transition"
                    style={{
                      background: active ? "var(--surface-alt)" : "transparent",
                      borderLeft: active ? "2.5px solid var(--accent)" : "2.5px solid transparent",
                    }}
                  >
                    <span
                      className="text-[11.5px] truncate"
                      style={{ color: active ? "var(--gold)" : "var(--text)", fontWeight: active ? 700 : 400 }}
                    >
                      {clip.name}
                    </span>
                    <span className="text-[10px] font-mono shrink-0" style={{ color: "var(--muted)" }}>
                      {clip.frameCount}f{clip.loop ? " ↻" : ""}
                    </span>
                  </button>
                );
              })}
            </div>
          ))
        )}
      </div>

      {/* Inline Animation Import Drawer */}
      {importOpen && (
        <div
          className="p-2 rounded space-y-1.5 shrink-0"
          style={{ background: "var(--surface)", border: "1px solid var(--gold-solid)" }}
        >
          <div className="flex items-center justify-between text-[11px] font-bold" style={{ color: "var(--gold)" }}>
            <span>Import Animation</span>
            <button type="button" onClick={() => setImportOpen(false)} className="text-[10px] underline cursor-pointer" style={{ color: "var(--muted)" }}>
              Close
            </button>
          </div>
          <div className="text-[10.5px] truncate font-mono" style={{ color: "var(--muted)" }} title={importSource}>
            {importSource.split(/[/\\]/).pop()}
          </div>
          <label className="flex items-center gap-1.5 text-[11px] cursor-pointer">
            <input
              type="checkbox"
              checked={importReplace}
              onChange={(e) => setImportReplace(e.target.checked)}
              className="accent-[#10a5a0]"
            />
            Replace selected clip ({selectedClip?.clip.name ?? "none"})
          </label>
          {!importReplace && (
            <input
              type="text"
              value={importName}
              onChange={(e) => setImportName(e.target.value)}
              placeholder="New clip name…"
              className="w-full px-2 py-1 rounded text-[11px] outline-none"
              style={{ background: "var(--panel)", border: "1px solid var(--border)", color: "var(--text)" }}
            />
          )}
          <div className="flex flex-wrap gap-2 text-[10.5px]">
            <label className="flex items-center gap-1 cursor-pointer">
              <input type="checkbox" checked={importLoop} onChange={(e) => setImportLoop(e.target.checked)} className="accent-[#10a5a0]" />
              Loop
            </label>
            <label className="flex items-center gap-1 cursor-pointer">
              <input type="checkbox" checked={importInPlace} onChange={(e) => setImportInPlace(e.target.checked)} className="accent-[#10a5a0]" />
              In-place
            </label>
            <label className="flex items-center gap-1 cursor-pointer">
              <input type="checkbox" checked={importMatchRest} onChange={(e) => setImportMatchRest(e.target.checked)} className="accent-[#10a5a0]" />
              Match rest
            </label>
          </div>
          <button
            type="button"
            disabled={busy || !workingMod}
            onClick={() => void handleSubmitImport()}
            className="slab-btn primary !py-1 !text-[11px] w-full"
          >
            {workingMod ? "Import into working mod" : "Pick a working mod first"}
          </button>
        </div>
      )}

      {/* Export & Import Actions */}
      <div className="grid grid-cols-3 gap-1 shrink-0">
        <button
          type="button"
          disabled={!selectedClip || busy}
          onClick={() => void handleExport("glb")}
          className="slab-btn !py-1 !px-1.5 !text-[10.5px] disabled:opacity-45"
          title="Export selected animation + model as GLB"
        >
          <Download size={11} /> GLB
        </button>
        <button
          type="button"
          disabled={!selectedClip || busy}
          onClick={() => void handleExport("game")}
          className="slab-btn !py-1 !px-1.5 !text-[10.5px] disabled:opacity-45"
          title="Export game BFRES animation archive"
        >
          <Film size={11} /> BFRES
        </button>
        <button
          type="button"
          disabled={busy}
          onClick={() => void handlePickImportFile()}
          className="slab-btn !py-1 !px-1.5 !text-[10.5px]"
          title="Import custom animation clip into working mod"
        >
          <Upload size={11} /> Import
        </button>
      </div>
    </div>
  );
}

interface AnimationPlaybackBarProps {
  clipName: string;
  loading?: boolean;
  control: AnimationPlaybackControl;
  currentFrame: number;
  totalFrames: number;
  onChangeControl: (patch: Partial<AnimationPlaybackControl>) => void;
  onSeekFrame: (frame: number) => void;
  onStop: () => void;
}

const SPEEDS = [0.25, 0.5, 1, 2];

export function AnimationPlaybackBar({
  clipName,
  loading,
  control,
  currentFrame,
  totalFrames,
  onChangeControl,
  onSeekFrame,
  onStop,
}: AnimationPlaybackBarProps) {
  const maxF = Math.max(1, totalFrames);
  return (
    <div
      className="w-full max-w-[660px] px-3 py-1.5 rounded flex items-center gap-2 text-[11px]"
      style={{
        background: "var(--surface)",
        border: "1px solid var(--gold-solid)",
        boxShadow: "0 4px 12px rgba(0,0,0,0.28)",
      }}
    >
      <button
        type="button"
        onClick={() => onChangeControl({ playing: !control.playing })}
        className="w-6 h-6 rounded flex items-center justify-center cursor-pointer shrink-0"
        style={{ background: "var(--accent)", color: "var(--on-accent)" }}
        title={control.playing ? "Pause" : "Play"}
      >
        {control.playing ? <Pause size={12} /> : <Play size={12} />}
      </button>

      <button
        type="button"
        onClick={onStop}
        className="w-6 h-6 rounded flex items-center justify-center cursor-pointer shrink-0"
        style={{ background: "var(--surface-alt)", color: "var(--muted)", border: "1px solid var(--border)" }}
        title="Stop & return to rest pose"
      >
        <Square size={10} />
      </button>

      <span className="font-bold truncate max-w-[130px] shrink-0" style={{ color: "var(--gold)" }} title={clipName}>
        {loading ? "Loading…" : clipName}
      </span>

      <input
        type="range"
        min={0}
        max={maxF}
        step={1}
        value={Math.min(currentFrame, maxF)}
        onChange={(e) => onSeekFrame(Number(e.target.value))}
        className="flex-1 accent-[#10a5a0] cursor-pointer h-1.5"
      />

      <span className="font-mono text-[10.5px] shrink-0 w-[60px] text-right" style={{ color: "var(--muted)" }}>
        {Math.min(currentFrame, maxF)}/{maxF}
      </span>

      <div className="flex items-center gap-0.5 shrink-0">
        {SPEEDS.map((sp) => (
          <button
            key={sp}
            type="button"
            onClick={() => onChangeControl({ speed: sp })}
            className="px-1.5 py-0.5 rounded text-[10px] cursor-pointer font-mono"
            style={{
              background: control.speed === sp ? "var(--accent)" : "transparent",
              color: control.speed === sp ? "var(--on-accent)" : "var(--muted)",
            }}
          >
            {sp}×
          </button>
        ))}
      </div>

      <button
        type="button"
        onClick={() => onChangeControl({ loop: !control.loop })}
        className="w-6 h-6 rounded flex items-center justify-center cursor-pointer shrink-0"
        style={{
          background: control.loop ? "var(--surface-alt)" : "transparent",
          color: control.loop ? "var(--gold)" : "var(--muted)",
          border: `1px solid ${control.loop ? "var(--gold-solid)" : "var(--border)"}`,
        }}
        title={control.loop ? "Looping on" : "Looping off"}
      >
        <Repeat size={11} />
      </button>
    </div>
  );
}
