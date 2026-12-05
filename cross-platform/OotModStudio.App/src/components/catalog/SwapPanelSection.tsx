import { useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowLeftRight, CheckCircle2, FileUp, RotateCcw, Search, Sparkles } from "lucide-react";
import type { SidecarApi } from "../../lib/api";
import type { ModDto, SwapCandidateDto, SwapPlanResponse } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

interface SwapPanelSectionProps {
  api: SidecarApi;
  targetActor: string;
  targetRomfsPath: string;
  workingMod: ModDto | null;
  onOpenImport: (opts: { targetRomfsPath?: string }) => void;
  onSwapMutated?: () => void;
}

export function SwapPanelSection({
  api,
  targetActor,
  targetRomfsPath,
  workingMod,
  onOpenImport,
  onSwapMutated,
}: SwapPanelSectionProps) {
  const queryClient = useQueryClient();
  const pushToast = useStudioStore((s) => s.pushToast);

  const [onlyGood, setOnlyGood] = useState(true);
  const [filter, setFilter] = useState("");
  const [selectedSource, setSelectedSource] = useState<SwapCandidateDto | null>(null);

  const [cutscenes, setCutscenes] = useState(true);
  const [matchSize, setMatchSize] = useState(true);
  const [fixAxes, setFixAxes] = useState(true);
  const [tuneDresses, setTuneDresses] = useState(true);
  const [fitEquipment, setFitEquipment] = useState(true);
  const [hairOverEquipment, setHairOverEquipment] = useState(false);
  const [dialogue, setDialogue] = useState(true);

  const [plan, setPlan] = useState<SwapPlanResponse | null>(null);
  const [busy, setBusy] = useState<"plan" | "apply" | "restore" | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  useEffect(() => {
    setSelectedSource(null);
    setPlan(null);
    setErrorMsg(null);
  }, [targetActor]);

  const { data: candidatesRes, isLoading: loadingCandidates } = useQuery({
    queryKey: ["swap-candidates", targetActor, onlyGood],
    enabled: Boolean(targetActor),
    staleTime: 60_000,
    queryFn: () => api.getSwapCandidates(targetActor, onlyGood),
  });

  const { data: restoreStatus, refetch: refetchRestore } = useQuery({
    queryKey: ["swap-restore", workingMod?.id, targetActor],
    enabled: Boolean(workingMod?.id && targetActor),
    queryFn: () => api.getSwapRestoreStatus(workingMod!.id, targetActor),
  });

  const filteredCandidates = useMemo(() => {
    const list = candidatesRes?.candidates ?? [];
    const q = filter.trim().toLowerCase();
    if (!q) return list;
    return list.filter(
      (c) =>
        c.displayName.toLowerCase().includes(q) ||
        c.actor.toLowerCase().includes(q) ||
        c.category.toLowerCase().includes(q),
    );
  }, [candidatesRes, filter]);

  const isPlayer = Boolean(candidatesRes?.isPlayer);

  const buildRequest = () => {
    if (!selectedSource) return null;
    return {
      targetActor,
      sourceActor: selectedSource.actor,
      mod: workingMod?.id ?? undefined,
      cutscenes,
      matchSize,
      fixAxes,
      tuneDresses,
      fitEquipment: isPlayer ? fitEquipment : undefined,
      hairOverEquipment: isPlayer ? hairOverEquipment : undefined,
      dialogue: isPlayer ? dialogue : undefined,
    };
  };

  const handlePlan = async () => {
    const req = buildRequest();
    if (!req) return;
    setBusy("plan");
    setErrorMsg(null);
    try {
      const res = await api.planSwap(req);
      setPlan(res);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Dry-run plan failed");
    } finally {
      setBusy(null);
    }
  };

  const handleApply = async () => {
    const req = buildRequest();
    if (!req || !workingMod) {
      pushToast({ tone: "warn", text: "Select or create a working mod first." });
      return;
    }
    setBusy("apply");
    setErrorMsg(null);
    try {
      await api.applySwap({ ...req, mod: workingMod.id });
      pushToast({
        tone: "info",
        text: `Swapping ${targetActor} → ${selectedSource!.displayName} into "${workingMod.name}"…`,
      });
      setTimeout(() => {
        void refetchRestore();
        void queryClient.invalidateQueries({ queryKey: ["preview-glb"] });
        void queryClient.invalidateQueries({ queryKey: ["preview-meta"] });
        onSwapMutated?.();
      }, 1200);
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Swap failed");
    } finally {
      setBusy(null);
    }
  };

  const handleRestore = async () => {
    if (!workingMod) return;
    setBusy("restore");
    setErrorMsg(null);
    try {
      const res = await api.restoreSwap(workingMod.id, targetActor);
      pushToast({
        tone: "good",
        text: `Restored ${targetActor} (${res.removedCount} removed, ${res.restoredCount} restored).`,
      });
      setPlan(null);
      void refetchRestore();
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
      void queryClient.invalidateQueries({ queryKey: ["preview-glb"] });
      void queryClient.invalidateQueries({ queryKey: ["preview-meta"] });
      onSwapMutated?.();
    } catch (err) {
      setErrorMsg(err instanceof Error ? err.message : "Restore failed");
    } finally {
      setBusy(null);
    }
  };

  return (
    <div className="flex-1 min-h-0 flex flex-col gap-2 text-xs overflow-y-auto pr-0.5">
      {/* Working Mod Notice & Restore Banner */}
      {!workingMod ? (
        <div
          className="p-2 rounded text-[11px]"
          style={{
            background: "rgba(255,190,90,0.12)",
            border: "1px solid var(--warn)",
            color: "var(--warn)",
          }}
        >
          Pick or create a working mod in the top bar before applying swaps.
        </div>
      ) : restoreStatus?.canRestore ? (
        <div
          className="p-2 rounded flex items-center justify-between gap-2"
          style={{ background: "var(--surface)", border: "1px solid var(--gold-solid)" }}
        >
          <div className="min-w-0">
            <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
              Swapped in {workingMod.name}
            </div>
            <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
              {restoreStatus.description || `${restoreStatus.files.length} file(s) modified`}
            </div>
          </div>
          <button
            type="button"
            disabled={busy !== null}
            onClick={() => void handleRestore()}
            className="slab-btn !py-1 !px-2 !text-[11px] shrink-0"
            title="Restore original actor files in this mod"
          >
            <RotateCcw size={11} /> Restore
          </button>
        </div>
      ) : null}

      {/* Candidate Filter */}
      <div className="space-y-1.5 shrink-0">
        <div className="flex items-center justify-between">
          <span className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
            Replace with game model
          </span>
          <label className="inline-flex items-center gap-1 text-[10.5px] cursor-pointer" style={{ color: "var(--muted)" }}>
            <input
              type="checkbox"
              checked={onlyGood}
              onChange={(e) => setOnlyGood(e.target.checked)}
              className="accent-[#10a5a0] cursor-pointer"
            />
            Good fits only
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
            placeholder="Filter replacement models…"
            className="bg-transparent outline-none flex-1 text-[11.5px]"
            style={{ color: "var(--text)" }}
          />
        </div>
      </div>

      {/* Candidate List */}
      <div
        className="max-h-[168px] min-h-[92px] overflow-y-auto rounded p-1 space-y-0.5 shrink-0"
        style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
      >
        {loadingCandidates ? (
          <div className="p-2 text-[11px]" style={{ color: "var(--muted)" }}>
            Finding compatible models…
          </div>
        ) : filteredCandidates.length === 0 ? (
          <div className="p-2 text-[11px]" style={{ color: "var(--muted)" }}>
            No matching swap candidates. Try unchecking “Good fits only”.
          </div>
        ) : (
          filteredCandidates.map((c) => {
            const active = selectedSource?.actor === c.actor;
            return (
              <button
                key={`${c.id}-${c.actor}`}
                type="button"
                onClick={() => {
                  setSelectedSource(c);
                  setPlan(null);
                }}
                className="w-full text-left px-2 py-1.5 rounded cursor-pointer flex items-center justify-between gap-2 transition"
                style={{
                  background: active ? "var(--surface-alt)" : "transparent",
                  borderLeft: active ? "2.5px solid var(--gold-solid)" : "2.5px solid transparent",
                }}
              >
                <div className="min-w-0">
                  <div
                    className="text-[11.5px] font-semibold truncate"
                    style={{ color: active ? "var(--gold)" : "var(--text)" }}
                  >
                    {c.displayName}
                  </div>
                  <div className="text-[10px] truncate" style={{ color: "var(--muted)" }}>
                    {c.category} · {c.boneCount} bones
                    {c.reason ? ` · ${c.reason}` : ""}
                  </div>
                </div>
                {c.isGoodFit && (
                  <span
                    className="text-[9.5px] px-1.5 py-0.5 rounded shrink-0 font-semibold"
                    style={{ background: "rgba(16,165,160,0.16)", color: "var(--good)" }}
                  >
                    Fit
                  </span>
                )}
              </button>
            );
          })
        )}
      </div>

      {/* Options */}
      <div
        className="p-2 rounded space-y-1 shrink-0"
        style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
      >
        <div className="text-[10.5px] font-bold" style={{ color: "var(--gold)" }}>
          Swap Options
        </div>
        <div className="grid grid-cols-2 gap-x-2 gap-y-1 text-[11px]">
          <label className="flex items-center gap-1.5 cursor-pointer">
            <input type="checkbox" checked={cutscenes} onChange={(e) => setCutscenes(e.target.checked)} className="accent-[#10a5a0]" />
            Cutscenes
          </label>
          <label className="flex items-center gap-1.5 cursor-pointer">
            <input type="checkbox" checked={matchSize} onChange={(e) => setMatchSize(e.target.checked)} className="accent-[#10a5a0]" />
            Match size
          </label>
          <label className="flex items-center gap-1.5 cursor-pointer">
            <input type="checkbox" checked={fixAxes} onChange={(e) => setFixAxes(e.target.checked)} className="accent-[#10a5a0]" />
            Fix axes
          </label>
          <label className="flex items-center gap-1.5 cursor-pointer">
            <input type="checkbox" checked={tuneDresses} onChange={(e) => setTuneDresses(e.target.checked)} className="accent-[#10a5a0]" />
            Tune dresses
          </label>
          {isPlayer && (
            <>
              <label className="flex items-center gap-1.5 cursor-pointer">
                <input type="checkbox" checked={fitEquipment} onChange={(e) => setFitEquipment(e.target.checked)} className="accent-[#10a5a0]" />
                Fit equipment
              </label>
              <label className="flex items-center gap-1.5 cursor-pointer">
                <input type="checkbox" checked={hairOverEquipment} onChange={(e) => setHairOverEquipment(e.target.checked)} className="accent-[#10a5a0]" />
                Hair over gear
              </label>
              <label className="flex items-center gap-1.5 cursor-pointer col-span-2">
                <input type="checkbox" checked={dialogue} onChange={(e) => setDialogue(e.target.checked)} className="accent-[#10a5a0]" />
                Update Link dialogue name
              </label>
            </>
          )}
        </div>
      </div>

      {/* Action Buttons */}
      <div className="grid grid-cols-2 gap-1.5 shrink-0">
        <button
          type="button"
          disabled={!selectedSource || busy !== null}
          onClick={() => void handlePlan()}
          className="slab-btn !py-1.5 !text-[11px] disabled:opacity-45"
        >
          <Sparkles size={12} /> {busy === "plan" ? "Planning…" : "Plan Swap"}
        </button>
        <button
          type="button"
          disabled={!selectedSource || !workingMod || busy !== null}
          onClick={() => void handleApply()}
          className="slab-btn primary !py-1.5 !text-[11px] disabled:opacity-45"
        >
          <ArrowLeftRight size={12} /> {busy === "apply" ? "Applying…" : "Apply Swap"}
        </button>
      </div>

      {errorMsg && (
        <div
          className="p-2 rounded text-[11px]"
          style={{ background: "rgba(210,70,70,0.14)", border: "1px solid var(--bad)", color: "var(--bad)" }}
        >
          {errorMsg}
        </div>
      )}

      {/* Dry-run Plan Summary */}
      {plan && (
        <div
          className="p-2 rounded space-y-1 shrink-0"
          style={{ background: "var(--surface)", border: "1px solid var(--accent)" }}
        >
          <div className="flex items-center gap-1 text-[11px] font-bold" style={{ color: "var(--good)" }}>
            <CheckCircle2 size={12} /> Dry-run plan ready
          </div>
          <div className="text-[11px]" style={{ color: "var(--text)" }}>
            {plan.fileCount} files · {plan.animSetCount} anim sets · {plan.cutsceneCount} cutscenes
          </div>
          {plan.tunics.length > 0 && (
            <div className="text-[10.5px]" style={{ color: "var(--muted)" }}>
              Tunics: {plan.tunics.join(", ")}
            </div>
          )}
          {plan.warnings.map((w, i) => (
            <div key={i} className="text-[10.5px]" style={{ color: "var(--warn)" }}>
              ⚠ {w}
            </div>
          ))}
          {plan.notes.slice(0, 3).map((n, i) => (
            <div key={i} className="text-[10.5px]" style={{ color: "var(--muted)" }}>
              • {n}
            </div>
          ))}
        </div>
      )}

      {/* Custom 3D Import Shortcut */}
      <button
        type="button"
        onClick={() => onOpenImport({ targetRomfsPath })}
        className="slab-btn !py-1.5 !text-[11px] w-full mt-auto shrink-0"
      >
        <FileUp size={12} /> Replace from a 3D file (.glb/.fbx/.zobj)…
      </button>
    </div>
  );
}
