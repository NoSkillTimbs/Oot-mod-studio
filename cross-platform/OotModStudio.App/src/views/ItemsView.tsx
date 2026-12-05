import { useEffect, useMemo, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { FileUp, RefreshCw, Search } from "lucide-react";
import type { SidecarApi } from "../lib/api";
import type { ModDto } from "../lib/types";
import { useStudioStore } from "../store/studioStore";
import { PreviewFrame } from "../components/preview/PreviewFrame";
import { SidePanel } from "../components/shell/SidePanel";
import { SwapPanelSection } from "../components/catalog/SwapPanelSection";

type ItemRightTab = "Inspector" | "Swap";
type ItemKindFilter = "All" | "Item" | "Weapon" | "Equipment";

interface ItemsViewProps {
  api: SidecarApi;
  workingMod: ModDto | null;
  onOpenImport: (opts: { sourcePath?: string; targetRomfsPath?: string }) => void;
}

const KIND_FILTERS: ItemKindFilter[] = ["All", "Item", "Weapon", "Equipment"];

export function ItemsView({ api, workingMod, onOpenImport }: ItemsViewProps) {
  const selectedItemId = useStudioStore((s) => s.selectedItemId);
  const setSelectedItemId = useStudioStore((s) => s.setSelectedItemId);
  const previewOpts = useStudioStore((s) => s.previewOpts);
  const liveCatalogState = useStudioStore((s) => s.catalogState);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);

  const [query, setQuery] = useState("");
  const [kindFilter, setKindFilter] = useState<ItemKindFilter>("All");
  const [slotFilter, setSlotFilter] = useState("All");
  const [scope, setScope] = useState<"loadorder" | "game">("loadorder");
  const [hiddenParts, setHiddenParts] = useState<Set<string>>(new Set());
  const [rightTab, setRightTab] = useState<ItemRightTab>("Inspector");

  const { data: catalogRes, refetch } = useQuery({
    queryKey: ["catalog", "items", kindFilter, query],
    queryFn: () =>
      api.getCatalog({
        q: query.trim() || undefined,
        kind: kindFilter === "All" ? undefined : kindFilter,
        limit: 600,
        load: true,
      }),
    refetchInterval: (q) => {
      const st = q.state.data?.state?.state;
      return st === "loading" || st === "unloaded" ? 1500 : false;
    },
  });

  const catState = liveCatalogState ?? catalogRes?.state ?? null;

  const nonCharacterEntries = useMemo(() => {
    const raw = catalogRes?.entries ?? [];
    if (kindFilter !== "All") return raw;
    const filtered = raw.filter((e) => e.kind.toLowerCase() !== "character");
    return filtered.length > 0 ? filtered : raw;
  }, [catalogRes, kindFilter]);

  const slots = useMemo(() => {
    const set = new Set<string>(["All"]);
    if (catalogRes?.slots && catalogRes.slots.length > 0) {
      for (const s of catalogRes.slots) if (s) set.add(s);
    }
    for (const e of nonCharacterEntries) {
      if (e.slot) set.add(e.slot);
      else if (e.category) set.add(e.category);
    }
    return Array.from(set).slice(0, 10);
  }, [catalogRes, nonCharacterEntries]);

  const entries = useMemo(() => {
    if (slotFilter === "All") return nonCharacterEntries;
    return nonCharacterEntries.filter(
      (e) => (e.slot || e.category).toLowerCase() === slotFilter.toLowerCase(),
    );
  }, [nonCharacterEntries, slotFilter]);

  const selectedEntry = useMemo(() => {
    if (entries.length === 0) return null;
    return entries.find((e) => e.id === selectedItemId) ?? entries[0];
  }, [entries, selectedItemId]);

  useEffect(() => {
    if (selectedEntry && selectedEntry.id !== selectedItemId) {
      setSelectedItemId(selectedEntry.id);
    }
  }, [selectedEntry, selectedItemId, setSelectedItemId]);

  useEffect(() => {
    setHiddenParts(new Set());
  }, [selectedEntry?.id]);

  const maxTexSize = previewOpts.light3d ? 1024 : 0;

  const {
    data: glbBuffer,
    isFetching: glbLoading,
    error: glbError,
  } = useQuery({
    queryKey: ["preview-glb", scope, selectedEntry?.romfsPath, maxTexSize],
    enabled: Boolean(selectedEntry?.romfsPath),
    staleTime: 120_000,
    queryFn: ({ signal }) =>
      api.fetchPreviewGlb({
        path: selectedEntry!.romfsPath,
        scope,
        maxTexSize,
        signal,
      }),
  });

  const { data: meta } = useQuery({
    queryKey: ["preview-meta", scope, selectedEntry?.romfsPath],
    enabled: Boolean(selectedEntry?.romfsPath),
    staleTime: 120_000,
    queryFn: ({ signal }) =>
      api.fetchPreviewMeta({
        path: selectedEntry!.romfsPath,
        scope,
        signal,
      }),
  });

  const hiddenMeshes = useMemo(() => {
    const out = new Set<string>();
    if (!meta) return out;
    for (const g of meta.partGroups) {
      if (hiddenParts.has(g.part)) {
        for (const m of g.meshes) out.add(m);
      }
    }
    return out;
  }, [meta, hiddenParts]);

  const targetActor = selectedEntry?.actors?.[0] ?? selectedEntry?.modelName ?? "";

  return (
    <div className="flex-1 min-h-0 flex gap-3 px-3 pb-2.5 pt-0.5">
      {/* LEFT: Items / Weapons / Equipment Catalog */}
      <SidePanel
        title="Items & Gear"
        className="w-[300px] shrink-0"
        headerRight={
          <button
            type="button"
            onClick={() => {
              void api.triggerCatalogLoad();
              void refetch();
            }}
            className="slab-btn !py-1 !px-2 !text-[11px]"
            title="Refresh item catalog"
          >
            <RefreshCw size={12} />
          </button>
        }
      >
        <div
          className="mb-2 px-2.5 py-1.5 rounded text-xs flex items-center gap-2 shrink-0"
          style={{
            background: "var(--surface)",
            border: "1px solid var(--border)",
            color: "var(--muted)",
          }}
        >
          <Search size={13} />
          <input
            type="text"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Search Master Sword, Shield, Bow…"
            className="bg-transparent outline-none flex-1 text-xs"
            style={{ color: "var(--text)" }}
          />
        </div>

        {/* Kind Filter Chips */}
        <div className="flex flex-wrap gap-1 mb-1.5 shrink-0">
          {KIND_FILTERS.map((k) => (
            <button
              key={k}
              type="button"
              onClick={() => {
                setKindFilter(k);
                setSlotFilter("All");
              }}
              className="px-2 py-0.5 rounded text-[11px] cursor-pointer"
              style={{
                background: kindFilter === k ? "var(--accent)" : "var(--surface)",
                color: kindFilter === k ? "var(--on-accent)" : "var(--muted)",
                border: `1px solid ${kindFilter === k ? "var(--accent)" : "var(--border)"}`,
                fontWeight: kindFilter === k ? 700 : 500,
              }}
            >
              {k}
            </button>
          ))}
        </div>

        {/* Slot / Category Chips */}
        {slots.length > 1 && (
          <div className="flex flex-wrap gap-1 mb-2 shrink-0">
            {slots.map((s) => (
              <button
                key={s}
                type="button"
                onClick={() => setSlotFilter(s)}
                className="px-1.5 py-0.5 rounded text-[10px] cursor-pointer"
                style={{
                  background: slotFilter === s ? "var(--surface-alt)" : "transparent",
                  color: slotFilter === s ? "var(--gold)" : "var(--muted)",
                  border: `1px solid ${slotFilter === s ? "var(--gold-solid)" : "var(--border)"}`,
                  fontWeight: slotFilter === s ? 700 : 400,
                }}
              >
                {s}
              </button>
            ))}
          </div>
        )}

        {catState?.state === "no_dump" || catState?.state === "dump_missing" ? (
          <div className="flex-1 flex flex-col items-center justify-center text-center p-4 gap-3">
            <div className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
              Configure your Switch 2 Ocarina of Time .nup dump in Settings to browse weapons,
              shields, and items.
            </div>
            <button
              type="button"
              onClick={() => setActiveTab("Settings")}
              className="slab-btn primary"
            >
              Set game dump…
            </button>
          </div>
        ) : catState?.state === "loading" ? (
          <div className="flex-1 flex flex-col items-center justify-center text-center p-4 gap-2.5">
            <div className="magic-meter-track w-48">
              <div className="magic-meter-indeterminate" />
            </div>
            <div className="text-xs" style={{ color: "var(--text)" }}>
              Indexing items &amp; weapons…
            </div>
          </div>
        ) : entries.length === 0 ? (
          <div className="flex-1 flex items-center justify-center text-center p-4 text-xs" style={{ color: "var(--muted)" }}>
            No items match the current filter.
          </div>
        ) : (
          <div className="flex-1 min-h-0 overflow-y-auto space-y-1 pr-0.5">
            {entries.map((entry) => {
              const active = selectedEntry?.id === entry.id;
              return (
                <button
                  key={entry.id}
                  type="button"
                  onClick={() => setSelectedItemId(entry.id)}
                  className="w-full text-left px-2.5 py-2 rounded transition cursor-pointer flex items-center justify-between gap-2"
                  style={{
                    background: active ? "var(--surface-alt)" : "transparent",
                    borderLeft: active ? "3px solid var(--gold-solid)" : "3px solid transparent",
                  }}
                >
                  <div className="min-w-0">
                    <div
                      className="text-xs font-bold truncate"
                      style={{ color: active ? "var(--gold)" : "var(--text)" }}
                    >
                      {entry.displayName}
                    </div>
                    <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
                      {entry.kind}
                      {entry.slot ? ` · ${entry.slot}` : entry.category ? ` · ${entry.category}` : ""} ·{" "}
                      {entry.meshCount} meshes
                    </div>
                  </div>
                </button>
              );
            })}
          </div>
        )}
      </SidePanel>

      {/* CENTER: 3D Preview Stage */}
      <PreviewFrame
        title={selectedEntry?.displayName ?? "Items & Gear"}
        description={
          selectedEntry
            ? `${selectedEntry.romfsPath}\n${selectedEntry.kind}${selectedEntry.slot ? ` · ${selectedEntry.slot}` : ""}${scope === "loadorder" ? " (with enabled mods)" : " (vanilla game)"}`
            : "Pick an item, sword, or shield on the left to inspect it in WebGL2."
        }
        badge={
          meta
            ? `${meta.stats.triangles.toLocaleString()} tris · ${meta.stats.meshes} meshes · ${meta.stats.materials} mats`
            : undefined
        }
        glbBuffer={glbBuffer ?? null}
        loading={glbLoading}
        error={glbError instanceof Error ? glbError.message : null}
        hiddenMeshes={hiddenMeshes}
        cameraYawDeg={32}
        cameraPitchDeg={14}
        topSlot={
          selectedEntry && (
            <div
              className="inline-flex rounded p-0.5 text-[11px]"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <button
                type="button"
                onClick={() => setScope("loadorder")}
                className="px-2.5 py-0.5 rounded cursor-pointer"
                style={{
                  background: scope === "loadorder" ? "var(--accent)" : "transparent",
                  color: scope === "loadorder" ? "var(--on-accent)" : "var(--muted)",
                  fontWeight: scope === "loadorder" ? 700 : 500,
                }}
              >
                With enabled mods
              </button>
              <button
                type="button"
                onClick={() => setScope("game")}
                className="px-2.5 py-0.5 rounded cursor-pointer"
                style={{
                  background: scope === "game" ? "var(--accent)" : "transparent",
                  color: scope === "game" ? "var(--on-accent)" : "var(--muted)",
                  fontWeight: scope === "game" ? 700 : 500,
                }}
              >
                Game original
              </button>
            </div>
          )
        }
      />

      {/* RIGHT: Item Inspector & Swap */}
      <SidePanel title="Item Studio" className="w-[310px] shrink-0">
        <div
          className="grid grid-cols-2 gap-0.5 p-0.5 rounded mb-2.5 text-[11px] shrink-0"
          style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
        >
          {(["Inspector", "Swap"] as const).map((t) => {
            const active = rightTab === t;
            return (
              <button
                key={t}
                type="button"
                onClick={() => setRightTab(t)}
                className="py-1 rounded cursor-pointer transition"
                style={{
                  background: active ? "var(--surface-alt)" : "transparent",
                  color: active ? "var(--gold)" : "var(--muted)",
                  borderBottom: active ? "2px solid var(--gold-solid)" : "2px solid transparent",
                  fontWeight: active ? 700 : 500,
                }}
              >
                {t}
              </button>
            );
          })}
        </div>

        {!selectedEntry ? (
          <div className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
            Select an item or weapon on the left to inspect its meshes, swap it, or replace it from
            a custom 3D file.
          </div>
        ) : rightTab === "Inspector" ? (
          !meta ? (
            <div className="text-xs" style={{ color: "var(--muted)" }}>
              Loading item metadata…
            </div>
          ) : (
            <div className="space-y-3 text-xs overflow-y-auto pr-0.5 flex-1">
              <div
                className="p-2.5 rounded space-y-1"
                style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Geometry
                </div>
                <div className="grid grid-cols-2 gap-y-1 text-[11.5px]">
                  <span style={{ color: "var(--muted)" }}>Kind</span>
                  <span className="text-right font-semibold">{selectedEntry.kind}</span>
                  {selectedEntry.slot && (
                    <>
                      <span style={{ color: "var(--muted)" }}>Slot</span>
                      <span className="text-right font-semibold">{selectedEntry.slot}</span>
                    </>
                  )}
                  <span style={{ color: "var(--muted)" }}>Triangles</span>
                  <span className="text-right font-semibold">
                    {meta.stats.triangles.toLocaleString()}
                  </span>
                  <span style={{ color: "var(--muted)" }}>Vertices</span>
                  <span className="text-right font-semibold">
                    {meta.stats.vertices.toLocaleString()}
                  </span>
                  <span style={{ color: "var(--muted)" }}>Bones</span>
                  <span className="text-right font-semibold">{meta.stats.bones}</span>
                  <span style={{ color: "var(--muted)" }}>Materials</span>
                  <span className="text-right font-semibold">{meta.stats.materials}</span>
                </div>
              </div>

              {meta.partGroups.length > 0 && (
                <div
                  className="p-2.5 rounded space-y-1.5"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                    Visible Parts ({meta.partGroups.length})
                  </div>
                  <div className="max-h-[220px] overflow-y-auto space-y-1 pr-1">
                    {meta.partGroups.map((g) => {
                      const checked = !hiddenParts.has(g.part);
                      return (
                        <label
                          key={g.part}
                          className="flex items-center justify-between gap-2 py-0.5 cursor-pointer text-[11.5px]"
                        >
                          <span className="truncate">{g.part}</span>
                          <input
                            type="checkbox"
                            checked={checked}
                            onChange={() =>
                              setHiddenParts((prev) => {
                                const next = new Set(prev);
                                if (next.has(g.part)) next.delete(g.part);
                                else next.add(g.part);
                                return next;
                              })
                            }
                            className="accent-[#10a5a0] cursor-pointer"
                          />
                        </label>
                      );
                    })}
                  </div>
                </div>
              )}

              <button
                type="button"
                onClick={() => onOpenImport({ targetRomfsPath: selectedEntry.romfsPath })}
                className="slab-btn primary w-full !py-1.5 !text-[11.5px]"
              >
                <FileUp size={12} /> Import custom 3D item…
              </button>
            </div>
          )
        ) : (
          <SwapPanelSection
            api={api}
            targetActor={targetActor}
            targetRomfsPath={selectedEntry.romfsPath}
            workingMod={workingMod}
            onOpenImport={onOpenImport}
          />
        )}
      </SidePanel>
    </div>
  );
}
