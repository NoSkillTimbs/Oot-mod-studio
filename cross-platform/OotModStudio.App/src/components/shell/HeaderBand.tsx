import { Search, Settings } from "lucide-react";
import type { TopTab } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

const NAV_TABS: { id: TopTab; label: string; m1?: boolean }[] = [
  { id: "Mods", label: "Mods", m1: true },
  { id: "Characters", label: "Characters", m1: true },
  { id: "Items", label: "Items" },
  { id: "Audio", label: "Audio" },
  { id: "Schedules", label: "Schedules" },
  { id: "Files", label: "Files" },
];

interface HeaderBandProps {
  onOpenCommandPalette?: () => void;
}

/**
 * Approved Option A: Integrated Overlay Header (`titleBarStyle: "Overlay"`).
 * macOS traffic lights nest cleanly inside the left 76px safe-inset of the 52px carved metallic BandStops bar.
 */
export function HeaderBand({ onOpenCommandPalette }: HeaderBandProps) {
  const activeTab = useStudioStore((s) => s.activeTab);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);

  return (
    <header
      className="carved-band h-[52px] pl-[82px] pr-3.5 justify-between items-center z-20"
      data-tauri-drag-region
    >
      {/* Left: Triforce Emblem + Compact Brand (after macOS traffic lights inset) */}
      <div className="flex items-center gap-2 band-text shrink-0" data-tauri-drag-region>
        <span
          className="inline-flex items-center justify-center w-6 h-6 rounded-md pointer-events-none"
          style={{
            background: "rgba(0,0,0,0.22)",
            border: "1px solid rgba(255,255,255,0.22)",
          }}
        >
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none">
            <polygon points="12,2.5 17.3,11.5 6.7,11.5" fill="currentColor" />
            <polygon points="6.7,12.5 12,21.5 1.4,21.5" fill="currentColor" />
            <polygon points="17.3,12.5 22.6,21.5 12,21.5" fill="currentColor" />
          </svg>
        </span>
        <span className="text-[11.5px] font-bold tracking-[0.09em] hidden xl:inline pointer-events-none">
          OOT MOD STUDIO
        </span>
      </div>

      {/* Center: Section Tabs with Recessed Active Well */}
      <nav className="flex items-stretch h-full" aria-label="Sections">
        {NAV_TABS.map((t, idx) => (
          <button
            key={t.id}
            type="button"
            onClick={() => setActiveTab(t.id)}
            title={`${t.label} (⌘${idx + 1})${t.m1 ? "" : " — planned in M2–M4"}`}
            className={`band-tab ${activeTab === t.id ? "active" : ""}`}
          >
            {t.label}
          </button>
        ))}
      </nav>

      {/* Right: Search + Settings Gear + Sunk GameButton Pill */}
      <div className="flex items-center gap-2 shrink-0">
        <button
          type="button"
          onClick={onOpenCommandPalette}
          title="Search & commands (⌘K)"
          className="w-8 h-8 rounded-full flex items-center justify-center band-text cursor-pointer hover:bg-black/15"
        >
          <Search size={15} />
        </button>

        <button
          type="button"
          onClick={() => setActiveTab("Settings")}
          title="Settings (⌘7)"
          className={`band-tab !px-2.5 h-full ${activeTab === "Settings" ? "active" : ""}`}
        >
          <Settings size={16} />
        </button>

        <button
          type="button"
          onClick={() => setActiveTab("Settings")}
          className="game-btn"
          title="Switch 2 Ocarina of Time Remake"
        >
          <div>
            <div className="text-[11.5px] font-bold" style={{ color: "var(--gold)" }}>
              Ocarina of Time
            </div>
            <div className="text-[10px]" style={{ color: "var(--muted)" }}>
              Switch 2 · Ryujinx
            </div>
          </div>
          <span className="text-[11px]" style={{ color: "var(--muted)" }}>
            ▾
          </span>
        </button>
      </div>
    </header>
  );
}
