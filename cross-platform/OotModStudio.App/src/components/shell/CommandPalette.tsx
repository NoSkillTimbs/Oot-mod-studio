import { useEffect, useMemo, useState } from "react";
import { Search } from "lucide-react";
import type { ModDto, TopTab } from "../../lib/types";
import { useStudioStore } from "../../store/studioStore";

interface CommandPaletteProps {
  open: boolean;
  onClose: () => void;
  mods: ModDto[];
  onInstallNow: () => void;
  onSwitchTheme: (theme: "hyrule" | "dark") => void;
}

interface PaletteEntry {
  id: string;
  label: string;
  group: string;
  shortcut?: string;
  run: () => void;
}

export function CommandPalette({
  open,
  onClose,
  mods,
  onInstallNow,
  onSwitchTheme,
}: CommandPaletteProps) {
  const [q, setQ] = useState("");
  const [cursor, setCursor] = useState(0);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);
  const setSelectedModId = useStudioStore((s) => s.setSelectedModId);
  const toggleActivity = useStudioStore((s) => s.toggleActivity);

  useEffect(() => {
    if (open) {
      setQ("");
      setCursor(0);
    }
  }, [open]);

  const items = useMemo<PaletteEntry[]>(() => {
    const tabs: TopTab[] = ["Mods", "Characters", "Items", "Audio", "Schedules", "Files", "Settings"];
    const base: PaletteEntry[] = [
      ...tabs.map((t, idx) => ({
        id: `tab-${t}`,
        label: t,
        group: "Section",
        shortcut: `⌘${idx + 1}`,
        run: () => setActiveTab(t),
      })),
      { id: "cmd-install", label: "Install changes", group: "Command", shortcut: "⌘I", run: onInstallNow },
      { id: "cmd-activity", label: "Toggle Activity log", group: "Command", run: () => toggleActivity() },
      { id: "theme-hyrule", label: "Theme: Hyrule (Carved Wood & Gold)", group: "Appearance", run: () => onSwitchTheme("hyrule") },
      { id: "theme-dark", label: "Theme: Dark (File-Select Sky)", group: "Appearance", run: () => onSwitchTheme("dark") },
      ...mods.map((m) => ({
        id: `mod-${m.id}`,
        label: m.name,
        group: m.enabled ? "Mod · On" : "Mod · Off",
        run: () => {
          setSelectedModId(m.id);
          setActiveTab("Mods");
        },
      })),
    ];

    const needle = q.trim().toLowerCase();
    if (!needle) return base.slice(0, 14);
    return base
      .filter((x) => x.label.toLowerCase().includes(needle) || x.group.toLowerCase().includes(needle))
      .slice(0, 16);
  }, [q, mods, setActiveTab, setSelectedModId, toggleActivity, onInstallNow, onSwitchTheme]);

  if (!open) return null;

  const runSelected = (item?: PaletteEntry) => {
    const target = item ?? items[cursor];
    if (!target) return;
    target.run();
    onClose();
  };

  return (
    <div
      className="fixed inset-0 z-50 flex items-start justify-center pt-16 bg-black/55 backdrop-blur-[2px]"
      onClick={onClose}
    >
      <div
        className="w-full max-w-[520px] rounded-lg overflow-hidden shadow-2xl"
        style={{ background: "var(--surface)", border: "1px solid var(--gold-solid)" }}
        onClick={(e) => e.stopPropagation()}
      >
        <div className="flex items-center gap-2.5 px-3.5 py-2.5 border-b" style={{ borderColor: "var(--border)" }}>
          <Search size={15} style={{ color: "var(--gold)" }} />
          <input
            type="text"
            autoFocus
            value={q}
            onChange={(e) => {
              setQ(e.target.value);
              setCursor(0);
            }}
            onKeyDown={(e) => {
              if (e.key === "Escape") onClose();
              else if (e.key === "ArrowDown") {
                e.preventDefault();
                setCursor((c) => Math.min(items.length - 1, c + 1));
              } else if (e.key === "ArrowUp") {
                e.preventDefault();
                setCursor((c) => Math.max(0, c - 1));
              } else if (e.key === "Enter") {
                e.preventDefault();
                runSelected();
              }
            }}
            placeholder="Search tabs, mods, or commands…"
            className="flex-1 bg-transparent outline-none text-sm"
            style={{ color: "var(--text)" }}
          />
          <kbd className="text-[11px] px-1.5 py-0.5 rounded" style={{ background: "var(--back)", color: "var(--muted)" }}>
            ESC
          </kbd>
        </div>

        <div className="max-h-[340px] overflow-y-auto py-1">
          {items.length === 0 ? (
            <div className="px-4 py-6 text-center text-xs" style={{ color: "var(--muted)" }}>
              No matching commands or mods.
            </div>
          ) : (
            items.map((item, idx) => {
              const active = idx === cursor;
              return (
                <button
                  key={item.id}
                  type="button"
                  onMouseEnter={() => setCursor(idx)}
                  onClick={() => runSelected(item)}
                  className="w-full px-3.5 py-2 text-left flex items-center justify-between text-xs cursor-pointer"
                  style={{
                    background: active ? "var(--surface-alt)" : "transparent",
                    borderLeft: active ? "3px solid var(--gold-solid)" : "3px solid transparent",
                  }}
                >
                  <div>
                    <span className="font-semibold" style={{ color: "var(--text)" }}>
                      {item.label}
                    </span>
                    <span className="ml-2 text-[11px]" style={{ color: "var(--muted)" }}>
                      {item.group}
                    </span>
                  </div>
                  {item.shortcut && (
                    <kbd className="text-[10.5px] px-1.5 py-0.5 rounded" style={{ background: "var(--back)", color: "var(--muted)" }}>
                      {item.shortcut}
                    </kbd>
                  )}
                </button>
              );
            })
          )}
        </div>
      </div>
    </div>
  );
}
