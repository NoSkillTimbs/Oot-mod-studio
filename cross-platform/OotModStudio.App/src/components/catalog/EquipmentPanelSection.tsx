import { useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { RotateCcw, Save, Wand2 } from "lucide-react";
import type { SidecarApi } from "../../lib/api";
import type { EquipmentPointDto, ModDto } from "../../lib/types";
import type { EquipmentGizmoPreview } from "../preview/ModelViewport3D";
import { useStudioStore } from "../../store/studioStore";

interface EquipmentPanelSectionProps {
  api: SidecarApi;
  workingMod: ModDto | null;
  defaultPlayer: "Player_Adult" | "Player_Child";
  onGizmoChange: (gizmo: EquipmentGizmoPreview | null) => void;
}

interface EditablePoint {
  bone: string;
  label: string;
  where: string;
  turnHeld: boolean;
  state: "default" | "auto" | "hand" | "reset";
  offsetCm: [number, number, number];
  turnDeg: [number, number, number];
}

function toEditable(p: EquipmentPointDto): EditablePoint {
  return {
    bone: p.bone,
    label: p.label,
    where: p.where,
    turnHeld: p.turnHeld,
    state: p.state,
    offsetCm: [
      Math.round((p.offset[0] ?? 0) * 1000) / 10,
      Math.round((p.offset[1] ?? 0) * 1000) / 10,
      Math.round((p.offset[2] ?? 0) * 1000) / 10,
    ],
    turnDeg: [
      Math.round(p.turn[0] ?? 0),
      Math.round(p.turn[1] ?? 0),
      Math.round(p.turn[2] ?? 0),
    ],
  };
}

export function EquipmentPanelSection({
  api,
  workingMod,
  defaultPlayer,
  onGizmoChange,
}: EquipmentPanelSectionProps) {
  const queryClient = useQueryClient();
  const pushToast = useStudioStore((s) => s.pushToast);

  const [player, setPlayer] = useState<"Player_Adult" | "Player_Child">(defaultPlayer);
  const [points, setPoints] = useState<EditablePoint[]>([]);
  const [activeBone, setActiveBone] = useState<string>("Pod_A");
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState<"save" | "auto" | null>(null);

  useEffect(() => {
    setPlayer(defaultPlayer);
  }, [defaultPlayer]);

  const { data: equipRes, isLoading, refetch } = useQuery({
    queryKey: ["swap-equipment", workingMod?.id, player],
    enabled: Boolean(workingMod?.id),
    queryFn: () => api.getEquipment(workingMod!.id, player),
  });

  useEffect(() => {
    if (!equipRes?.points) {
      setPoints([]);
      return;
    }
    const next = equipRes.points.map(toEditable);
    setPoints(next);
    setDirty(false);
    if (next.length > 0 && !next.some((p) => p.bone === activeBone)) {
      setActiveBone(next[0].bone);
    }
  }, [equipRes]);

  const activePoint = useMemo(
    () => points.find((p) => p.bone === activeBone) ?? points[0] ?? null,
    [points, activeBone],
  );

  // Sync live 3D gold attach-point gizmo in ModelViewport3D
  useEffect(() => {
    if (!activePoint) {
      onGizmoChange(null);
      return;
    }
    onGizmoChange({
      boneName: activePoint.bone,
      offsetCm: activePoint.offsetCm,
      turnDeg: activePoint.turnDeg,
    });
  }, [activePoint, onGizmoChange]);

  useEffect(() => {
    return () => onGizmoChange(null);
  }, [onGizmoChange]);

  const updateActive = (updater: (p: EditablePoint) => EditablePoint) => {
    if (!activePoint) return;
    setDirty(true);
    setPoints((prev) => prev.map((p) => (p.bone === activePoint.bone ? updater(p) : p)));
  };

  const handleResetPoint = () => {
    updateActive((p) => ({
      ...p,
      state: "reset",
      offsetCm: [0, 0, 0],
      turnDeg: [0, 0, 0],
    }));
  };

  const handleAutoFit = async () => {
    if (!workingMod) return;
    setBusy("auto");
    try {
      await api.saveEquipment({ mod: workingMod.id, player, autoFit: true });
      pushToast({ tone: "info", text: `Auto-fitting ${player === "Player_Adult" ? "Adult" : "Young"} Link equipment…` });
      setTimeout(() => {
        void refetch();
        void queryClient.invalidateQueries({ queryKey: ["preview-glb"] });
      }, 1000);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Auto-fit failed" });
    } finally {
      setBusy(null);
    }
  };

  const handleSave = async () => {
    if (!workingMod || points.length === 0) return;
    setBusy("save");
    try {
      await api.saveEquipment({
        mod: workingMod.id,
        player,
        points: points.map((p) => ({
          bone: p.bone,
          state: p.state === "reset" ? "reset" : "hand",
          offset: [p.offsetCm[0] / 100, p.offsetCm[1] / 100, p.offsetCm[2] / 100],
          turn: [...p.turnDeg],
        })),
      });
      setDirty(false);
      pushToast({ tone: "good", text: "Saving equipment attach-point offsets…" });
      setTimeout(() => {
        void refetch();
        void queryClient.invalidateQueries({ queryKey: ["preview-glb"] });
      }, 900);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Save equipment failed" });
    } finally {
      setBusy(null);
    }
  };

  if (!workingMod) {
    return (
      <div className="text-xs leading-relaxed p-1" style={{ color: "var(--muted)" }}>
        Select a working mod in the top bar to adjust sword, shield, and head attach points for a
        swapped Link model.
      </div>
    );
  }

  return (
    <div className="flex-1 min-h-0 flex flex-col gap-2 text-xs overflow-y-auto pr-0.5">
      {/* Adult / Young selector */}
      <div
        className="grid grid-cols-2 p-0.5 rounded text-[11px] shrink-0"
        style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
      >
        {(["Player_Adult", "Player_Child"] as const).map((pl) => (
          <button
            key={pl}
            type="button"
            onClick={() => setPlayer(pl)}
            className="py-1 rounded cursor-pointer font-semibold"
            style={{
              background: player === pl ? "var(--accent)" : "transparent",
              color: player === pl ? "var(--on-accent)" : "var(--muted)",
            }}
          >
            {pl === "Player_Adult" ? "Adult Link" : "Young Link"}
          </button>
        ))}
      </div>

      {isLoading ? (
        <div className="text-[11px] p-2" style={{ color: "var(--muted)" }}>
          Loading equipment attach points…
        </div>
      ) : !equipRes?.hasSwap ? (
        <div
          className="p-2.5 rounded space-y-1.5 text-[11px]"
          style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
        >
          <div className="font-bold" style={{ color: "var(--gold)" }}>
            No Link swap in “{workingMod.name}”
          </div>
          <p className="leading-relaxed">
            Equipment tuning adjusts sword, shield, and head attachment offsets for a swapped{" "}
            {player === "Player_Adult" ? "Adult Link" : "Young Link"} model. Apply a swap on the{" "}
            <strong>Swap</strong> tab first.
          </p>
        </div>
      ) : (
        <>
          <div
            className="px-2 py-1.5 rounded text-[11px] shrink-0"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            <div className="font-bold truncate" style={{ color: "var(--gold)" }}>
              {equipRes.sourceActor || equipRes.newModel || "Swapped Link"}
            </div>
            <div className="text-[10px]" style={{ color: "var(--muted)" }}>
              Gold gizmo on the 3D stage previews the selected attach point live.
            </div>
          </div>

          {/* Attach Point Pills */}
          <div className="flex flex-wrap gap-1 shrink-0">
            {points.map((p) => {
              const sel = activePoint?.bone === p.bone;
              return (
                <button
                  key={p.bone}
                  type="button"
                  onClick={() => setActiveBone(p.bone)}
                  className="px-2 py-1 rounded text-[10.5px] cursor-pointer"
                  style={{
                    background: sel ? "var(--accent)" : "var(--surface)",
                    color: sel ? "var(--on-accent)" : "var(--text)",
                    border: `1px solid ${sel ? "var(--accent)" : "var(--border)"}`,
                    fontWeight: sel ? 700 : 500,
                  }}
                  title={`${p.bone} (${p.where})`}
                >
                  {p.label || p.bone}
                </button>
              );
            })}
          </div>

          {/* 6 Precision Sliders */}
          {activePoint && (
            <div
              className="p-2.5 rounded space-y-2 shrink-0"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <div className="flex items-center justify-between">
                <div>
                  <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                    {activePoint.label} ({activePoint.bone})
                  </div>
                  <div className="text-[10px]" style={{ color: "var(--muted)" }}>
                    {activePoint.where} · state: {activePoint.state}
                  </div>
                </div>
                <button
                  type="button"
                  onClick={handleResetPoint}
                  className="slab-btn !py-0.5 !px-1.5 !text-[10px]"
                  title="Reset this attach point to zero"
                >
                  <RotateCcw size={10} /> Reset
                </button>
              </div>

              {/* Position cm (±30 cm, step 0.5 cm) */}
              <div className="space-y-1.5">
                <div className="text-[10px] font-semibold uppercase tracking-wide" style={{ color: "var(--muted)" }}>
                  Offset (cm)
                </div>
                {(
                  [
                    [0, "Left / Right (X)"],
                    [1, "Up / Down (Y)"],
                    [2, "Fwd / Back (Z)"],
                  ] as const
                ).map(([axis, label]) => (
                  <div key={label} className="space-y-0.5">
                    <div className="flex justify-between text-[10.5px]">
                      <span>{label}</span>
                      <span className="font-mono" style={{ color: "var(--gold)" }}>
                        {activePoint.offsetCm[axis] >= 0 ? "+" : ""}
                        {activePoint.offsetCm[axis].toFixed(1)} cm
                      </span>
                    </div>
                    <input
                      type="range"
                      min={-30}
                      max={30}
                      step={0.5}
                      value={activePoint.offsetCm[axis]}
                      onChange={(e) => {
                        const val = Number(e.target.value);
                        updateActive((p) => {
                          const next: [number, number, number] = [...p.offsetCm];
                          next[axis] = val;
                          return { ...p, state: "hand", offsetCm: next };
                        });
                      }}
                      className="w-full accent-[#10a5a0] cursor-pointer h-1.5"
                    />
                  </div>
                ))}
              </div>

              {/* Rotation deg (±90°, step 1°) */}
              <div className="space-y-1.5 pt-1 border-t" style={{ borderColor: "var(--border)" }}>
                <div className="text-[10px] font-semibold uppercase tracking-wide" style={{ color: "var(--muted)" }}>
                  Rotation (degrees)
                </div>
                {(
                  [
                    [0, "Tilt (X)"],
                    [1, "Turn (Y)"],
                    [2, "Lean (Z)"],
                  ] as const
                ).map(([axis, label]) => (
                  <div key={label} className="space-y-0.5">
                    <div className="flex justify-between text-[10.5px]">
                      <span>{label}</span>
                      <span className="font-mono" style={{ color: "var(--gold)" }}>
                        {activePoint.turnDeg[axis] >= 0 ? "+" : ""}
                        {activePoint.turnDeg[axis]}°
                      </span>
                    </div>
                    <input
                      type="range"
                      min={-90}
                      max={90}
                      step={1}
                      value={activePoint.turnDeg[axis]}
                      onChange={(e) => {
                        const val = Number(e.target.value);
                        updateActive((p) => {
                          const next: [number, number, number] = [...p.turnDeg];
                          next[axis] = val;
                          return { ...p, state: "hand", turnDeg: next };
                        });
                      }}
                      className="w-full accent-[#10a5a0] cursor-pointer h-1.5"
                    />
                  </div>
                ))}
              </div>
            </div>
          )}

          {/* Save & Auto-fit */}
          <div className="grid grid-cols-2 gap-1.5 mt-auto shrink-0">
            <button
              type="button"
              disabled={busy !== null}
              onClick={() => void handleAutoFit()}
              className="slab-btn !py-1.5 !text-[11px]"
            >
              <Wand2 size={12} /> {busy === "auto" ? "Fitting…" : "Auto-fit"}
            </button>
            <button
              type="button"
              disabled={busy !== null || (!dirty && points.length === 0)}
              onClick={() => void handleSave()}
              className="slab-btn primary !py-1.5 !text-[11px]"
            >
              <Save size={12} /> {busy === "save" ? "Saving…" : dirty ? "Save*" : "Save"}
            </button>
          </div>
        </>
      )}
    </div>
  );
}
