import { X } from "lucide-react";
import { useStudioStore } from "../../store/studioStore";

interface ToastStackProps {
  onUndo: (token: string) => void;
}

export function ToastStack({ onUndo }: ToastStackProps) {
  const toasts = useStudioStore((s) => s.toasts);
  const dismiss = useStudioStore((s) => s.dismissToast);

  if (toasts.length === 0) return null;

  return (
    <div className="fixed bottom-10 right-4 z-50 flex flex-col gap-2 max-w-[380px]">
      {toasts.map((t) => {
        const barColor =
          t.tone === "good"
            ? "var(--good)"
            : t.tone === "warn"
              ? "var(--warn)"
              : t.tone === "bad"
                ? "var(--bad)"
                : "var(--gold)";
        return (
          <div
            key={t.id}
            className="rounded px-3 py-2.5 text-xs flex items-center justify-between gap-3 shadow-xl"
            style={{
              background: "var(--surface)",
              border: "1px solid var(--border)",
              borderLeft: `4px solid ${barColor}`,
              color: "var(--text)",
            }}
          >
            <span className="leading-snug">{t.text}</span>
            <div className="flex items-center gap-2 shrink-0">
              {t.undoToken && (
                <button
                  type="button"
                  onClick={() => {
                    onUndo(t.undoToken!);
                    dismiss(t.id);
                  }}
                  className="font-bold underline cursor-pointer"
                  style={{ color: "var(--gold)" }}
                >
                  Undo
                </button>
              )}
              <button
                type="button"
                onClick={() => dismiss(t.id)}
                className="opacity-70 hover:opacity-100 cursor-pointer"
                aria-label="Dismiss"
              >
                <X size={13} />
              </button>
            </div>
          </div>
        );
      })}
    </div>
  );
}
