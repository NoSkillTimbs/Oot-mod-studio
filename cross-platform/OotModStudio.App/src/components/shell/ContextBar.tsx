import type { InstallStatusDto, ModDto, ReadinessResponse } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

interface ContextBarProps {
  mods: ModDto[];
  workingMod: ModDto | null;
  installStatus: InstallStatusDto | null;
  readiness: ReadinessResponse | null;
  onSelectWorkingMod: (id: string | null) => void;
  onInstallNow: () => void;
}

export function ContextBar({
  mods,
  workingMod,
  installStatus,
  readiness,
  onSelectWorkingMod,
  onInstallNow,
}: ContextBarProps) {
  const activeTab = useStudioStore((s) => s.activeTab);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);

  const statusState = installStatus?.state ?? "checking";
  const changes = installStatus?.changes ?? 0;

  let installLabel = "Checking…";
  let installCls = "oms-pill";
  let installAction = () => setActiveTab("Settings");

  if (statusState === "installing") {
    installLabel = "Installing…";
    installCls = "oms-pill";
    installAction = () => useStudioStore.getState().toggleActivity(true);
  } else if (statusState === "no_target") {
    installLabel = "⚠ Add your emulator";
    installCls = "oms-pill oms-pill-warn";
    installAction = () => setActiveTab("Settings");
  } else if (statusState === "failed") {
    installLabel = "✕ Install failed · Retry";
    installCls = "oms-pill oms-pill-bad";
    installAction = onInstallNow;
  } else if (statusState === "waiting" || changes > 0) {
    installLabel = `● Install ${changes} change${changes === 1 ? "" : "s"}`;
    installCls = "oms-pill oms-pill-warn font-semibold";
    installAction = onInstallNow;
  } else if (statusState === "up_to_date") {
    installLabel = "✓ Up to date";
    installCls = "oms-pill oms-pill-good font-semibold";
    installAction = onInstallNow;
  }

  const readyCount = readiness?.readyCount ?? 0;
  const totalCount = readiness?.totalCount ?? 4;
  const isReady = readiness?.ready ?? false;

  return (
    <div className="h-[38px] px-3.5 flex items-center justify-between gap-3 shrink-0 z-10">
      {/* Left: WorkingModChip + Breadcrumb */}
      <div className="flex items-center gap-2.5 min-w-0">
        <label className="oms-pill !pr-2.5">
          <span style={{ color: "var(--muted)" }}>Working on:</span>
          <select
            aria-label="Working mod"
            value={workingMod?.id ?? ""}
            onChange={(e) => onSelectWorkingMod(e.target.value || null)}
            className="bg-transparent outline-none font-bold max-w-[180px] truncate cursor-pointer"
            style={{ color: workingMod ? "var(--gold)" : "var(--warn)" }}
          >
            <option value="" style={{ background: "var(--surface)", color: "var(--text)" }}>
              No mod (ask each time)
            </option>
            {mods.map((m) => (
              <option
                key={m.id}
                value={m.id}
                style={{ background: "var(--surface)", color: "var(--text)" }}
              >
                {m.enabled ? "● " : "○ "}
                {m.name}
                {m.isImported ? " (imported)" : ""}
              </option>
            ))}
          </select>
        </label>

        <span className="text-[12px] hidden lg:inline truncate" style={{ color: "var(--muted)" }}>
          {activeTab}
          {workingMod && activeTab === "Mods" ? ` › ${workingMod.name}` : ""}
        </span>
      </div>

      {/* Right: InstallStatus Pill + Readiness Pill */}
      <div className="flex items-center gap-2 shrink-0">
        <button
          type="button"
          onClick={installAction}
          title={installStatus?.detail ?? "Install status"}
          className={installCls}
        >
          {installLabel}
        </button>

        <button
          type="button"
          onClick={() => setActiveTab("Settings")}
          className={`oms-pill font-semibold ${isReady ? "oms-pill-good" : "oms-pill-warn"}`}
          title="Setup readiness checklist"
        >
          {isReady ? "✓ Ready" : `Setup ${readyCount}/${totalCount} ▾`}
        </button>
      </div>
    </div>
  );
}
