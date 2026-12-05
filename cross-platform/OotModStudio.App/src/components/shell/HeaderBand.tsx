import { useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { Check, Search, Settings } from "lucide-react";
import type { GameModeDto, TopTab } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

const NAV_TABS: { id: TopTab; label: string }[] = [
  { id: "Mods", label: "Mods" },
  { id: "Characters", label: "Characters" },
  { id: "Items", label: "Items" },
  { id: "Audio", label: "Audio" },
  { id: "Schedules", label: "Schedules" },
  { id: "Files", label: "Files" },
];

const GAME_NAME_MAP: Record<string, string> = {
  OcarinaOfTime: "Ocarina of Time",
  MajorasMask: "Majora's Mask",
  OcarinaOfTime3D: "Ocarina of Time 3D",
  MajorasMask3D: "Majora's Mask 3D",
};

const PLATFORM_NAME_MAP: Record<string, string> = {
  Switch2: "Switch 2",
  Switch: "Switch",
  N64: "Nintendo 64",
  Ctr: "Nintendo 3DS",
  "3DS": "Nintendo 3DS",
};

function formatGameLabel(raw?: string | null): string {
  if (!raw) return "Ocarina of Time";
  if (GAME_NAME_MAP[raw]) return GAME_NAME_MAP[raw];
  return raw.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/([A-Za-z])(\d)/g, "$1 $2");
}

function formatPlatformLabel(raw?: string | null): string {
  if (!raw) return "Switch 2";
  if (PLATFORM_NAME_MAP[raw]) return PLATFORM_NAME_MAP[raw];
  return raw.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/([A-Za-z])(\d)/g, "$1 $2");
}

interface HeaderBandProps {
  onOpenCommandPalette?: () => void;
  gameModes?: GameModeDto[];
  currentModeId?: string;
  onSelectGameMode?: (modeId: string) => void;
}

/**
 * Approved Option A: Integrated Overlay Header (`titleBarStyle: "Overlay"`).
 * macOS traffic lights nest cleanly inside the left 76px safe-inset of the 52px carved metallic BandStops bar.
 */
export function HeaderBand({
  onOpenCommandPalette,
  gameModes = [],
  currentModeId,
  onSelectGameMode,
}: HeaderBandProps) {
  const activeTab = useStudioStore((s) => s.activeTab);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);

  const [modeMenuOpen, setModeMenuOpen] = useState(false);
  const [menuPos, setMenuPos] = useState<{ top: number; right: number }>({ top: 56, right: 14 });
  const btnRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!modeMenuOpen) return;
    if (btnRef.current) {
      const r = btnRef.current.getBoundingClientRect();
      setMenuPos({
        top: Math.round(r.bottom + 6),
        right: Math.max(10, Math.round(window.innerWidth - r.right)),
      });
    }
    const onDocClick = (e: MouseEvent) => {
      const target = e.target as Node;
      if (
        menuRef.current &&
        !menuRef.current.contains(target) &&
        btnRef.current &&
        !btnRef.current.contains(target)
      ) {
        setModeMenuOpen(false);
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") setModeMenuOpen(false);
    };
    document.addEventListener("mousedown", onDocClick);
    window.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDocClick);
      window.removeEventListener("keydown", onKey);
    };
  }, [modeMenuOpen]);

  const currentMode =
    gameModes.find((m) => m.id === currentModeId || m.isCurrent) ?? gameModes[0] ?? null;

  return (
    <header
      className="carved-band h-[52px] pl-[82px] pr-3.5 justify-between items-center z-30"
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
            title={`${t.label} (⌘${idx + 1})`}
            className={`band-tab ${activeTab === t.id ? "active" : ""}`}
          >
            {t.label}
          </button>
        ))}
      </nav>

      {/* Right: Search + Settings Gear + Interactive Sunk GameButton Mode Switcher */}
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

        <div className="relative">
          <button
            ref={btnRef}
            type="button"
            onClick={() => setModeMenuOpen((v) => !v)}
            className="game-btn"
            aria-expanded={modeMenuOpen}
            aria-haspopup="menu"
            title="Switch game mode (Switch 2 / 3DS / N64)"
          >
            <div className="text-left">
              <div className="text-[11.5px] font-bold leading-tight" style={{ color: "var(--gold)" }}>
                {formatGameLabel(currentMode?.game)}
              </div>
              <div className="text-[10px] leading-tight" style={{ color: "var(--muted)" }}>
                {formatPlatformLabel(currentMode?.platform)}
              </div>
            </div>
            <span className="text-[11px]" style={{ color: "var(--muted)" }}>
              ▾
            </span>
          </button>

          {modeMenuOpen &&
            createPortal(
              <div
                ref={menuRef}
                role="menu"
                className="fixed w-[312px] rounded-lg p-2 space-y-1.5"
                style={{
                  top: `${menuPos.top}px`,
                  right: `${menuPos.right}px`,
                  zIndex: 9999,
                  background: "var(--back)",
                  border: "1.5px solid var(--gold-solid)",
                  color: "var(--text)",
                  boxShadow: "0 18px 44px rgba(0, 0, 0, 0.72), 0 0 0 1px rgba(0, 0, 0, 0.45)",
                }}
              >
                <div
                  className="px-2 py-1 text-[10.5px] font-bold uppercase tracking-wide border-b"
                  style={{ color: "var(--gold)", borderColor: "var(--border)" }}
                >
                  Game Target Mode
                </div>
                {gameModes.length === 0 ? (
                  <div className="px-2 py-2 text-xs" style={{ color: "var(--muted)" }}>
                    Ocarina of Time · Switch 2 (default)
                  </div>
                ) : (
                  gameModes.map((m) => {
                    const active = m.id === (currentMode?.id ?? currentModeId);
                    return (
                      <button
                        key={m.id}
                        type="button"
                        role="menuitem"
                        onClick={() => {
                          setModeMenuOpen(false);
                          if (!active) onSelectGameMode?.(m.id);
                        }}
                        className="w-full text-left px-2.5 py-2 rounded cursor-pointer transition flex items-start justify-between gap-2"
                        style={{
                          background: active ? "var(--surface-alt)" : "var(--surface)",
                          border: `1px solid ${active ? "var(--gold-solid)" : "var(--border)"}`,
                        }}
                      >
                        <div className="min-w-0">
                          <div
                            className="text-xs font-bold flex items-center gap-1.5"
                            style={{ color: active ? "var(--gold)" : "var(--text)" }}
                          >
                            <span>{m.title || formatGameLabel(m.game)}</span>
                            <span
                              className="px-1.5 py-0.2 rounded text-[9.5px] font-normal shrink-0"
                              style={{
                                background: "var(--back)",
                                color: "var(--muted)",
                                border: "1px solid var(--border)",
                              }}
                            >
                              {formatPlatformLabel(m.platform)}
                            </span>
                          </div>
                          <div
                            className="text-[10.5px] leading-snug mt-0.5 line-clamp-2"
                            style={{ color: "var(--muted)" }}
                          >
                            {m.description}
                          </div>
                        </div>
                        {active && (
                          <Check size={14} className="shrink-0 mt-0.5" style={{ color: "var(--good)" }} />
                        )}
                      </button>
                    );
                  })
                )}
              </div>,
              document.body,
            )}
        </div>
      </div>
    </header>
  );
}
