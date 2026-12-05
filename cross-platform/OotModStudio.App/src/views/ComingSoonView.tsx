import { SidePanel } from "../components/shell/SidePanel";
import type { TopTab } from "../lib/types";
import { useStudioStore } from "../store/studioStore";

const ROADMAP: Record<string, { milestone: string; summary: string; bullets: string[] }> = {
  Items: {
    milestone: "M2",
    summary: "Browse weapons, shields, masks & equipment, preview attachments, and run custom item imports.",
    bullets: ["Item catalog & 3D preview", "Equipment attachment gizmo editor", "Item model swap & custom GLB/FBX import"],
  },
  Audio: {
    milestone: "M3",
    summary: "Audition BARS/BWAV sound banks with Web Audio API and swap character voices or SFX per mod.",
    bullets: ["Singleton Web Audio API deck (loop, seek, pause)", "Character-scoped & global sound browser", "One-click voice & cue swaps"],
  },
  Schedules: {
    milestone: "M3",
    summary: "Edit NPC day schedules, dialogue lines, and preview authentic Switch 2 dialogue boxes on HTML5 Canvas.",
    bullets: ["Day sheet & location slots", "Quoted search & replace across MSBT lines", "Canvas TextBox preview using unwrapped game .otf fonts"],
  },
  Files: {
    milestone: "M4",
    summary: "Inspect the Switch 2 .nup dump tree, extract files selectively, browse Models, and manage mod backups.",
    bullets: ["NUP package & folder tree with search", "Working-mod file list with backup history & revert", "One-click GLB export for Blender"],
  },
};

export function ComingSoonView({ tab }: { tab: TopTab }) {
  const info = ROADMAP[tab];
  const setActiveTab = useStudioStore((s) => s.setActiveTab);

  return (
    <div className="flex-1 min-h-0 flex items-center justify-center p-6">
      <SidePanel title={`${tab} · Planned for ${info?.milestone ?? "Upcoming"}`} className="w-full max-w-[560px]">
        <div className="space-y-3 text-xs leading-relaxed">
          <p style={{ color: "var(--text)" }}>{info?.summary}</p>
          <ul className="space-y-1.5 pl-4 list-disc" style={{ color: "var(--muted)" }}>
            {(info?.bullets ?? []).map((b) => (
              <li key={b}>{b}</li>
            ))}
          </ul>
          <div className="pt-2 flex gap-2">
            <button type="button" onClick={() => setActiveTab("Mods")} className="slab-btn primary">
              Back to Mods
            </button>
            <button type="button" onClick={() => setActiveTab("Characters")} className="slab-btn">
              Open 3D Characters
            </button>
          </div>
        </div>
      </SidePanel>
    </div>
  );
}
