import { useEffect, useRef, type ReactNode } from "react";
import { drawSidePanelOrnaments } from "../../lib/ornaments";
import { useStudioStore } from "../../store/studioStore";

interface SidePanelProps {
  title: string;
  headerRight?: ReactNode;
  className?: string;
  children: ReactNode;
}

export function SidePanel({ title, headerRight, className = "", children }: SidePanelProps) {
  const theme = useStudioStore((s) => s.theme);
  const canvasRef = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const paint = () => drawSidePanelOrnaments(canvas, theme, 44);
    paint();
    const ro = new ResizeObserver(paint);
    ro.observe(canvas);
    return () => ro.disconnect();
  }, [theme]);

  return (
    <aside className={`side-panel p-3.5 ${className}`}>
      <canvas
        ref={canvasRef}
        aria-hidden="true"
        className="absolute inset-0 w-full h-full pointer-events-none z-0"
      />
      <div className="relative z-10 flex items-center justify-between pb-3.5 shrink-0">
        <h2
          className="text-[15.5px] font-bold tracking-wide truncate"
          style={{ color: "var(--gold)" }}
        >
          {title}
        </h2>
        {headerRight && <div className="flex items-center gap-1.5 shrink-0">{headerRight}</div>}
      </div>
      <div className="relative z-10 flex-1 min-h-0 flex flex-col overflow-hidden">
        {children}
      </div>
    </aside>
  );
}
