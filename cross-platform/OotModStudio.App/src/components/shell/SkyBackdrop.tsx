import { useEffect, useRef } from "react";
import { drawFileSelectSky } from "../../lib/ornaments";
import { useStudioStore } from "../../store/studioStore";

export function SkyBackdrop() {
  const theme = useStudioStore((s) => s.theme);
  const canvasRef = useRef<HTMLCanvasElement>(null);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return;
    const paint = () => drawFileSelectSky(canvas, theme);
    paint();
    const ro = new ResizeObserver(paint);
    ro.observe(canvas);
    return () => ro.disconnect();
  }, [theme]);

  return (
    <canvas
      ref={canvasRef}
      aria-hidden="true"
      className="fixed inset-0 w-full h-full pointer-events-none z-0"
    />
  );
}
