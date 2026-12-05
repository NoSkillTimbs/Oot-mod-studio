import { useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, CheckCircle2, FileUp, FolderOpen, Hammer, X } from "lucide-react";
import type { SidecarApi } from "../../lib/api";
import { pickFileDialog } from "../../lib/native";
import type {
  ImportBudgetDto,
  ImportInspectResponse,
  ModDto,
} from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

interface ImportModalProps {
  open: boolean;
  api: SidecarApi;
  mods: ModDto[];
  workingMod: ModDto | null;
  initialSourcePath?: string | null;
  initialTargetRomfsPath?: string | null;
  onClose: () => void;
}

interface ResultCardShape {
  title?: string;
  summary?: string;
  issues?: string[];
  warnings?: string[];
  notes?: string[];
}

export function ImportModal({
  open,
  api,
  mods,
  workingMod,
  initialSourcePath,
  initialTargetRomfsPath,
  onClose,
}: ImportModalProps) {
  const queryClient = useQueryClient();
  const activeJobs = useStudioStore((s) => s.activeJobs);
  const completedJobs = useStudioStore((s) => s.completedJobs);
  const pushToast = useStudioStore((s) => s.pushToast);

  const [sourcePath, setSourcePath] = useState("");
  const [targetRomfsPath, setTargetRomfsPath] = useState("");
  const [targetFilter, setTargetFilter] = useState("");
  const [modId, setModId] = useState("");

  // Conversion options
  const [tier, setTier] = useState<string>("");
  const [triangles, setTriangles] = useState<number>(0);
  const [keepHead, setKeepHead] = useState(false);
  const [gameWeights, setGameWeights] = useState(false);
  const [keepColors, setKeepColors] = useState(false);
  const [keepProportions, setKeepProportions] = useState(false);
  const [playAsColours, setPlayAsColours] = useState(false);
  const [cutscenes, setCutscenes] = useState(true);
  const [physics, setPhysics] = useState(true);
  const [sizeMode, setSizeMode] = useState<"hip" | "height" | "oot">("height");
  const [leftOut, setLeftOut] = useState<Set<string>>(new Set());

  const [inspectData, setInspectData] = useState<ImportInspectResponse | null>(null);
  const [budgetData, setBudgetData] = useState<ImportBudgetDto | null>(null);
  const [inspectLoading, setInspectLoading] = useState(false);
  const [inspectError, setInspectError] = useState<string | null>(null);
  const [buildJobId, setBuildJobId] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  // Sync initial props when modal opens
  useEffect(() => {
    if (!open) return;
    setSourcePath(initialSourcePath ?? "");
    setTargetRomfsPath(initialTargetRomfsPath ?? "");
    setModId(workingMod?.id ?? mods[0]?.id ?? "");
    setInspectData(null);
    setBudgetData(null);
    setInspectError(null);
    setBuildJobId(null);
    setLeftOut(new Set());
  }, [open, initialSourcePath, initialTargetRomfsPath, workingMod?.id, mods]);

  // Load catalog targets for dropdown
  const { data: catalogRes } = useQuery({
    queryKey: ["catalog", "import-targets"],
    enabled: open,
    staleTime: 120_000,
    queryFn: () => api.getCatalog({ limit: 800, load: true }),
  });

  const filteredTargets = useMemo(() => {
    const list = catalogRes?.entries ?? [];
    const q = targetFilter.trim().toLowerCase();
    if (!q) return list.slice(0, 120);
    return list
      .filter(
        (e) =>
          e.displayName.toLowerCase().includes(q) ||
          e.romfsPath.toLowerCase().includes(q) ||
          e.category.toLowerCase().includes(q),
      )
      .slice(0, 120);
  }, [catalogRes, targetFilter]);

  // Auto-inspect whenever sourcePath or targetRomfsPath changes
  useEffect(() => {
    if (!open || !sourcePath.trim()) {
      setInspectData(null);
      setBudgetData(null);
      return;
    }
    let cancelled = false;
    setInspectLoading(true);
    setInspectError(null);

    void api
      .inspectImport({
        source: sourcePath.trim(),
        targetRomfsPath: targetRomfsPath.trim() || undefined,
        keepColors,
        keepProportions,
        playAsColours,
        size: sizeMode,
      })
      .then(async (res) => {
        if (cancelled) return;
        setInspectData(res);
        setLeftOut(new Set(res.parts.filter((p) => p.hiddenInFile).map((p) => p.name)));

        let b: ImportBudgetDto | null = res.budget ?? null;
        if (!b && targetRomfsPath.trim()) {
          try {
            b = await api.getImportBudget(targetRomfsPath.trim(), res.triangles);
          } catch {
            // budget endpoint optional if inspect already failed to resolve
          }
        }
        if (cancelled) return;
        setBudgetData(b);
        if (b) {
          setTriangles(b.recommendedTriangles);
          setTier(b.tiers[0]?.name ?? "");
        } else {
          setTriangles(res.triangles);
        }
      })
      .catch((err) => {
        if (cancelled) return;
        setInspectError(err instanceof Error ? err.message : "Could not inspect 3D file");
      })
      .finally(() => {
        if (!cancelled) setInspectLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [open, api, sourcePath, targetRomfsPath, keepColors, keepProportions, playAsColours, sizeMode]);

  const runningJob = buildJobId ? activeJobs[buildJobId] ?? null : null;
  const finishedJob = buildJobId ? completedJobs[buildJobId] ?? null : null;
  const resultCard = (finishedJob?.resultCard as ResultCardShape | undefined) ?? null;

  useEffect(() => {
    if (finishedJob?.outcome === "done") {
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
      void queryClient.invalidateQueries({ queryKey: ["preview-glb"] });
      void queryClient.invalidateQueries({ queryKey: ["preview-meta"] });
    }
  }, [finishedJob?.outcome, queryClient]);

  if (!open) return null;

  const handleBrowseSource = async () => {
    const picked = await pickFileDialog({
      title: "Choose a 3D model (.glb, .gltf, .fbx, .obj, .dae, .blend, .zobj)",
      filters: [
        {
          name: "3D Models & N64 Objects",
          extensions: ["glb", "gltf", "fbx", "obj", "dae", "blend", "zobj", "otr", "o2r"],
        },
      ],
    });
    if (picked) setSourcePath(picked);
  };

  const handleBuild = async () => {
    if (!sourcePath.trim() || !targetRomfsPath.trim() || !modId) {
      pushToast({ tone: "warn", text: "Choose a source 3D file, target game model, and working mod." });
      return;
    }
    setSubmitting(true);
    setBuildJobId(null);
    try {
      const res = await api.buildImport({
        source: sourcePath.trim(),
        targetRomfsPath: targetRomfsPath.trim(),
        mod: modId,
        triangles: triangles > 0 ? triangles : undefined,
        tier: tier || undefined,
        madeFrom: inspectData?.guessedMadeFrom ?? undefined,
        keepHead,
        gameWeights,
        keepColors,
        keepProportions,
        playAsColours,
        size: sizeMode,
        physics,
        cutscenes,
        leftOut: leftOut.size > 0 ? Array.from(leftOut) : undefined,
      });
      setBuildJobId(res.jobId);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Import build failed" });
    } finally {
      setSubmitting(false);
    }
  };

  const maxBudgetTris = Math.max(
    budgetData?.maxTriangles ?? 0,
    inspectData?.triangles ?? 0,
    10_000,
  );

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center p-4"
      style={{ background: "rgba(6, 5, 4, 0.72)", backdropFilter: "blur(6px)" }}
      onClick={(e) => {
        if (e.target === e.currentTarget && !runningJob) onClose();
      }}
    >
      <div
        className="w-full max-w-[760px] max-h-[88vh] flex flex-col rounded-lg overflow-hidden shadow-2xl"
        style={{
          background: "var(--panel)",
          border: "1.5px solid var(--gold-solid)",
          color: "var(--text)",
        }}
      >
        {/* Modal Header */}
        <div
          className="px-4 py-2.5 flex items-center justify-between border-b shrink-0"
          style={{ background: "var(--surface)", borderColor: "var(--border)" }}
        >
          <div className="flex items-center gap-2">
            <FileUp size={16} style={{ color: "var(--gold)" }} />
            <h2 className="text-sm font-bold" style={{ color: "var(--gold)" }}>
              Import Custom 3D Model
            </h2>
            <span className="text-[11px]" style={{ color: "var(--muted)" }}>
              .glb · .fbx · .obj · .blend · .zobj
            </span>
          </div>
          <button
            type="button"
            disabled={Boolean(runningJob)}
            onClick={onClose}
            className="p-1 rounded cursor-pointer disabled:opacity-40"
            style={{ color: "var(--muted)" }}
            title="Close"
          >
            <X size={16} />
          </button>
        </div>

        {/* Scrollable Body */}
        <div className="flex-1 min-h-0 overflow-y-auto p-4 space-y-3.5 text-xs">
          {/* Row 1: Source File + Target + Mod */}
          <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
            <div className="space-y-1">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                1. Source 3D File
              </label>
              <div className="flex gap-1.5">
                <input
                  type="text"
                  value={sourcePath}
                  onChange={(e) => setSourcePath(e.target.value)}
                  placeholder="/path/to/model.glb"
                  className="flex-1 px-2.5 py-1.5 rounded text-xs outline-none font-mono"
                  style={{
                    background: "var(--surface)",
                    border: "1px solid var(--border)",
                    color: "var(--text)",
                  }}
                />
                <button
                  type="button"
                  onClick={() => void handleBrowseSource()}
                  className="slab-btn !py-1 !px-2.5 !text-xs shrink-0"
                >
                  <FolderOpen size={13} /> Browse…
                </button>
              </div>
            </div>

            <div className="space-y-1">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                2. Destination Mod
              </label>
              <select
                value={modId}
                onChange={(e) => setModId(e.target.value)}
                className="w-full px-2.5 py-1.5 rounded text-xs outline-none"
                style={{
                  background: "var(--surface)",
                  border: "1px solid var(--border)",
                  color: "var(--text)",
                }}
              >
                {mods.length === 0 ? (
                  <option value="">Create a mod first in Mods tab</option>
                ) : (
                  mods.map((m) => (
                    <option key={m.id} value={m.id}>
                      {m.name} {m.isWorking ? "(Working mod)" : ""}
                    </option>
                  ))
                )}
              </select>
            </div>
          </div>

          {/* Target Game Model Selector */}
          <div className="space-y-1">
            <div className="flex items-center justify-between">
              <label className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                3. Game Model to Replace
              </label>
              <input
                type="text"
                value={targetFilter}
                onChange={(e) => setTargetFilter(e.target.value)}
                placeholder="Filter targets…"
                className="px-2 py-0.5 rounded text-[11px] outline-none w-44"
                style={{
                  background: "var(--surface)",
                  border: "1px solid var(--border)",
                  color: "var(--text)",
                }}
              />
            </div>
            <select
              value={targetRomfsPath}
              onChange={(e) => setTargetRomfsPath(e.target.value)}
              className="w-full px-2.5 py-1.5 rounded text-xs outline-none font-mono"
              style={{
                background: "var(--surface)",
                border: "1px solid var(--border)",
                color: "var(--text)",
              }}
            >
              <option value="">Choose target game model…</option>
              {targetRomfsPath &&
                !filteredTargets.some((e) => e.romfsPath === targetRomfsPath) && (
                  <option value={targetRomfsPath}>{targetRomfsPath}</option>
                )}
              {filteredTargets.map((e) => (
                <option key={e.id} value={e.romfsPath}>
                  {e.displayName} — {e.romfsPath}
                </option>
              ))}
            </select>
          </div>

          {/* Inspect Status / Summary */}
          {inspectLoading ? (
            <div
              className="p-3 rounded flex items-center gap-3"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <div className="magic-meter-track w-36 shrink-0">
                <div className="magic-meter-indeterminate" />
              </div>
              <span style={{ color: "var(--muted)" }}>Inspecting meshes, rig, and materials…</span>
            </div>
          ) : inspectError ? (
            <div
              className="p-2.5 rounded text-xs"
              style={{
                background: "rgba(210,70,70,0.14)",
                border: "1px solid var(--bad)",
                color: "var(--bad)",
              }}
            >
              {inspectError}
            </div>
          ) : inspectData ? (
            <div className="space-y-3">
              {/* Stats Strip */}
              <div
                className="p-2.5 rounded grid grid-cols-5 gap-2 text-center"
                style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
              >
                <div>
                  <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                    Triangles
                  </div>
                  <div className="font-bold text-sm">{inspectData.triangles.toLocaleString()}</div>
                </div>
                <div>
                  <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                    Meshes
                  </div>
                  <div className="font-bold text-sm">{inspectData.meshes}</div>
                </div>
                <div>
                  <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                    Bones
                  </div>
                  <div className="font-bold text-sm">{inspectData.bones}</div>
                </div>
                <div>
                  <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                    Materials
                  </div>
                  <div className="font-bold text-sm">{inspectData.materials}</div>
                </div>
                <div>
                  <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                    Coverage
                  </div>
                  <div className="font-bold text-[11px] truncate" title={inspectData.bodyCoverage}>
                    {inspectData.bodyCoverage || "—"}
                  </div>
                </div>
              </div>

              {/* Triangle Budget Tiers */}
              {budgetData && (
                <div
                  className="p-2.5 rounded space-y-2"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  <div className="flex items-center justify-between">
                    <span className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                      Triangle Budget
                    </span>
                    <span className="text-[11px] font-mono" style={{ color: "var(--muted)" }}>
                      Target: {triangles.toLocaleString()} tris
                      {budgetData.vanillaTriangles
                        ? ` (vanilla: ${budgetData.vanillaTriangles.toLocaleString()})`
                        : ""}
                    </span>
                  </div>
                  <div className="flex flex-wrap gap-1.5">
                    {budgetData.tiers.map((t) => {
                      const active = tier === t.name;
                      return (
                        <button
                          key={t.name}
                          type="button"
                          onClick={() => {
                            setTier(t.name);
                            setTriangles(t.triangles);
                          }}
                          className="px-2.5 py-1 rounded text-[11px] cursor-pointer text-left"
                          style={{
                            background: active ? "var(--accent)" : "var(--surface-alt)",
                            color: active ? "var(--on-accent)" : "var(--text)",
                            border: `1px solid ${active ? "var(--accent)" : "var(--border)"}`,
                          }}
                          title={t.note}
                        >
                          <strong>{t.name}</strong> · {t.triangles.toLocaleString()}
                        </button>
                      );
                    })}
                  </div>
                  <input
                    type="range"
                    min={1000}
                    max={maxBudgetTris}
                    step={500}
                    value={Math.min(triangles || budgetData.recommendedTriangles, maxBudgetTris)}
                    onChange={(e) => {
                      setTriangles(Number(e.target.value));
                      setTier("");
                    }}
                    className="w-full accent-[#10a5a0] cursor-pointer h-1.5"
                  />
                </div>
              )}

              {/* Conversion Options + Parts */}
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <div
                  className="p-2.5 rounded space-y-1.5"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                    Conversion Options
                  </div>
                  <div className="grid grid-cols-2 gap-1.5 text-[11px]">
                    <label className="flex items-center gap-1.5 cursor-pointer">
                      <input type="checkbox" checked={cutscenes} onChange={(e) => setCutscenes(e.target.checked)} className="accent-[#10a5a0]" />
                      Cutscenes
                    </label>
                    <label className="flex items-center gap-1.5 cursor-pointer">
                      <input type="checkbox" checked={physics} onChange={(e) => setPhysics(e.target.checked)} className="accent-[#10a5a0]" />
                      Cloth / Physics
                    </label>
                    <label className="flex items-center gap-1.5 cursor-pointer">
                      <input type="checkbox" checked={keepHead} onChange={(e) => setKeepHead(e.target.checked)} className="accent-[#10a5a0]" />
                      Keep game head
                    </label>
                    <label className="flex items-center gap-1.5 cursor-pointer">
                      <input type="checkbox" checked={gameWeights} onChange={(e) => setGameWeights(e.target.checked)} className="accent-[#10a5a0]" />
                      Game weights
                    </label>
                    <label className="flex items-center gap-1.5 cursor-pointer">
                      <input type="checkbox" checked={keepColors} onChange={(e) => setKeepColors(e.target.checked)} className="accent-[#10a5a0]" />
                      Vertex colours
                    </label>
                    <label className="flex items-center gap-1.5 cursor-pointer">
                      <input type="checkbox" checked={keepProportions} onChange={(e) => setKeepProportions(e.target.checked)} className="accent-[#10a5a0]" />
                      Keep proportions
                    </label>
                    <label className="flex items-center gap-1.5 cursor-pointer col-span-2">
                      <input type="checkbox" checked={playAsColours} onChange={(e) => setPlayAsColours(e.target.checked)} className="accent-[#10a5a0]" />
                      N64 Play-As tunic colours
                    </label>
                  </div>

                  <div className="pt-1 flex items-center justify-between gap-2 text-[11px]">
                    <span style={{ color: "var(--muted)" }}>Size matching:</span>
                    <div className="inline-flex rounded p-0.5" style={{ background: "var(--panel)", border: "1px solid var(--border)" }}>
                      {(["height", "hip", "oot"] as const).map((m) => (
                        <button
                          key={m}
                          type="button"
                          onClick={() => setSizeMode(m)}
                          className="px-2 py-0.5 rounded text-[10.5px] cursor-pointer uppercase"
                          style={{
                            background: sizeMode === m ? "var(--accent)" : "transparent",
                            color: sizeMode === m ? "var(--on-accent)" : "var(--muted)",
                          }}
                        >
                          {m}
                        </button>
                      ))}
                    </div>
                  </div>
                </div>

                {/* Included Parts */}
                <div
                  className="p-2.5 rounded space-y-1.5"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                    Included Parts ({inspectData.parts.length - leftOut.size}/{inspectData.parts.length})
                  </div>
                  <div className="max-h-[125px] overflow-y-auto space-y-1 pr-1">
                    {inspectData.parts.length === 0 ? (
                      <div className="text-[11px]" style={{ color: "var(--muted)" }}>
                        Single mesh model
                      </div>
                    ) : (
                      inspectData.parts.map((p) => {
                        const included = !leftOut.has(p.name);
                        return (
                          <label
                            key={p.name}
                            className="flex items-center justify-between gap-2 text-[11px] cursor-pointer"
                          >
                            <span className="truncate">
                              {p.name}{" "}
                              <span style={{ color: "var(--muted)" }}>
                                ({p.triangles.toLocaleString()})
                              </span>
                            </span>
                            <input
                              type="checkbox"
                              checked={included}
                              onChange={() =>
                                setLeftOut((prev) => {
                                  const next = new Set(prev);
                                  if (next.has(p.name)) next.delete(p.name);
                                  else next.add(p.name);
                                  return next;
                                })
                              }
                              className="accent-[#10a5a0]"
                            />
                          </label>
                        );
                      })
                    )}
                  </div>
                </div>
              </div>

              {/* Warnings & Notes */}
              {(inspectData.fitWarnings.length > 0 || inspectData.fitNotes.length > 0) && (
                <div
                  className="p-2.5 rounded space-y-1"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  {inspectData.fitWarnings.map((w, i) => (
                    <div key={`w-${i}`} className="flex items-start gap-1.5 text-[11px]" style={{ color: "var(--warn)" }}>
                      <AlertTriangle size={12} className="shrink-0 mt-0.5" />
                      <span>{w}</span>
                    </div>
                  ))}
                  {inspectData.fitNotes.slice(0, 4).map((n, i) => (
                    <div key={`n-${i}`} className="text-[11px]" style={{ color: "var(--muted)" }}>
                      • {n}
                    </div>
                  ))}
                </div>
              )}
            </div>
          ) : null}

          {/* Live Build Progress / Result Card */}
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

          {finishedJob && (
            <div
              className="p-3 rounded space-y-1.5"
              style={{
                background: "var(--surface)",
                border: `1px solid ${finishedJob.outcome === "done" ? "var(--good)" : "var(--bad)"}`,
              }}
            >
              <div
                className="flex items-center gap-1.5 font-bold"
                style={{ color: finishedJob.outcome === "done" ? "var(--good)" : "var(--bad)" }}
              >
                <CheckCircle2 size={14} />
                {finishedJob.outcome === "done"
                  ? "Import finished"
                  : finishedJob.outcome === "cancelled"
                    ? "Import cancelled"
                    : `Import failed: ${finishedJob.error ?? "unknown error"}`}
              </div>
              {resultCard?.summary && <div className="text-[11.5px]">{resultCard.summary}</div>}
              {(resultCard?.issues ?? []).map((x, i) => (
                <div key={`i-${i}`} className="text-[11px]" style={{ color: "var(--bad)" }}>
                  ✕ {x}
                </div>
              ))}
              {(resultCard?.warnings ?? []).map((x, i) => (
                <div key={`w-${i}`} className="text-[11px]" style={{ color: "var(--warn)" }}>
                  ⚠ {x}
                </div>
              ))}
              {(resultCard?.notes ?? []).slice(0, 5).map((x, i) => (
                <div key={`n-${i}`} className="text-[11px]" style={{ color: "var(--muted)" }}>
                  • {x}
                </div>
              ))}
            </div>
          )}
        </div>

        {/* Footer */}
        <div
          className="px-4 py-2.5 flex items-center justify-between border-t shrink-0"
          style={{ background: "var(--surface)", borderColor: "var(--border)" }}
        >
          <div className="text-[11px]" style={{ color: "var(--muted)" }}>
            {inspectData
              ? `Tools: Assimp ${inspectData.hasAssimp ? "✓" : "–"} · Blender ${inspectData.hasBlender ? "✓" : "–"}`
              : "Pick a 3D file to inspect and configure budget & rig options."}
          </div>
          <div className="flex items-center gap-2">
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
              disabled={
                !sourcePath.trim() ||
                !targetRomfsPath.trim() ||
                !modId ||
                submitting ||
                Boolean(runningJob)
              }
              onClick={() => void handleBuild()}
              className="slab-btn primary !py-1.5 !px-3.5 !text-xs disabled:opacity-45"
            >
              <Hammer size={13} /> {runningJob ? "Building…" : "Build into Mod"}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
