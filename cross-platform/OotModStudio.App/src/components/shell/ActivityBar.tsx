import { ChevronDown, ChevronRight, X } from "lucide-react";
import type { SidecarConnection } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

interface ActivityBarProps {
  connection: SidecarConnection | null;
  onCancelJob: (jobId: string) => void;
}

export function ActivityBar({ connection, onCancelJob }: ActivityBarProps) {
  const open = useStudioStore((s) => s.activityOpen);
  const toggle = useStudioStore((s) => s.toggleActivity);
  const logs = useStudioStore((s) => s.logs);
  const activeJobs = useStudioStore((s) => s.activeJobs);

  const running = Object.values(activeJobs);
  const primary = running[0];
  const lastLog = logs[logs.length - 1];

  return (
    <div
      className="shrink-0 z-20 flex flex-col border-t"
      style={{
        borderColor: "var(--border)",
        background: "color-mix(in srgb, var(--surface) 92%, transparent)",
      }}
    >
      {/* One-line collapsed bar */}
      <div className="h-[30px] px-3.5 flex items-center justify-between gap-3 text-[12px]">
        <button
          type="button"
          onClick={() => toggle()}
          className="flex items-center gap-1.5 font-bold cursor-pointer shrink-0"
          style={{ color: "var(--gold)" }}
        >
          {open ? <ChevronDown size={14} /> : <ChevronRight size={14} />}
          <span>Activity</span>
          {logs.length > 0 && (
            <span className="text-[11px] font-normal" style={{ color: "var(--muted)" }}>
              ({logs.length})
            </span>
          )}
        </button>

        <div className="flex-1 min-w-0 flex items-center gap-3">
          {primary ? (
            <>
              <span className="truncate" style={{ color: "var(--text)" }}>
                {primary.title}
                {primary.detail ? ` — ${primary.detail}` : ""}
              </span>
              <div className="magic-meter-track w-40 shrink-0">
                {primary.fraction == null ? (
                  <div className="magic-meter-indeterminate" />
                ) : (
                  <div
                    className="magic-meter-fill"
                    style={{ width: `${Math.round(primary.fraction * 100)}%` }}
                  />
                )}
              </div>
              {primary.cancellable && (
                <button
                  type="button"
                  onClick={() => onCancelJob(primary.jobId)}
                  className="slab-btn !py-0.5 !px-2 !text-[11px]"
                >
                  <X size={11} /> Cancel
                </button>
              )}
            </>
          ) : (
            <span className="truncate" style={{ color: "var(--muted)" }}>
              {lastLog
                ? lastLog.text
                : connection
                  ? `Sidecar connected on 127.0.0.1:${connection.port} (${connection.platform})`
                  : "Connecting to OotModStudio.Server…"}
            </span>
          )}
        </div>

        <span className="text-[11px] shrink-0 hidden md:inline" style={{ color: "var(--muted)" }}>
          {connection ? `v1 · PID ${connection.pid}` : "Starting…"}
        </span>
      </div>

      {/* Expandable drawer */}
      {open && (
        <div
          className="h-[190px] border-t px-3.5 py-2 flex flex-col gap-2 overflow-hidden"
          style={{ borderColor: "var(--border)", background: "var(--back)" }}
        >
          {running.length > 0 && (
            <div className="space-y-1.5 shrink-0">
              {running.map((job) => (
                <div key={job.jobId} className="flex items-center gap-3 text-xs">
                  <span className="font-semibold w-44 truncate" style={{ color: "var(--gold)" }}>
                    {job.title}
                  </span>
                  <div className="magic-meter-track flex-1">
                    {job.fraction == null ? (
                      <div className="magic-meter-indeterminate" />
                    ) : (
                      <div
                        className="magic-meter-fill"
                        style={{ width: `${Math.round(job.fraction * 100)}%` }}
                      />
                    )}
                  </div>
                  <span className="w-48 truncate text-[11px]" style={{ color: "var(--muted)" }}>
                    {job.detail}
                  </span>
                  {job.cancellable && (
                    <button
                      type="button"
                      onClick={() => onCancelJob(job.jobId)}
                      className="slab-btn !py-0.5 !px-2 !text-[11px]"
                    >
                      Cancel
                    </button>
                  )}
                </div>
              ))}
            </div>
          )}

          <div className="flex-1 overflow-y-auto font-mono text-[11.5px] leading-relaxed space-y-0.5">
            {logs.length === 0 ? (
              <div style={{ color: "var(--muted)" }}>No activity yet.</div>
            ) : (
              logs.map((entry) => {
                const col =
                  entry.tone === "bad"
                    ? "var(--bad)"
                    : entry.tone === "warn"
                      ? "var(--warn)"
                      : entry.tone === "good"
                        ? "var(--good)"
                        : "var(--text)";
                return (
                  <div key={entry.id} className="flex gap-2">
                    <span className="shrink-0" style={{ color: "var(--muted)" }}>
                      [{entry.ts}]
                    </span>
                    <span style={{ color: col }}>{entry.text}</span>
                  </div>
                );
              })
            )}
          </div>
        </div>
      )}
    </div>
  );
}
