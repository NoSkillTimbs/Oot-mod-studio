import { useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Archive,
  Box,
  CheckCircle2,
  ChevronRight,
  CopyPlus,
  Download,
  Eye,
  FileCode2,
  Folder,
  FolderOpen,
  HardDrive,
  RefreshCw,
  Search,
  ShieldCheck,
  Wrench,
} from "lucide-react";
import type { SidecarApi } from "../lib/api";
import { pickFolderDialog, revealInFileManager } from "../lib/native";
import type { FileModelDto, ModDto } from "../lib/types";
import { useStudioStore } from "../store/studioStore";
import { SidePanel } from "../components/shell/SidePanel";
import { PreviewFrame } from "../components/preview/PreviewFrame";

type FilesSubTab = "Models" | "NUP Explorer" | "Workshop";

interface FilesViewProps {
  api: SidecarApi;
  workingMod: ModDto | null;
}

const EMPTY_HIDDEN = new Set<string>();

export function FilesView({ api, workingMod }: FilesViewProps) {
  const queryClient = useQueryClient();
  const pushToast = useStudioStore((s) => s.pushToast);
  const previewOpts = useStudioStore((s) => s.previewOpts);

  const [subTab, setSubTab] = useState<FilesSubTab>("Models");

  // Models tab state
  const [modelQuery, setModelQuery] = useState("");
  const [modelGroup, setModelGroup] = useState("All");
  const [modelKind, setModelKind] = useState("All");
  const [selectedModel, setSelectedModel] = useState<FileModelDto | null>(null);
  const [busyPath, setBusyPath] = useState<string | null>(null);

  // NUP Explorer tab state
  const [pkgIdx, setPkgIdx] = useState(0);
  const [currentDir, setCurrentDir] = useState("");
  const [nupSearchInput, setNupSearchInput] = useState("");
  const [nupSearchTerm, setNupSearchTerm] = useState("");
  const [nupBusy, setNupBusy] = useState(false);

  // Workshop tab state
  const [recompressing, setRecompressing] = useState(false);

  // Queries: Models
  const { data: modelsRes, isLoading: modelsLoading, refetch: refetchModels } = useQuery({
    queryKey: ["files-models", modelQuery.trim(), modelGroup, modelKind, workingMod?.id ?? ""],
    enabled: subTab === "Models",
    staleTime: 60_000,
    queryFn: () =>
      api.getFilesModels({
        q: modelQuery.trim() || undefined,
        group: modelGroup,
        kind: modelKind,
        mod: workingMod?.id,
        limit: 250,
      }),
  });

  // Live 3D preview for selected model in Models tab
  const maxTexSize = previewOpts.light3d ? 1024 : 0;
  const {
    data: previewGlb,
    isFetching: previewLoading,
    error: previewError,
  } = useQuery({
    queryKey: ["preview-glb", "loadorder", selectedModel?.romfsPath, maxTexSize],
    enabled: subTab === "Models" && Boolean(selectedModel?.romfsPath),
    staleTime: 120_000,
    queryFn: ({ signal }) =>
      api.fetchPreviewGlb({
        path: selectedModel!.romfsPath,
        scope: "loadorder",
        maxTexSize,
        signal,
      }),
  });

  // Queries: NUP Explorer
  const { data: nupInfo, isLoading: nupInfoLoading } = useQuery({
    queryKey: ["nup-info"],
    enabled: subTab === "NUP Explorer",
    staleTime: 300_000,
    queryFn: () => api.getNupInfo(),
  });

  const { data: nupLs, isLoading: nupLsLoading } = useQuery({
    queryKey: ["nup-ls", pkgIdx, currentDir],
    enabled: subTab === "NUP Explorer" && Boolean(nupInfo?.available) && !nupSearchTerm,
    staleTime: 120_000,
    queryFn: () => api.lsNup(pkgIdx, currentDir),
  });

  const { data: nupSearchRes, isFetching: nupSearching } = useQuery({
    queryKey: ["nup-search", nupSearchTerm],
    enabled: subTab === "NUP Explorer" && Boolean(nupInfo?.available) && Boolean(nupSearchTerm),
    queryFn: () => api.searchNup(nupSearchTerm, 200),
  });

  // Queries: Workshop
  const { data: modStatus, isLoading: statusLoading, refetch: refetchStatus } = useQuery({
    queryKey: ["files-mod-status", workingMod?.id ?? ""],
    enabled: subTab === "Workshop",
    queryFn: () => api.getModFilesStatus(workingMod?.id),
  });

  const groups = useMemo(() => ["All", ...(modelsRes?.groups ?? ["Character", "Gear", "Environment"])], [modelsRes]);
  const kinds = useMemo(() => ["All", ...(modelsRes?.kinds ?? ["Model", "Animation", "Skeleton"])], [modelsRes]);

  const breadcrumbs = useMemo(() => {
    if (!currentDir) return [];
    const parts = currentDir.split("/").filter(Boolean);
    return parts.map((name, idx) => ({
      name,
      path: parts.slice(0, idx + 1).join("/"),
    }));
  }, [currentDir]);

  const handleCopyToMod = async (m: FileModelDto) => {
    if (!workingMod) {
      pushToast({ tone: "warn", text: "Pick a working mod in the top bar first." });
      return;
    }
    setBusyPath(m.romfsPath);
    try {
      const res = await api.addFilesToMod({
        romfsPaths: [m.romfsPath],
        mod: workingMod.id,
        overwrite: true,
      });
      pushToast({
        tone: "good",
        text: `Copied ${res.added.length} file(s) to "${workingMod.name}".`,
      });
      void refetchModels();
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
      void queryClient.invalidateQueries({ queryKey: ["files-mod-status"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Copy to mod failed" });
    } finally {
      setBusyPath(null);
    }
  };

  const handleExtractSubtree = async (opts: {
    mode: "subtree" | "single";
    subtree?: string;
    fileIndex?: number;
    label: string;
  }) => {
    const dest = await pickFolderDialog(`Extract "${opts.label}" to folder`);
    if (!dest) return;
    setNupBusy(true);
    try {
      await api.extractNup({
        mode: opts.mode,
        package: pkgIdx,
        subtree: opts.subtree,
        fileIndex: opts.fileIndex,
        destination: dest,
      });
      pushToast({ tone: "info", text: `Extracting ${opts.label} to ${dest}…` });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Extraction failed" });
    } finally {
      setNupBusy(false);
    }
  };

  const handleVerifyNup = async () => {
    setNupBusy(true);
    try {
      await api.verifyNup(false);
      pushToast({ tone: "info", text: "Verifying .nup package integrity…" });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Verify failed" });
    } finally {
      setNupBusy(false);
    }
  };

  const handleRecompress = async () => {
    if (!workingMod) return;
    setRecompressing(true);
    try {
      const res = await api.recompressModFiles(workingMod.id);
      const totalSaved = res.files.reduce((s, f) => s + Math.max(0, f.saved), 0);
      pushToast({
        tone: "good",
        text:
          res.count > 0
            ? `Recompressed ${res.count} file(s) with game ZsDic (saved ${(totalSaved / 1024).toFixed(1)} KB).`
            : "All .zs files in this mod already use the game ZsDic.",
      });
      void refetchStatus();
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Recompress failed" });
    } finally {
      setRecompressing(false);
    }
  };

  return (
    <div className="flex-1 min-h-0 flex flex-col gap-2.5 px-3 pb-2.5 pt-0.5">
      {/* Top Sub-Tab Bar */}
      <div
        className="px-3.5 py-2 rounded-md flex items-center justify-between gap-3 shrink-0"
        style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
      >
        <div className="min-w-0">
          <h2 className="text-sm font-bold truncate" style={{ color: "var(--gold)" }}>
            Files, NUP Explorer &amp; Workshop
          </h2>
          <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
            Browse every Switch 2 BFRES/ZS asset, selectively extract from .nup packages, and
            manage ZsDic + RESTBL in your working mod.
          </div>
        </div>

        <div
          className="inline-flex p-0.5 rounded text-xs shrink-0"
          style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
        >
          {(
            [
              ["Models", Box],
              ["NUP Explorer", Archive],
              ["Workshop", Wrench],
            ] as const
          ).map(([tab, Icon]) => {
            const active = subTab === tab;
            return (
              <button
                key={tab}
                type="button"
                onClick={() => setSubTab(tab)}
                className="px-3 py-1 rounded cursor-pointer inline-flex items-center gap-1.5 font-semibold transition"
                style={{
                  background: active ? "var(--accent)" : "transparent",
                  color: active ? "var(--on-accent)" : "var(--muted)",
                }}
              >
                <Icon size={13} /> {tab}
              </button>
            );
          })}
        </div>
      </div>

      {/* SUB-TAB 1: MODELS */}
      {subTab === "Models" ? (
        <div className="flex-1 min-h-0 flex gap-3">
          {/* Left + Center Models Table */}
          <div
            className="flex-1 min-w-0 rounded-md p-3 flex flex-col gap-2.5 overflow-hidden"
            style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
          >
            {/* Filters */}
            <div className="flex flex-wrap items-center gap-2 shrink-0">
              <div
                className="flex-1 min-w-[200px] px-2.5 py-1.5 rounded flex items-center gap-2"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
              >
                <Search size={13} />
                <input
                  type="text"
                  value={modelQuery}
                  onChange={(e) => setModelQuery(e.target.value)}
                  placeholder="Filter models by name, actor, or RomFS path…"
                  className="bg-transparent outline-none flex-1 text-xs"
                  style={{ color: "var(--text)" }}
                />
              </div>

              <div className="flex items-center gap-1">
                {groups.map((g) => (
                  <button
                    key={g}
                    type="button"
                    onClick={() => setModelGroup(g)}
                    className="px-2 py-1 rounded text-[11px] cursor-pointer"
                    style={{
                      background: modelGroup === g ? "var(--accent)" : "var(--surface)",
                      color: modelGroup === g ? "var(--on-accent)" : "var(--muted)",
                      border: `1px solid ${modelGroup === g ? "var(--accent)" : "var(--border)"}`,
                      fontWeight: modelGroup === g ? 700 : 500,
                    }}
                  >
                    {g}
                  </button>
                ))}
              </div>

              <div className="flex items-center gap-1">
                {kinds.map((k) => (
                  <button
                    key={k}
                    type="button"
                    onClick={() => setModelKind(k)}
                    className="px-2 py-1 rounded text-[10.5px] cursor-pointer"
                    style={{
                      background: modelKind === k ? "var(--surface-alt)" : "transparent",
                      color: modelKind === k ? "var(--gold)" : "var(--muted)",
                      border: `1px solid ${modelKind === k ? "var(--gold-solid)" : "var(--border)"}`,
                    }}
                  >
                    {k}
                  </button>
                ))}
              </div>

              <span className="text-[11px] font-mono ml-auto" style={{ color: "var(--muted)" }}>
                {modelsRes?.total.toLocaleString() ?? 0} total
              </span>
            </div>

            {/* Table */}
            <div
              className="flex-1 min-h-0 rounded overflow-hidden flex flex-col"
              style={{ border: "1px solid var(--border)" }}
            >
              <div
                className="grid grid-cols-[1fr_115px_85px_95px_150px] gap-2 px-3 py-1.5 text-[10.5px] font-bold uppercase border-b shrink-0"
                style={{ background: "var(--surface)", borderColor: "var(--border)", color: "var(--muted)" }}
              >
                <span>Model / RomFS Path</span>
                <span>Type</span>
                <span className="text-right">Size</span>
                <span className="text-right">RESTBL</span>
                <span className="text-right">Actions</span>
              </div>

              <div className="flex-1 min-h-0 overflow-y-auto divide-y" style={{ borderColor: "var(--border)" }}>
                {modelsLoading ? (
                  <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                    Scanning BFRES models…
                  </div>
                ) : (modelsRes?.models.length ?? 0) === 0 ? (
                  <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                    No models match your filter.
                  </div>
                ) : (
                  modelsRes!.models.map((m) => {
                    const active = selectedModel?.romfsPath === m.romfsPath;
                    return (
                      <div
                        key={m.romfsPath}
                        onClick={() => setSelectedModel(m)}
                        className="grid grid-cols-[1fr_115px_85px_95px_150px] gap-2 items-center px-3 py-1.5 text-xs cursor-pointer transition"
                        style={{
                          background: active ? "var(--surface-alt)" : "transparent",
                          borderColor: "rgba(255,255,255,0.05)",
                        }}
                      >
                        <div className="min-w-0">
                          <div className="flex items-center gap-1.5 min-w-0">
                            <span
                              className="font-semibold truncate"
                              style={{ color: active ? "var(--gold)" : "var(--text)" }}
                            >
                              {m.friendlyName || m.fileName}
                            </span>
                            {m.inMod && (
                              <span
                                className="px-1.5 py-0.2 rounded text-[9.5px] font-bold shrink-0"
                                style={{
                                  background: "rgba(232,196,112,0.18)",
                                  border: "1px solid var(--gold-solid)",
                                  color: "var(--gold)",
                                }}
                              >
                                In Mod
                              </span>
                            )}
                          </div>
                          <div className="text-[10px] font-mono truncate" style={{ color: "var(--muted)" }}>
                            {m.romfsPath}
                          </div>
                        </div>

                        <div className="text-[11px] truncate" style={{ color: "var(--muted)" }}>
                          {m.group} · {m.kind}
                        </div>

                        <div className="text-right font-mono text-[11px]">{m.storedSizeText}</div>

                        <div className="text-right font-mono text-[10.5px]" style={{ color: "var(--muted)" }}>
                          {m.vanillaRestbl ? `${(m.vanillaRestbl / 1024).toFixed(0)} KB` : "—"}
                        </div>

                        <div
                          className="flex items-center justify-end gap-1"
                          onClick={(e) => e.stopPropagation()}
                        >
                          <button
                            type="button"
                            onClick={() => setSelectedModel(m)}
                            className="slab-btn !py-0.5 !px-2 !text-[10.5px]"
                            title="Preview in 3D"
                          >
                            <Eye size={10} /> 3D
                          </button>
                          <button
                            type="button"
                            disabled={busyPath === m.romfsPath}
                            onClick={() => void handleCopyToMod(m)}
                            className="slab-btn primary !py-0.5 !px-2 !text-[10.5px]"
                            title="Copy file into working mod"
                          >
                            <CopyPlus size={10} /> Copy
                          </button>
                        </div>
                      </div>
                    );
                  })
                )}
              </div>
            </div>
          </div>

          {/* Right Live 3D Stage for Selected Model */}
          <div className="w-[420px] shrink-0 flex flex-col min-h-0">
            <PreviewFrame
              title={selectedModel?.friendlyName || selectedModel?.fileName || "Model Preview"}
              description={
                selectedModel
                  ? `${selectedModel.romfsPath}\n${selectedModel.group} · ${selectedModel.kind} · ${selectedModel.storedSizeText}`
                  : "Click any BFRES model on the left to preview it in WebGL2."
              }
              glbBuffer={previewGlb ?? null}
              loading={previewLoading}
              error={previewError instanceof Error ? previewError.message : null}
              emptyLabel="Pick a model row to render its WebGL2 preview."
              hiddenMeshes={EMPTY_HIDDEN}
            />
          </div>
        </div>
      ) : subTab === "NUP Explorer" ? (
        /* SUB-TAB 2: NUP EXPLORER */
        <div className="flex-1 min-h-0 flex gap-3">
          {/* Left: Packages + Integrity Check */}
          <SidePanel
            title="NUP Packages"
            className="w-[300px] shrink-0"
            headerRight={
              <button
                type="button"
                disabled={!nupInfo?.available || nupBusy}
                onClick={() => void handleVerifyNup()}
                className="slab-btn !py-1 !px-2 !text-[11px]"
                title="Verify .nup package integrity"
              >
                <ShieldCheck size={12} /> Verify
              </button>
            }
          >
            {nupInfoLoading ? (
              <div className="text-xs p-2" style={{ color: "var(--muted)" }}>
                Reading .nup table of contents…
              </div>
            ) : !nupInfo?.available ? (
              <div className="text-xs leading-relaxed p-2" style={{ color: "var(--muted)" }}>
                No Switch 2 `.nup` dump configured. Set your game dump in Settings to explore
                packages.
              </div>
            ) : (
              <div className="flex-1 min-h-0 overflow-y-auto space-y-2.5 text-xs pr-0.5">
                <div
                  className="p-2.5 rounded space-y-1"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                    Container Summary
                  </div>
                  <div className="text-[10.5px] font-mono truncate" title={nupInfo.path ?? ""}>
                    {nupInfo.path?.split(/[/\\]/).pop()}
                  </div>
                  <div className="text-[11px]" style={{ color: "var(--muted)" }}>
                    {nupInfo.fileSizeText} · {nupInfo.packageCount} pkgs ·{" "}
                    {nupInfo.totalFiles.toLocaleString()} files
                  </div>
                </div>

                {nupInfo.packages.map((pkg) => {
                  const active = pkg.index === pkgIdx;
                  return (
                    <button
                      key={pkg.index}
                      type="button"
                      onClick={() => {
                        setPkgIdx(pkg.index);
                        setCurrentDir("");
                        setNupSearchTerm("");
                      }}
                      className="w-full text-left p-2.5 rounded cursor-pointer transition space-y-1"
                      style={{
                        background: active ? "var(--surface-alt)" : "var(--surface)",
                        border: `1px solid ${active ? "var(--gold-solid)" : "var(--border)"}`,
                      }}
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="font-bold truncate" style={{ color: active ? "var(--gold)" : "var(--text)" }}>
                          #{pkg.index} {pkg.kindName}
                        </span>
                        <span className="text-[10px] font-mono" style={{ color: "var(--muted)" }}>
                          {pkg.displayVersion || `v${pkg.version}`}
                        </span>
                      </div>
                      <div className="text-[10px] font-mono truncate" style={{ color: "var(--muted)" }}>
                        {pkg.titleId}
                      </div>
                      <div className="text-[10.5px]" style={{ color: "var(--muted)" }}>
                        {pkg.fileCount.toLocaleString()} files · {pkg.storedText} ({pkg.uncompressedText})
                      </div>
                    </button>
                  );
                })}
              </div>
            )}
          </SidePanel>

          {/* Right: Directory Tree + Selective Search & Extract */}
          <div
            className="flex-1 min-w-0 rounded-md p-3 flex flex-col gap-2.5 overflow-hidden"
            style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
          >
            {/* Search + Breadcrumbs */}
            <div className="flex flex-wrap items-center justify-between gap-2 shrink-0">
              <div className="flex items-center gap-1 text-xs flex-wrap">
                <button
                  type="button"
                  onClick={() => {
                    setCurrentDir("");
                    setNupSearchTerm("");
                  }}
                  className="px-2 py-0.5 rounded cursor-pointer font-bold"
                  style={{ background: "var(--surface)", color: "var(--gold)", border: "1px solid var(--border)" }}
                >
                  romfs:/
                </button>
                {breadcrumbs.map((bc) => (
                  <span key={bc.path} className="inline-flex items-center gap-1">
                    <ChevronRight size={12} style={{ color: "var(--muted)" }} />
                    <button
                      type="button"
                      onClick={() => {
                        setCurrentDir(bc.path);
                        setNupSearchTerm("");
                      }}
                      className="px-1.5 py-0.5 rounded cursor-pointer hover:underline"
                      style={{ color: "var(--text)" }}
                    >
                      {bc.name}
                    </button>
                  </span>
                ))}
              </div>

              <form
                onSubmit={(e) => {
                  e.preventDefault();
                  setNupSearchTerm(nupSearchInput.trim());
                }}
                className="flex items-center gap-1.5"
              >
                <div
                  className="px-2.5 py-1 rounded flex items-center gap-1.5 w-60"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
                >
                  <Search size={12} />
                  <input
                    type="text"
                    value={nupSearchInput}
                    onChange={(e) => setNupSearchInput(e.target.value)}
                    placeholder="Search paths (e.g. Player_Adult)…"
                    className="bg-transparent outline-none flex-1 text-xs"
                    style={{ color: "var(--text)" }}
                  />
                </div>
                <button type="submit" className="slab-btn !py-1 !px-2.5 !text-xs">
                  Find
                </button>
                {nupSearchTerm && (
                  <button
                    type="button"
                    onClick={() => {
                      setNupSearchInput("");
                      setNupSearchTerm("");
                    }}
                    className="slab-btn !py-1 !px-2 !text-xs"
                  >
                    Clear
                  </button>
                )}
              </form>
            </div>

            {/* Entries / Search Results */}
            <div
              className="flex-1 min-h-0 rounded overflow-hidden flex flex-col"
              style={{ border: "1px solid var(--border)" }}
            >
              <div
                className="grid grid-cols-[1fr_95px_95px_100px] gap-2 px-3 py-1.5 text-[10.5px] font-bold uppercase border-b shrink-0"
                style={{ background: "var(--surface)", borderColor: "var(--border)", color: "var(--muted)" }}
              >
                <span>Name / Path</span>
                <span className="text-right">Size</span>
                <span>Codec</span>
                <span className="text-right">Extract</span>
              </div>

              <div className="flex-1 min-h-0 overflow-y-auto divide-y" style={{ borderColor: "var(--border)" }}>
                {nupSearchTerm ? (
                  nupSearching ? (
                    <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                      Searching {nupInfo?.totalFiles.toLocaleString()} TOC entries…
                    </div>
                  ) : (nupSearchRes?.results.length ?? 0) === 0 ? (
                    <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                      No files match “{nupSearchTerm}”.
                    </div>
                  ) : (
                    nupSearchRes!.results.map((r) => (
                      <div
                        key={r.fileIndex}
                        className="grid grid-cols-[1fr_95px_95px_100px] gap-2 items-center px-3 py-1.5 text-xs"
                        style={{ borderColor: "rgba(255,255,255,0.05)" }}
                      >
                        <div className="min-w-0">
                          <div className="font-semibold truncate">{r.name}</div>
                          <div className="text-[10px] font-mono truncate" style={{ color: "var(--muted)" }}>
                            {r.path}
                          </div>
                        </div>
                        <div className="text-right font-mono text-[11px]">{r.sizeText}</div>
                        <div className="text-[10.5px]" style={{ color: "var(--muted)" }}>
                          #{r.fileIndex}
                        </div>
                        <div className="text-right">
                          <button
                            type="button"
                            disabled={nupBusy}
                            onClick={() =>
                              void handleExtractSubtree({
                                mode: "single",
                                fileIndex: r.fileIndex,
                                label: r.name,
                              })
                            }
                            className="slab-btn !py-0.5 !px-2 !text-[10.5px]"
                          >
                            <Download size={10} /> Extract
                          </button>
                        </div>
                      </div>
                    ))
                  )
                ) : nupLsLoading ? (
                  <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                    Listing directory…
                  </div>
                ) : (
                  (nupLs?.entries ?? []).map((entry) => (
                    <div
                      key={entry.path}
                      onClick={() => {
                        if (entry.isDir) setCurrentDir(entry.path);
                      }}
                      className="grid grid-cols-[1fr_95px_95px_100px] gap-2 items-center px-3 py-1.5 text-xs transition"
                      style={{
                        cursor: entry.isDir ? "pointer" : "default",
                        borderColor: "rgba(255,255,255,0.05)",
                      }}
                    >
                      <div className="flex items-center gap-2 min-w-0">
                        {entry.isDir ? (
                          <Folder size={14} className="shrink-0" style={{ color: "var(--gold)" }} />
                        ) : (
                          <FileCode2 size={14} className="shrink-0" style={{ color: "var(--muted)" }} />
                        )}
                        <span className="truncate font-semibold">{entry.name}</span>
                      </div>
                      <div className="text-right font-mono text-[11px]" style={{ color: "var(--muted)" }}>
                        {entry.isDir ? "Folder" : (entry.sizeText ?? "—")}
                      </div>
                      <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
                        {entry.codec || "—"}
                      </div>
                      <div className="text-right" onClick={(e) => e.stopPropagation()}>
                        <button
                          type="button"
                          disabled={nupBusy}
                          onClick={() =>
                            void handleExtractSubtree(
                              entry.isDir
                                ? { mode: "subtree", subtree: entry.path, label: entry.name }
                                : { mode: "single", fileIndex: entry.index, label: entry.name },
                            )
                          }
                          className="slab-btn !py-0.5 !px-2 !text-[10.5px]"
                        >
                          <Download size={10} /> Extract
                        </button>
                      </div>
                    </div>
                  ))
                )}
              </div>
            </div>
          </div>
        </div>
      ) : (
        /* SUB-TAB 3: WORKSHOP (Working Mod Files, ZsDic Recompress, RESTBL Status) */
        <div className="flex-1 min-h-0 flex gap-3">
          {/* Left: Mod Health & RESTBL Summary */}
          <SidePanel
            title="Workshop Status"
            className="w-[310px] shrink-0"
            headerRight={
              <button
                type="button"
                onClick={() => void refetchStatus()}
                className="slab-btn !py-1 !px-2 !text-[11px]"
                title="Refresh mod file status"
              >
                <RefreshCw size={11} />
              </button>
            }
          >
            {statusLoading ? (
              <div className="text-xs p-2" style={{ color: "var(--muted)" }}>
                Inspecting working mod files…
              </div>
            ) : !modStatus?.hasMod ? (
              <div className="text-xs leading-relaxed p-2" style={{ color: "var(--muted)" }}>
                Select or create a working mod in the top bar to inspect its RomFS files, ZsDic
                compression status, and RESTBL diff.
              </div>
            ) : (
              <div className="flex-1 min-h-0 overflow-y-auto space-y-3 text-xs pr-0.5">
                <div
                  className="p-2.5 rounded space-y-1"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                >
                  <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                    {modStatus.mod}
                  </div>
                  <div className="grid grid-cols-2 gap-y-1 text-[11px]">
                    <span style={{ color: "var(--muted)" }}>RomFS Files</span>
                    <span className="text-right font-semibold">{modStatus.fileCount}</span>
                    <span style={{ color: "var(--muted)" }}>ExeFS Patches</span>
                    <span className="text-right font-semibold">{modStatus.exefsCount}</span>
                    <span style={{ color: "var(--muted)" }}>Total Size</span>
                    <span className="text-right font-semibold">{modStatus.totalBytesText}</span>
                    <span style={{ color: "var(--muted)" }}>Non-ZsDic .zs</span>
                    <span
                      className="text-right font-semibold"
                      style={{ color: modStatus.nonDictZsCount > 0 ? "var(--warn)" : "var(--good)" }}
                    >
                      {modStatus.nonDictZsCount}
                    </span>
                  </div>
                </div>

                {modStatus.restbl && (
                  <div
                    className="p-2.5 rounded space-y-1"
                    style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                  >
                    <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                      RESTBL ({modStatus.restbl.versionName})
                    </div>
                    <div className="text-[11px] leading-snug">{modStatus.restbl.summary}</div>
                    <div className="text-[10.5px]" style={{ color: "var(--muted)" }}>
                      +{modStatus.restbl.added} added · {modStatus.restbl.grown} grown ·{" "}
                      {modStatus.restbl.modified} modified
                    </div>
                  </div>
                )}

                <div className="space-y-1.5">
                  <button
                    type="button"
                    disabled={recompressing}
                    onClick={() => void handleRecompress()}
                    className="slab-btn primary w-full !py-1.5 !text-xs"
                  >
                    <HardDrive size={12} />{" "}
                    {recompressing ? "Recompressing…" : "Recompress .zs with Game ZsDic"}
                  </button>
                  {modStatus.folder && (
                    <button
                      type="button"
                      onClick={() => void revealInFileManager(modStatus.folder!)}
                      className="slab-btn w-full !py-1.5 !text-xs"
                    >
                      <FolderOpen size={12} /> Reveal Mod Folder in Finder
                    </button>
                  )}
                </div>
              </div>
            )}
          </SidePanel>

          {/* Right: Working Mod File Table */}
          <div
            className="flex-1 min-w-0 rounded-md p-3 flex flex-col gap-2 overflow-hidden"
            style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
          >
            <div className="flex items-center justify-between text-xs shrink-0">
              <span className="font-bold" style={{ color: "var(--gold)" }}>
                Working Mod Files ({modStatus?.files.length ?? 0})
              </span>
              {modStatus?.nonDictZsCount === 0 && (modStatus?.files.length ?? 0) > 0 && (
                <span className="inline-flex items-center gap-1 text-[11px]" style={{ color: "var(--good)" }}>
                  <CheckCircle2 size={12} /> All .zs dictionaries valid
                </span>
              )}
            </div>

            <div
              className="flex-1 min-h-0 rounded overflow-hidden flex flex-col"
              style={{ border: "1px solid var(--border)" }}
            >
              <div
                className="grid grid-cols-[1fr_95px_90px_115px] gap-2 px-3 py-1.5 text-[10.5px] font-bold uppercase border-b shrink-0"
                style={{ background: "var(--surface)", borderColor: "var(--border)", color: "var(--muted)" }}
              >
                <span>RomFS Path</span>
                <span>Kind</span>
                <span className="text-right">Size</span>
                <span className="text-right">Compression</span>
              </div>

              <div className="flex-1 min-h-0 overflow-y-auto divide-y" style={{ borderColor: "var(--border)" }}>
                {!modStatus?.hasMod || modStatus.files.length === 0 ? (
                  <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                    {modStatus?.hasMod
                      ? "This working mod has no RomFS files yet. Copy models from the Models tab or apply swaps."
                      : "No working mod selected."}
                  </div>
                ) : (
                  modStatus.files.map((f) => (
                    <div
                      key={f.romfsPath}
                      className="grid grid-cols-[1fr_95px_90px_115px] gap-2 items-center px-3 py-1.5 text-xs"
                      style={{ borderColor: "rgba(255,255,255,0.05)" }}
                    >
                      <span className="font-mono text-[11px] truncate" title={f.romfsPath}>
                        {f.romfsPath}
                      </span>
                      <span className="text-[11px] truncate" style={{ color: "var(--muted)" }}>
                        {f.kind}
                      </span>
                      <span className="text-right font-mono text-[11px]">{f.sizeText}</span>
                      <span
                        className="text-right text-[10.5px] font-semibold"
                        style={{
                          color: f.needsRecompress
                            ? "var(--warn)"
                            : f.isZs
                              ? "var(--good)"
                              : "var(--muted)",
                        }}
                      >
                        {f.needsRecompress
                          ? "Needs ZsDic"
                          : f.isZs
                            ? `ZsDic #${f.dictionaryId}`
                            : "Raw"}
                      </span>
                    </div>
                  ))
                )}
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
