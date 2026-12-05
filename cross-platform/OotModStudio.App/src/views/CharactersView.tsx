import { useEffect, useMemo, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { RefreshCw, Search } from "lucide-react";
import type { SidecarApi } from "../lib/api";
import { useStudioStore } from "../store/studioStore";
import { PreviewFrame } from "../components/preview/PreviewFrame";
import { SidePanel } from "../components/shell/SidePanel";

interface CharactersViewProps {
  api: SidecarApi;
}

export function CharactersView({ api }: CharactersViewProps) {
  const selectedCatalogId = useStudioStore((s) => s.selectedCatalogId);
  const setSelectedCatalogId = useStudioStore((s) => s.setSelectedCatalogId);
  const previewOpts = useStudioStore((s) => s.previewOpts);
  const liveCatalogState = useStudioStore((s) => s.catalogState);
  const setActiveTab = useStudioStore((s) => s.setActiveTab);

  const [query, setQuery] = useState("");
  const [category, setCategory] = useState("All");
  const [scope, setScope] = useState<"loadorder" | "game">("loadorder");
  const [hiddenParts, setHiddenParts] = useState<Set<string>>(new Set());

  const { data: catalogRes, refetch } = useQuery({
    queryKey: ["catalog", query, category === "All" ? "" : category],
    queryFn: () =>
      api.getCatalog({
        q: query.trim() || undefined,
        category: category === "All" ? undefined : category,
        limit: 400,
        load: true,
      }),
    refetchInterval: (q) => {
      const st = q.state.data?.state?.state;
      return st === "loading" || st === "unloaded" ? 1500 : false;
    },
  });

  const catState = liveCatalogState ?? catalogRes?.state ?? null;
  const entries = catalogRes?.entries ?? [];

  const categories = useMemo(() => {
    const set = new Set<string>(["All"]);
    for (const e of entries) if (e.category) set.add(e.category);
    return Array.from(set).slice(0, 12);
  }, [entries]);

  const selectedEntry = useMemo(() => {
    if (entries.length === 0) return null;
    return entries.find((e) => e.id === selectedCatalogId) ?? entries[0];
  }, [entries, selectedCatalogId]);

  useEffect(() => {
    if (selectedEntry && selectedEntry.id !== selectedCatalogId) {
      setSelectedCatalogId(selectedEntry.id);
    }
  }, [selectedEntry, selectedCatalogId, setSelectedCatalogId]);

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

  const eyeMaterials = useMemo(
    () => (meta?.materials ?? []).filter((m) => m.eyeLayer !== "none"),
    [meta],
  );

  return (
    <div className="flex-1 min-h-0 flex gap-3 px-3 pb-2.5 pt-0.5">
      {/* LEFT: Character & Model Catalog */}
      <SidePanel
        title="Characters"
        className="w-[310px] shrink-0"
        headerRight={
          <button
            type="button"
            onClick={() => {
              void api.triggerCatalogLoad();
              void refetch();
            }}
            className="slab-btn !py-1 !px-2 !text-[11px]"
            title="Refresh catalog"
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
            placeholder="Search Link, Zelda, Malon…"
            className="bg-transparent outline-none flex-1 text-xs"
            style={{ color: "var(--text)" }}
          />
        </div>

        <div className="flex flex-wrap gap-1 mb-2 shrink-0">
          {categories.map((c) => (
            <button
              key={c}
              type="button"
              onClick={() => setCategory(c)}
              className="px-2 py-0.5 rounded text-[11px] cursor-pointer"
              style={{
                background: category === c ? "var(--accent)" : "var(--surface)",
                color: category === c ? "var(--on-accent)" : "var(--muted)",
                border: `1px solid ${category === c ? "var(--accent)" : "var(--border)"}`,
                fontWeight: category === c ? 700 : 500,
              }}
            >
              {c}
            </button>
          ))}
        </div>

        {/* Catalog List / Empty States */}
        {catState?.state === "no_dump" || catState?.state === "dump_missing" ? (
          <div className="flex-1 flex flex-col items-center justify-center text-center p-4 gap-3">
            <div className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
              {catState.state === "no_dump"
                ? "Set your Switch 2 Ocarina of Time .nup dump in Settings to browse every character and preview models."
                : "Your configured game dump path could not be found on disk."}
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
              {catState.total > 0 ? (
                <div
                  className="magic-meter-fill"
                  style={{ width: `${Math.round((catState.done / catState.total) * 100)}%` }}
                />
              ) : (
                <div className="magic-meter-indeterminate" />
              )}
            </div>
            <div className="text-xs" style={{ color: "var(--text)" }}>
              Indexing game catalog…{" "}
              {catState.total > 0 ? `${catState.done} / ${catState.total}` : ""}
            </div>
            {catState.item && (
              <div className="text-[11px] truncate max-w-full" style={{ color: "var(--muted)" }}>
                {catState.item}
              </div>
            )}
          </div>
        ) : (
          <div className="flex-1 min-h-0 overflow-y-auto space-y-1 pr-0.5">
            {entries.map((entry) => {
              const active = selectedEntry?.id === entry.id;
              return (
                <button
                  key={entry.id}
                  type="button"
                  onClick={() => setSelectedCatalogId(entry.id)}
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
                      {entry.category} · {entry.boneCount} bones · {entry.meshCount} meshes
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
        title={selectedEntry?.displayName ?? "Characters"}
        description={
          selectedEntry
            ? `${selectedEntry.romfsPath}\n${selectedEntry.category} · ${selectedEntry.kind}${scope === "loadorder" ? " (with enabled mods)" : " (vanilla game)"}`
            : "Choose a character from the catalog to preview in WebGL2."
        }
        badge={
          meta
            ? `${meta.stats.triangles.toLocaleString()} tris · ${meta.stats.bones} bones · ${eyeMaterials.length} eye layers`
            : undefined
        }
        glbBuffer={glbBuffer ?? null}
        loading={glbLoading}
        error={glbError instanceof Error ? glbError.message : null}
        hiddenMeshes={hiddenMeshes}
        topSlot={
          selectedEntry && (
            <div className="inline-flex rounded p-0.5 text-[11px]" style={{ background: "var(--surface)", border: "1px solid var(--border)" }}>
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

      {/* RIGHT: Model Stats & Parts Inspector */}
      <SidePanel title="Model Inspector" className="w-[285px] shrink-0">
        {!meta ? (
          <div className="text-xs leading-relaxed" style={{ color: "var(--muted)" }}>
            Select a character to inspect mesh stats, eye-layer shader assignments, and visible
            parts.
          </div>
        ) : (
          <div className="space-y-3 text-xs overflow-y-auto pr-0.5 flex-1">
            <div
              className="p-2.5 rounded space-y-1"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                Geometry &amp; Rig
              </div>
              <div className="grid grid-cols-2 gap-y-1 text-[11.5px]">
                <span style={{ color: "var(--muted)" }}>Triangles</span>
                <span className="text-right font-semibold">{meta.stats.triangles.toLocaleString()}</span>
                <span style={{ color: "var(--muted)" }}>Vertices</span>
                <span className="text-right font-semibold">{meta.stats.vertices.toLocaleString()}</span>
                <span style={{ color: "var(--muted)" }}>Bones</span>
                <span className="text-right font-semibold">{meta.stats.bones}</span>
                <span style={{ color: "var(--muted)" }}>Materials</span>
                <span className="text-right font-semibold">{meta.stats.materials}</span>
                <span style={{ color: "var(--muted)" }}>LOD levels</span>
                <span className="text-right font-semibold">{meta.lodCount}</span>
              </div>
            </div>

            {eyeMaterials.length > 0 && (
              <div
                className="p-2.5 rounded space-y-1"
                style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Eye Layer Shaders ({eyeMaterials.length})
                </div>
                {eyeMaterials.map((m) => (
                  <div key={m.name} className="flex items-center justify-between text-[11px]">
                    <span className="truncate">{m.name}</span>
                    <span
                      className="px-1.5 py-0.5 rounded text-[10px] font-semibold uppercase"
                      style={{ background: "var(--surface-alt)", color: "var(--good)" }}
                    >
                      {m.eyeLayer}
                    </span>
                  </div>
                ))}
              </div>
            )}

            {meta.partGroups.length > 0 && (
              <div
                className="p-2.5 rounded space-y-1.5"
                style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Visible Parts ({meta.partGroups.length})
                </div>
                <div className="max-h-[260px] overflow-y-auto space-y-1 pr-1">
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
          </div>
        )}
      </SidePanel>
    </div>
  );
}
