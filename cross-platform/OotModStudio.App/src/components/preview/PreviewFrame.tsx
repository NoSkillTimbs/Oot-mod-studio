import { useEffect, useRef, type ReactNode } from "react";
import { drawPreviewVines } from "../../lib/ornaments";
import { useStudioStore, type PreviewOptions } from "../../store/studioStore";
import {
  ModelViewport3D,
  type AnimationPlaybackControl,
  type EquipmentGizmoPreview,
} from "./ModelViewport3D";

interface PreviewFrameProps {
  title: string;
  description: string;
  badge?: string;
  glbBuffer: ArrayBuffer | null;
  animationGlbBuffer?: ArrayBuffer | null;
  animationControl?: AnimationPlaybackControl;
  onAnimationFrame?: (frame: number, totalFrames: number) => void;
  equipmentGizmo?: EquipmentGizmoPreview | null;
  loading?: boolean;
  error?: string | null;
  emptyLabel?: string;
  hiddenMeshes: Set<string>;
  cameraYawDeg?: number;
  cameraPitchDeg?: number;
  topSlot?: ReactNode;
  bottomSlot?: ReactNode;
}

const TOGGLE_ITEMS: { key: keyof PreviewOptions; label: string }[] = [
  { key: "pbr", label: "Game PBR" },
  { key: "textured", label: "Textured" },
  { key: "wireframe", label: "Wireframe" },
  { key: "skeleton", label: "Skeleton" },
  { key: "shadow", label: "Shadow" },
  { key: "vertexColors", label: "Vertex colours" },
  { key: "light3d", label: "Light 3D" },
];

export function PreviewFrame({
  title,
  description,
  badge,
  glbBuffer,
  animationGlbBuffer,
  animationControl,
  onAnimationFrame,
  equipmentGizmo,
  loading,
  error,
  emptyLabel,
  hiddenMeshes,
  cameraYawDeg,
  cameraPitchDeg,
  topSlot,
  bottomSlot,
}: PreviewFrameProps) {
  const theme = useStudioStore((s) => s.theme);
  const previewOpts = useStudioStore((s) => s.previewOpts);
  const togglePreviewOpt = useStudioStore((s) => s.togglePreviewOpt);

  const canvasRef = useRef<HTMLCanvasElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const ruleRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const paint = () => drawPreviewVines(canvas, theme, stageRef.current, ruleRef.current);
    const raf = requestAnimationFrame(paint);
    const ro = new ResizeObserver(paint);
    ro.observe(canvas);
    if (stageRef.current) ro.observe(stageRef.current);
    return () => {
      cancelAnimationFrame(raf);
      ro.disconnect();
    };
  }, [theme, title, description]);

  return (
    <section className="flex-1 min-w-0 relative flex flex-col items-center justify-between px-4 py-2 overflow-hidden">
      <canvas
        ref={canvasRef}
        aria-hidden="true"
        className="absolute inset-0 w-full h-full pointer-events-none z-0"
      />

      {/* Liquid-glass 3D Stage */}
      <div
        ref={stageRef}
        className="glass-stage w-full flex-1 min-h-[220px] max-w-[680px] mt-4 mb-2 relative z-10"
      >
        <ModelViewport3D
          glbBuffer={glbBuffer}
          animationGlbBuffer={animationGlbBuffer}
          animationControl={animationControl}
          onAnimationFrame={onAnimationFrame}
          equipmentGizmo={equipmentGizmo}
          loading={loading}
          error={error}
          emptyLabel={emptyLabel}
          options={previewOpts}
          hiddenMeshes={hiddenMeshes}
          cameraYawDeg={cameraYawDeg}
          cameraPitchDeg={cameraPitchDeg}
        />
        {badge && (
          <div
            className="absolute top-3.5 left-4 text-[11px] px-2.5 py-0.5 rounded-full pointer-events-none"
            style={{
              background: "rgba(0,0,0,0.48)",
              color: "var(--muted)",
              border: "1px solid rgba(255,255,255,0.12)",
            }}
          >
            {badge}
          </div>
        )}
      </div>

      {/* Title + Curled Gold Rule + Description */}
      <div className="relative z-10 text-center w-full max-w-[540px] shrink-0">
        <h1 className="text-[22px] font-bold leading-tight truncate" style={{ color: "var(--text)" }}>
          {title}
        </h1>
        <div ref={ruleRef} className="h-[16px] w-full my-0.5" />
        <p className="text-[12px] leading-snug line-clamp-2 whitespace-pre-line" style={{ color: "var(--muted)" }}>
          {description}
        </p>
        {topSlot && <div className="mt-1.5 flex justify-center">{topSlot}</div>}
      </div>

      {/* Optional Playback Bar + Display Toggles + Hints */}
      <div className="relative z-10 w-full flex flex-col items-center gap-1.5 mt-1.5 shrink-0">
        {bottomSlot}
        <div className="flex flex-wrap items-center justify-center gap-1.5 text-[11.5px]">
          {TOGGLE_ITEMS.map(({ key, label }) => {
            const on = previewOpts[key];
            return (
              <button
                key={key}
                type="button"
                onClick={() => togglePreviewOpt(key)}
                className="inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded cursor-pointer transition"
                style={{
                  background: "var(--surface)",
                  border: `1px solid ${on ? "var(--accent)" : "var(--border)"}`,
                  color: on ? "var(--text)" : "var(--muted)",
                }}
              >
                <span
                  className="w-2 h-2 rounded-full"
                  style={{ background: on ? "var(--accent)" : "var(--border)" }}
                />
                {label}
              </button>
            );
          })}
        </div>
        <div className="text-[10.5px]" style={{ color: "var(--muted)" }}>
          Drag: rotate · Right-drag: pan · Scroll: zoom · Double-click / F: frame
        </div>
      </div>
    </section>
  );
}
