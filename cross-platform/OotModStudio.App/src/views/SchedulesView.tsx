import { useCallback, useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  AlertTriangle,
  CalendarClock,
  CheckCircle2,
  Clock,
  MapPin,
  MessageSquareText,
  Redo2,
  RefreshCw,
  Replace,
  Save,
  Search,
  Undo2,
} from "lucide-react";
import type { SidecarApi } from "../lib/api";
import type {
  DialogueHitDto,
  DialogueReplaceResponse,
  ModDto,
  ScheduleLineDto,
  ScheduleSegmentDto,
} from "../lib/types";
import { useStudioStore } from "../store/studioStore";
import { SidePanel } from "../components/shell/SidePanel";
import { TextBoxPreview } from "../components/dialogue/TextBoxPreview";

type ScheduleSubTab = "Day" | "Places" | "Lines";

interface SchedulesViewProps {
  api: SidecarApi;
  workingMod: ModDto | null;
}

const SEGMENT_COLORS = [
  "#10a5a0",
  "#c69238",
  "#4f7cc4",
  "#8f63b8",
  "#4c9c6b",
  "#b8634f",
];

function fmtMinutes(min: number): string {
  const m = ((Math.round(min) % 1440) + 1440) % 1440;
  const hh = Math.floor(m / 60);
  const mm = m % 60;
  return `${hh < 10 ? "0" : ""}${hh}:${mm < 10 ? "0" : ""}${mm}`;
}

export function SchedulesView({ api, workingMod }: SchedulesViewProps) {
  const queryClient = useQueryClient();
  const pushToast = useStudioStore((s) => s.pushToast);

  // Left: NPC list state
  const [showAll, setShowAll] = useState(false);
  const [npcFilter, setNpcFilter] = useState("");
  const [selectedNpc, setSelectedNpc] = useState<string | null>(null);
  const [subTab, setSubTab] = useState<ScheduleSubTab>("Day");
  const [busyAction, setBusyAction] = useState<string | null>(null);

  // Day tab state
  const [selectedTableIdx, setSelectedTableIdx] = useState(0);
  const [selectedSegmentIdx, setSelectedSegmentIdx] = useState<number | null>(null);
  const [editAnim, setEditAnim] = useState("");
  const [editStartMin, setEditStartMin] = useState(480);
  const [editMinutes, setEditMinutes] = useState(60);

  // Places tab state
  const [selectedSlotKey, setSelectedSlotKey] = useState<string>("__all__");
  const [selectedPlaceLine, setSelectedPlaceLine] = useState<ScheduleLineDto | null>(null);
  const [liveMarkupOverride, setLiveMarkupOverride] = useState<string | null>(null);

  // Lines (Global Search & Replace) state
  const [searchQuery, setSearchQuery] = useState("");
  const [submittedQuery, setSubmittedQuery] = useState("");
  const [quoted, setQuoted] = useState(false);
  const [matchCase, setMatchCase] = useState(false);
  const [wholeWord, setWholeWord] = useState(false);
  const [lang, setLang] = useState("USen");
  const [replacement, setReplacement] = useState("");
  const [selectedHit, setSelectedHit] = useState<DialogueHitDto | null>(null);
  const [replacePreview, setReplacePreview] = useState<DialogueReplaceResponse | null>(null);
  const [previewAfterMarkup, setPreviewAfterMarkup] = useState<string | null>(null);

  // Fetch schedule list
  const { data: schedulesRes, isLoading: listLoading, refetch: refetchList } = useQuery({
    queryKey: ["schedules-list", showAll, workingMod?.id ?? ""],
    queryFn: () => api.getSchedules({ all: showAll, mod: workingMod?.id }),
  });

  // Fetch TextBox assets once for exact layout metrics
  const { data: textBoxAssets } = useQuery({
    queryKey: ["dialogue-textbox-assets"],
    staleTime: 600_000,
    queryFn: () => api.getTextBoxAssets(),
  });

  const filteredNpcs = useMemo(() => {
    const list = schedulesRes?.schedules ?? [];
    const q = npcFilter.trim().toLowerCase();
    if (!q) return list;
    return list.filter(
      (s) =>
        s.friendlyName.toLowerCase().includes(q) ||
        s.name.toLowerCase().includes(q) ||
        s.character.toLowerCase().includes(q) ||
        (s.region?.toLowerCase().includes(q) ?? false),
    );
  }, [schedulesRes, npcFilter]);

  const activeNpcSummary = useMemo(() => {
    if (filteredNpcs.length === 0) return null;
    return filteredNpcs.find((s) => s.name === selectedNpc) ?? filteredNpcs[0];
  }, [filteredNpcs, selectedNpc]);

  useEffect(() => {
    if (activeNpcSummary && activeNpcSummary.name !== selectedNpc) {
      setSelectedNpc(activeNpcSummary.name);
    }
  }, [activeNpcSummary, selectedNpc]);

  // Fetch selected NPC schedule details
  const { data: detail, isLoading: detailLoading, refetch: refetchDetail } = useQuery({
    queryKey: ["schedule-detail", activeNpcSummary?.name ?? "", workingMod?.id ?? ""],
    enabled: Boolean(activeNpcSummary?.name),
    queryFn: () => api.getScheduleDetail(activeNpcSummary!.name, workingMod?.id),
  });

  // Reset per-NPC selections when NPC changes
  useEffect(() => {
    setSelectedTableIdx(0);
    setSelectedSegmentIdx(null);
    setSelectedSlotKey("__all__");
    setSelectedPlaceLine(null);
    setLiveMarkupOverride(null);
  }, [activeNpcSummary?.name]);

  // Auto-select first place line when detail loads
  useEffect(() => {
    if (detail?.lines && detail.lines.length > 0 && !selectedPlaceLine) {
      setSelectedPlaceLine(detail.lines[0]);
      setLiveMarkupOverride(null);
    }
  }, [detail, selectedPlaceLine]);

  // Global dialogue search query
  const { data: searchRes, isFetching: searching } = useQuery({
    queryKey: [
      "dialogue-search",
      submittedQuery,
      quoted,
      matchCase,
      wholeWord,
      lang,
      workingMod?.id ?? "",
    ],
    enabled: subTab === "Lines" && submittedQuery.trim().length > 0,
    queryFn: () =>
      api.searchDialogue({
        q: submittedQuery.trim(),
        quoted,
        matchCase,
        wholeWord,
        lang,
        mod: workingMod?.id,
        limit: 200,
      }),
  });

  const handleRefresh = useCallback(async () => {
    setBusyAction("refresh");
    try {
      const res = await api.refreshSchedules();
      pushToast({ tone: "info", text: `Reloaded ${res.count} NPC schedules.` });
      await refetchList();
      await refetchDetail();
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Refresh failed" });
    } finally {
      setBusyAction(null);
    }
  }, [api, pushToast, refetchList, refetchDetail]);

  // F5 refreshes schedules
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "F5") {
        e.preventDefault();
        void handleRefresh();
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [handleRefresh]);

  const handleUndo = async () => {
    setBusyAction("undo");
    try {
      const res = await api.undoSchedule();
      if (res.ok) {
        pushToast({ tone: "info", text: `Undid ${res.label ?? "schedule edit"}.` });
        await refetchList();
        await refetchDetail();
      }
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Undo failed" });
    } finally {
      setBusyAction(null);
    }
  };

  const handleRedo = async () => {
    setBusyAction("redo");
    try {
      const res = await api.redoSchedule();
      if (res.ok) {
        pushToast({ tone: "info", text: `Redid ${res.label ?? "schedule edit"}.` });
        await refetchList();
        await refetchDetail();
      }
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Redo failed" });
    } finally {
      setBusyAction(null);
    }
  };

  const handleSaveSchedules = async () => {
    if (!workingMod) {
      pushToast({ tone: "warn", text: "Pick a working mod first to save schedule edits." });
      return;
    }
    setBusyAction("save");
    try {
      const res = await api.saveSchedules(workingMod.id);
      if (res.refused.length > 0) {
        pushToast({
          tone: "warn",
          text: `Saved ${res.written.length}, refused ${res.refused.length}: ${res.refused[0].why}`,
        });
      } else {
        pushToast({
          tone: "good",
          text: `Saved ${res.written.length} schedule file(s) into "${workingMod.name}".`,
        });
      }
      await refetchList();
      await refetchDetail();
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Save failed" });
    } finally {
      setBusyAction(null);
    }
  };

  const activeTable = detail?.tables?.[selectedTableIdx] ?? detail?.tables?.[0] ?? null;

  const selectSegment = (seg: ScheduleSegmentDto) => {
    setSelectedSegmentIdx(seg.index);
    setEditAnim(seg.animation || seg.action || "");
    setEditStartMin(seg.startMinute);
    setEditMinutes(Math.max(15, seg.endMinute - seg.startMinute));
  };

  const handleEditSegment = async (action: "replace" | "insert") => {
    if (!detail || !activeTable || !editAnim.trim()) return;
    setBusyAction(action);
    try {
      const res = await api.editSchedule(detail.name, {
        action,
        table: activeTable.index,
        stepIndex: action === "replace" ? (selectedSegmentIdx ?? 0) : undefined,
        startMinute: editStartMin,
        minutes: editMinutes,
        animation: editAnim.trim(),
      });
      if (!res.ok || res.errors.length > 0) {
        pushToast({ tone: "bad", text: res.errors.join("; ") || "Schedule edit failed" });
      } else {
        pushToast({ tone: "good", text: res.label || `Updated ${detail.friendlyName} schedule.` });
        await refetchList();
        await refetchDetail();
      }
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Edit failed" });
    } finally {
      setBusyAction(null);
    }
  };

  // Places tab filtered lines
  const placeLines = useMemo(() => {
    const all = detail?.lines ?? [];
    if (selectedSlotKey === "__all__") return all;
    const slot = detail?.locationSlots.find((s) => s.key === selectedSlotKey);
    if (!slot || slot.everywhere) return all;
    const needle = (slot.location || slot.title).toLowerCase();
    const matched = all.filter(
      (l) =>
        l.situation.toLowerCase().includes(needle) ||
        (l.detail?.toLowerCase().includes(needle) ?? false) ||
        l.label.toLowerCase().includes(needle),
    );
    return matched.length > 0 ? matched : all;
  }, [detail, selectedSlotKey]);

  const handleDialogueReplace = async (dryRun: boolean) => {
    const q = (submittedQuery || searchQuery).trim();
    if (!q) return;
    if (!dryRun && !workingMod) {
      pushToast({ tone: "warn", text: "Pick a working mod first to apply dialogue replacements." });
      return;
    }
    setBusyAction(dryRun ? "dry-replace" : "apply-replace");
    try {
      const res = await api.replaceDialogue({
        query: q,
        replacement,
        quoted,
        matchCase,
        wholeWord,
        lang,
        mod: workingMod?.id,
        dryRun,
      });
      setReplacePreview(res);
      if (res.previews[0]?.after) {
        setPreviewAfterMarkup(res.previews[0].after);
      }
      if (!dryRun) {
        pushToast({
          tone: "good",
          text: `Replaced ${res.replacedCount} line(s)${res.overflowCount > 0 ? ` (${res.overflowCount} overflow warning(s))` : ""}.`,
        });
        void queryClient.invalidateQueries({ queryKey: ["dialogue-search"] });
        void queryClient.invalidateQueries({ queryKey: ["mods"] });
      }
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Dialogue replace failed" });
    } finally {
      setBusyAction(null);
    }
  };

  const loadFontBytes = useCallback((face: string) => api.fetchDialogueFont(face), [api]);

  const textBoxMetrics = useMemo(() => {
    if (!textBoxAssets?.messageBox) return null;
    return {
      canvasWidth: textBoxAssets.canvasWidth,
      canvasHeight: textBoxAssets.canvasHeight,
      boxWidth: textBoxAssets.messageBox.width,
      boxHeight: textBoxAssets.messageBox.height,
      fontSize: textBoxAssets.messageBox.fontSize,
      charSpace: textBoxAssets.messageBox.charSpace,
      lineSpace: textBoxAssets.messageBox.lineSpace,
      maxLines: 3,
      lettersPerSecond: 64,
    };
  }, [textBoxAssets]);

  const allSequenceClips = useMemo(() => {
    const set = new Set<string>();
    for (const seq of detail?.sequences ?? []) {
      for (const c of seq.clips) set.add(c);
    }
    return Array.from(set).slice(0, 120);
  }, [detail]);

  return (
    <div className="flex-1 min-h-0 flex gap-3 px-3 pb-2.5 pt-0.5">
      {/* LEFT: NPC Schedules List */}
      <SidePanel
        title="NPC Schedules"
        className="w-[295px] shrink-0"
        headerRight={
          <div className="flex items-center gap-1">
            <button
              type="button"
              disabled={!schedulesRes?.canUndo || busyAction !== null}
              onClick={() => void handleUndo()}
              className="slab-btn !py-1 !px-1.5 !text-[11px] disabled:opacity-35"
              title={schedulesRes?.undoLabel ? `Undo: ${schedulesRes.undoLabel}` : "Undo"}
            >
              <Undo2 size={11} />
            </button>
            <button
              type="button"
              disabled={!schedulesRes?.canRedo || busyAction !== null}
              onClick={() => void handleRedo()}
              className="slab-btn !py-1 !px-1.5 !text-[11px] disabled:opacity-35"
              title={schedulesRes?.redoLabel ? `Redo: ${schedulesRes.redoLabel}` : "Redo"}
            >
              <Redo2 size={11} />
            </button>
            <button
              type="button"
              disabled={busyAction !== null}
              onClick={() => void handleRefresh()}
              className="slab-btn !py-1 !px-1.5 !text-[11px]"
              title="Refresh schedules (F5)"
            >
              <RefreshCw size={11} />
            </button>
            <button
              type="button"
              disabled={!schedulesRes?.hasUnsaved || !workingMod || busyAction !== null}
              onClick={() => void handleSaveSchedules()}
              className={`slab-btn !py-1 !px-2 !text-[11px] ${schedulesRes?.hasUnsaved ? "primary" : ""} disabled:opacity-40`}
              title="Save pending schedule edits to working mod"
            >
              <Save size={11} />
            </button>
          </div>
        }
      >
        <div
          className="mb-1.5 px-2.5 py-1.5 rounded text-xs flex items-center gap-2 shrink-0"
          style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
        >
          <Search size={13} />
          <input
            type="text"
            value={npcFilter}
            onChange={(e) => setNpcFilter(e.target.value)}
            placeholder="Find NPC (Malon, Saria, Impa…)"
            className="bg-transparent outline-none flex-1 text-xs"
            style={{ color: "var(--text)" }}
          />
        </div>

        <div className="flex items-center justify-between mb-2 text-[11px] shrink-0">
          <span style={{ color: "var(--muted)" }}>
            {filteredNpcs.length} NPC{filteredNpcs.length === 1 ? "" : "s"}
          </span>
          <label className="inline-flex items-center gap-1 cursor-pointer" style={{ color: "var(--muted)" }}>
            <input
              type="checkbox"
              checked={showAll}
              onChange={(e) => setShowAll(e.target.checked)}
              className="accent-[#10a5a0] cursor-pointer"
            />
            All schedules
          </label>
        </div>

        {listLoading ? (
          <div className="flex-1 flex flex-col items-center justify-center gap-2 p-4">
            <div className="magic-meter-track w-44">
              <div className="magic-meter-indeterminate" />
            </div>
            <span className="text-xs" style={{ color: "var(--muted)" }}>
              Reading NPC schedules…
            </span>
          </div>
        ) : (
          <div className="flex-1 min-h-0 overflow-y-auto space-y-1 pr-0.5">
            {filteredNpcs.map((s) => {
              const active = activeNpcSummary?.name === s.name;
              return (
                <button
                  key={s.name}
                  type="button"
                  onClick={() => setSelectedNpc(s.name)}
                  className="w-full text-left px-2.5 py-2 rounded transition cursor-pointer flex items-center justify-between gap-2"
                  style={{
                    background: active ? "var(--surface-alt)" : "transparent",
                    borderLeft: active ? "3px solid var(--gold-solid)" : "3px solid transparent",
                  }}
                >
                  <div className="min-w-0">
                    <div
                      className="text-xs font-bold truncate flex items-center gap-1.5"
                      style={{ color: active ? "var(--gold)" : "var(--text)" }}
                    >
                      <span className="truncate">{s.friendlyName || s.name}</span>
                      {s.dirty && (
                        <span className="text-[10px]" style={{ color: "var(--gold)" }}>
                          ✎
                        </span>
                      )}
                    </div>
                    <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
                      {s.region ? `${s.region} · ` : ""}
                      {s.tableCount} tbl · {s.stepCount} steps
                    </div>
                  </div>
                  {s.hasClock && (
                    <Clock size={12} className="shrink-0" style={{ color: "var(--accent)" }} />
                  )}
                </button>
              );
            })}
          </div>
        )}
      </SidePanel>

      {/* CENTER + RIGHT: Sub-tab Workspace (Day | Places | Lines) */}
      <section className="flex-1 min-w-0 flex flex-col gap-2.5">
        {/* Top Sub-Tab Header */}
        <div
          className="px-3.5 py-2 rounded-md flex items-center justify-between gap-3 shrink-0"
          style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
        >
          <div className="min-w-0">
            <h2 className="text-sm font-bold truncate" style={{ color: "var(--gold)" }}>
              {subTab === "Lines"
                ? "Global Dialogue Search & Replace"
                : (detail?.friendlyName ?? activeNpcSummary?.friendlyName ?? "Schedules")}
            </h2>
            <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
              {subTab === "Lines"
                ? 'Search across every EventFlowMsg file (supports "quoted" phrases) with live in-game TextBox preview'
                : (detail?.romfsPath ?? "Select an NPC on the left to inspect routines & dialogue")}
            </div>
          </div>

          <div
            className="inline-flex p-0.5 rounded text-xs shrink-0"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            {(
              [
                ["Day", CalendarClock],
                ["Places", MapPin],
                ["Lines", MessageSquareText],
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

        {/* SUB-TAB 1: DAY (24h Visual Timeline + Step Quick-Edit) */}
        {subTab === "Day" ? (
          <div className="flex-1 min-h-0 flex gap-3">
            <div
              className="flex-1 min-w-0 rounded-md p-3 flex flex-col gap-3 overflow-y-auto"
              style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
            >
              {detailLoading ? (
                <div className="text-xs p-4" style={{ color: "var(--muted)" }}>
                  Loading day sheet…
                </div>
              ) : !detail || detail.tables.length === 0 ? (
                <div className="text-xs p-4" style={{ color: "var(--muted)" }}>
                  This NPC has no 24-hour clock tables. Switch to <strong>Places</strong> to view
                  dialogue lines.
                </div>
              ) : (
                <>
                  {/* Table Selector Pills */}
                  <div className="flex flex-wrap gap-1.5 shrink-0">
                    {detail.tables.map((t, i) => {
                      const active = i === selectedTableIdx;
                      return (
                        <button
                          key={t.key || i}
                          type="button"
                          onClick={() => {
                            setSelectedTableIdx(i);
                            setSelectedSegmentIdx(null);
                          }}
                          className="px-2.5 py-1 rounded text-xs cursor-pointer"
                          style={{
                            background: active ? "var(--surface-alt)" : "var(--surface)",
                            color: active ? "var(--gold)" : "var(--muted)",
                            border: `1px solid ${active ? "var(--gold-solid)" : "var(--border)"}`,
                            fontWeight: active ? 700 : 500,
                          }}
                        >
                          {t.friendlyLabel || t.label || `Table ${i + 1}`}
                          {t.condition ? ` (${t.condition})` : ""}
                        </button>
                      );
                    })}
                  </div>

                  {/* Visual 24-Hour Horizontal Timeline */}
                  {activeTable && (
                    <div
                      className="p-3 rounded space-y-2 shrink-0"
                      style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                    >
                      <div className="flex items-center justify-between text-[10.5px] font-mono" style={{ color: "var(--muted)" }}>
                        <span>00:00</span>
                        <span>06:00 Dawn</span>
                        <span>12:00 Noon</span>
                        <span>18:00 Dusk</span>
                        <span>24:00</span>
                      </div>

                      <div
                        className="relative h-14 rounded overflow-hidden"
                        style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
                      >
                        {/* Hour grid lines */}
                        {[25, 50, 75].map((pct) => (
                          <div
                            key={pct}
                            className="absolute top-0 bottom-0 w-px pointer-events-none"
                            style={{ left: `${pct}%`, background: "rgba(255,255,255,0.08)" }}
                          />
                        ))}

                        {activeTable.segments.map((seg, i) => {
                          const leftPct = Math.max(0, Math.min(100, (seg.startMinute / 1440) * 100));
                          const widthPct = Math.max(
                            2,
                            Math.min(100 - leftPct, ((seg.endMinute - seg.startMinute) / 1440) * 100),
                          );
                          const color = SEGMENT_COLORS[i % SEGMENT_COLORS.length];
                          const isSel = selectedSegmentIdx === seg.index;
                          return (
                            <button
                              key={seg.index}
                              type="button"
                              onClick={() => selectSegment(seg)}
                              className="absolute top-1.5 bottom-1.5 rounded px-1.5 text-left overflow-hidden cursor-pointer transition hover:brightness-110"
                              style={{
                                left: `${leftPct}%`,
                                width: `${widthPct}%`,
                                background: color,
                                border: isSel ? "2px solid #ffffff" : "1px solid rgba(0,0,0,0.35)",
                                color: "#ffffff",
                              }}
                              title={`${seg.startClock}–${seg.endClock}: ${seg.animation || seg.action}`}
                            >
                              <div className="text-[10.5px] font-bold truncate leading-tight">
                                {seg.animation || seg.action}
                              </div>
                              <div className="text-[9.5px] opacity-85 truncate">
                                {seg.startClock}–{seg.endClock}
                              </div>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  )}

                  {/* Segment List */}
                  {activeTable && (
                    <div className="space-y-1">
                      <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                        Schedule Steps ({activeTable.segments.length})
                      </div>
                      <div className="space-y-1">
                        {activeTable.segments.map((seg, i) => {
                          const isSel = selectedSegmentIdx === seg.index;
                          return (
                            <button
                              key={seg.index}
                              type="button"
                              onClick={() => selectSegment(seg)}
                              className="w-full text-left px-2.5 py-2 rounded flex items-center justify-between gap-3 text-xs cursor-pointer transition"
                              style={{
                                background: isSel ? "var(--surface-alt)" : "var(--surface)",
                                border: `1px solid ${isSel ? "var(--gold-solid)" : "var(--border)"}`,
                              }}
                            >
                              <div className="flex items-center gap-2.5 min-w-0">
                                <span
                                  className="w-2.5 h-2.5 rounded-full shrink-0"
                                  style={{ background: SEGMENT_COLORS[i % SEGMENT_COLORS.length] }}
                                />
                                <span className="font-mono text-[11px] shrink-0" style={{ color: "var(--gold)" }}>
                                  {seg.startClock}–{seg.endClock}
                                </span>
                                <span className="font-semibold truncate">
                                  {seg.animation || seg.action}
                                </span>
                              </div>
                              <span className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
                                {[seg.where, seg.emotion].filter(Boolean).join(" · ") || seg.action}
                              </span>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  )}

                  {/* Quick Step Editor */}
                  {activeTable && (
                    <div
                      className="p-3 rounded space-y-2 mt-auto shrink-0"
                      style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                    >
                      <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                        Edit Schedule Step {selectedSegmentIdx !== null ? `#${selectedSegmentIdx + 1}` : "(Insert / Replace)"}
                      </div>
                      <div className="grid grid-cols-3 gap-2 text-xs">
                        <div className="col-span-3 sm:col-span-1 space-y-0.5">
                          <label className="text-[10px]" style={{ color: "var(--muted)" }}>
                            Animation / Action
                          </label>
                          <input
                            type="text"
                            list="schedule-seq-clips"
                            value={editAnim}
                            onChange={(e) => setEditAnim(e.target.value)}
                            placeholder="Wait, Walk, Sing…"
                            className="w-full px-2 py-1 rounded text-xs outline-none"
                            style={{ background: "var(--panel)", border: "1px solid var(--border)", color: "var(--text)" }}
                          />
                          <datalist id="schedule-seq-clips">
                            {allSequenceClips.map((c) => (
                              <option key={c} value={c} />
                            ))}
                          </datalist>
                        </div>
                        <div className="space-y-0.5">
                          <label className="text-[10px]" style={{ color: "var(--muted)" }}>
                            Start ({fmtMinutes(editStartMin)})
                          </label>
                          <input
                            type="number"
                            min={0}
                            max={1435}
                            step={15}
                            value={editStartMin}
                            onChange={(e) => setEditStartMin(Number(e.target.value))}
                            className="w-full px-2 py-1 rounded text-xs outline-none font-mono"
                            style={{ background: "var(--panel)", border: "1px solid var(--border)", color: "var(--text)" }}
                          />
                        </div>
                        <div className="space-y-0.5">
                          <label className="text-[10px]" style={{ color: "var(--muted)" }}>
                            Duration (min)
                          </label>
                          <input
                            type="number"
                            min={15}
                            max={720}
                            step={15}
                            value={editMinutes}
                            onChange={(e) => setEditMinutes(Number(e.target.value))}
                            className="w-full px-2 py-1 rounded text-xs outline-none font-mono"
                            style={{ background: "var(--panel)", border: "1px solid var(--border)", color: "var(--text)" }}
                          />
                        </div>
                      </div>
                      <div className="flex gap-2">
                        <button
                          type="button"
                          disabled={!editAnim.trim() || selectedSegmentIdx === null || busyAction !== null}
                          onClick={() => void handleEditSegment("replace")}
                          className="slab-btn !py-1 !px-3 !text-[11px] disabled:opacity-45"
                        >
                          Replace Step
                        </button>
                        <button
                          type="button"
                          disabled={!editAnim.trim() || busyAction !== null}
                          onClick={() => void handleEditSegment("insert")}
                          className="slab-btn primary !py-1 !px-3 !text-[11px] disabled:opacity-45"
                        >
                          Insert Step
                        </button>
                      </div>
                    </div>
                  )}
                </>
              )}
            </div>

            {/* Right Info Panel: Placements, Events, Sequences */}
            <SidePanel title="Context" className="w-[275px] shrink-0">
              {!detail ? (
                <div className="text-xs" style={{ color: "var(--muted)" }}>
                  Select an NPC to inspect placements and events.
                </div>
              ) : (
                <div className="flex-1 min-h-0 overflow-y-auto space-y-3 text-xs pr-0.5">
                  {detail.placements.length > 0 && (
                    <div
                      className="p-2.5 rounded space-y-1.5"
                      style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                    >
                      <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                        Placements ({detail.placements.length})
                      </div>
                      {detail.placements.map((p, idx) => (
                        <div key={idx} className="text-[11px] space-y-0.5">
                          <div className="font-semibold">
                            {p.scene} {p.region ? `· ${p.region}` : ""}
                          </div>
                          <div className="text-[10px] font-mono" style={{ color: "var(--muted)" }}>
                            ({p.x.toFixed(1)}, {p.y.toFixed(1)}, {p.z.toFixed(1)}) · r={p.moveRadius.toFixed(1)}m
                          </div>
                        </div>
                      ))}
                    </div>
                  )}

                  {activeTable && activeTable.events.length > 0 && (
                    <div
                      className="p-2.5 rounded space-y-1.5"
                      style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                    >
                      <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                        Talk &amp; Near Events ({activeTable.events.length})
                      </div>
                      {activeTable.events.map((ev, idx) => (
                        <div key={idx} className="text-[11px]">
                          <span className="font-semibold">{ev.talkEvent || ev.eventName || ev.type}</span>
                          {ev.nearEvent && (
                            <span className="block text-[10px]" style={{ color: "var(--muted)" }}>
                              Near: {ev.nearEvent}
                            </span>
                          )}
                        </div>
                      ))}
                    </div>
                  )}

                  {detail.sequences.length > 0 && (
                    <div
                      className="p-2.5 rounded space-y-1.5"
                      style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                    >
                      <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                        Sequences ({detail.sequences.length})
                      </div>
                      {detail.sequences.slice(0, 6).map((seq) => (
                        <div key={seq.name} className="text-[10.5px]">
                          <div className="font-semibold truncate">{seq.name}</div>
                          <div className="truncate" style={{ color: "var(--muted)" }}>
                            {seq.clips.slice(0, 4).join(", ")}
                          </div>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              )}
            </SidePanel>
          </div>
        ) : subTab === "Places" ? (
          /* SUB-TAB 2: PLACES (Location Slots + Dialogue Lines + Live Canvas TextBoxPreview) */
          <div className="flex-1 min-h-0 flex flex-col gap-2.5">
            {/* Location Slot Chips */}
            <div className="flex flex-wrap gap-1.5 shrink-0">
              <button
                type="button"
                onClick={() => setSelectedSlotKey("__all__")}
                className="px-2.5 py-1 rounded text-xs cursor-pointer"
                style={{
                  background: selectedSlotKey === "__all__" ? "var(--accent)" : "var(--surface)",
                  color: selectedSlotKey === "__all__" ? "var(--on-accent)" : "var(--muted)",
                  border: `1px solid ${selectedSlotKey === "__all__" ? "var(--accent)" : "var(--border)"}`,
                  fontWeight: selectedSlotKey === "__all__" ? 700 : 500,
                }}
              >
                All Places ({detail?.lines.length ?? 0})
              </button>
              {(detail?.locationSlots ?? []).map((slot) => {
                const active = selectedSlotKey === slot.key;
                return (
                  <button
                    key={slot.key}
                    type="button"
                    onClick={() => setSelectedSlotKey(slot.key)}
                    className="px-2.5 py-1 rounded text-xs cursor-pointer"
                    style={{
                      background: active ? "var(--accent)" : "var(--surface)",
                      color: active ? "var(--on-accent)" : "var(--muted)",
                      border: `1px solid ${active ? "var(--accent)" : "var(--border)"}`,
                      fontWeight: active ? 700 : 500,
                    }}
                  >
                    {slot.title || slot.location}
                  </button>
                );
              })}
            </div>

            <div className="flex-1 min-h-0 grid grid-cols-1 lg:grid-cols-[1fr_460px] gap-3">
              {/* Place Dialogue Lines List */}
              <div
                className="rounded-md p-2.5 flex flex-col min-h-0 overflow-hidden"
                style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold mb-2 shrink-0" style={{ color: "var(--gold)" }}>
                  Dialogue Lines ({placeLines.length})
                </div>
                <div className="flex-1 min-h-0 overflow-y-auto space-y-1.5 pr-1">
                  {placeLines.length === 0 ? (
                    <div className="text-xs p-3" style={{ color: "var(--muted)" }}>
                      No dialogue lines indexed for this NPC.
                    </div>
                  ) : (
                    placeLines.map((line) => {
                      const active = selectedPlaceLine?.id === line.id;
                      return (
                        <button
                          key={line.id}
                          type="button"
                          onClick={() => {
                            setSelectedPlaceLine(line);
                            setLiveMarkupOverride(null);
                          }}
                          className="w-full text-left p-2.5 rounded cursor-pointer transition space-y-1"
                          style={{
                            background: active ? "var(--surface-alt)" : "var(--surface)",
                            border: `1px solid ${active ? "var(--gold-solid)" : "var(--border)"}`,
                          }}
                        >
                          <div className="flex items-center justify-between gap-2 text-[10.5px]">
                            <span className="font-bold truncate" style={{ color: "var(--gold)" }}>
                              {line.situation || line.label}
                            </span>
                            <span className="font-mono shrink-0" style={{ color: "var(--muted)" }}>
                              {line.label}
                            </span>
                          </div>
                          <div className="text-xs line-clamp-2 whitespace-pre-line">
                            {line.plainText}
                          </div>
                        </button>
                      );
                    })
                  )}
                </div>
              </div>

              {/* Live HTML5 Canvas TextBoxPreview + Markup Inspector */}
              <div
                className="rounded-md p-3 flex flex-col gap-2.5 min-h-0 overflow-y-auto"
                style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Live In-Game TextBox Preview
                </div>

                <TextBoxPreview
                  markup={
                    liveMarkupOverride ??
                    selectedPlaceLine?.markup ??
                    "Select a dialogue line on the left to preview it in the game's talk window."
                  }
                  speaker={detail?.friendlyName ?? activeNpcSummary?.friendlyName}
                  metrics={textBoxMetrics}
                  loadFontBytes={loadFontBytes}
                />

                <div className="space-y-1">
                  <div className="flex items-center justify-between text-[10.5px]">
                    <span className="font-bold" style={{ color: "var(--gold)" }}>
                      Live Markup Sandbox
                    </span>
                    <span style={{ color: "var(--muted)" }}>
                      Tags: {"{color:0}"}, {"{color:1}"}, {"{/color}"}, {"{page}"}, {"{size:80}"}
                    </span>
                  </div>
                  <textarea
                    rows={4}
                    value={liveMarkupOverride ?? selectedPlaceLine?.markup ?? ""}
                    onChange={(e) => setLiveMarkupOverride(e.target.value)}
                    placeholder="Test dialogue markup & line breaks live…"
                    className="w-full p-2 rounded text-xs font-mono outline-none resize-none"
                    style={{
                      background: "var(--surface)",
                      border: "1px solid var(--border)",
                      color: "var(--text)",
                    }}
                  />
                </div>
              </div>
            </div>
          </div>
        ) : (
          /* SUB-TAB 3: LINES (Global Quoted Search & Replace + Live Canvas TextBoxPreview) */
          <div className="flex-1 min-h-0 flex flex-col gap-2.5">
            {/* Search & Replace Bar */}
            <div
              className="p-3 rounded-md space-y-2 shrink-0"
              style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
            >
              <form
                onSubmit={(e) => {
                  e.preventDefault();
                  setReplacePreview(null);
                  setPreviewAfterMarkup(null);
                  setSubmittedQuery(searchQuery);
                }}
                className="flex flex-wrap items-center gap-2"
              >
                <div
                  className="flex-1 min-w-[220px] px-2.5 py-1.5 rounded flex items-center gap-2"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
                >
                  <Search size={13} />
                  <input
                    type="text"
                    value={searchQuery}
                    onChange={(e) => setSearchQuery(e.target.value)}
                    placeholder='Search all dialogue (e.g. "Hyrule" or Triforce)…'
                    className="bg-transparent outline-none flex-1 text-xs"
                    style={{ color: "var(--text)" }}
                  />
                </div>

                <button type="submit" className="slab-btn primary !py-1.5 !px-3 !text-xs">
                  {searching ? "Searching…" : "Search"}
                </button>

                <div className="flex items-center gap-2.5 text-[11px]" style={{ color: "var(--muted)" }}>
                  <label className="inline-flex items-center gap-1 cursor-pointer">
                    <input type="checkbox" checked={quoted} onChange={(e) => setQuoted(e.target.checked)} className="accent-[#10a5a0]" />
                    Exact “quoted”
                  </label>
                  <label className="inline-flex items-center gap-1 cursor-pointer">
                    <input type="checkbox" checked={matchCase} onChange={(e) => setMatchCase(e.target.checked)} className="accent-[#10a5a0]" />
                    Case
                  </label>
                  <label className="inline-flex items-center gap-1 cursor-pointer">
                    <input type="checkbox" checked={wholeWord} onChange={(e) => setWholeWord(e.target.checked)} className="accent-[#10a5a0]" />
                    Whole word
                  </label>
                  {(searchRes?.languages?.length ?? 0) > 1 && (
                    <select
                      value={lang}
                      onChange={(e) => setLang(e.target.value)}
                      className="px-1.5 py-0.5 rounded text-[11px] outline-none"
                      style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
                    >
                      {searchRes!.languages.map((l) => (
                        <option key={l} value={l}>
                          {l}
                        </option>
                      ))}
                    </select>
                  )}
                </div>
              </form>

              {/* Replace Row */}
              <div className="flex flex-wrap items-center gap-2 pt-1.5 border-t" style={{ borderColor: "var(--border)" }}>
                <input
                  type="text"
                  value={replacement}
                  onChange={(e) => setReplacement(e.target.value)}
                  placeholder="Replace matches with…"
                  className="flex-1 min-w-[200px] px-2.5 py-1.5 rounded text-xs outline-none"
                  style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
                />
                <button
                  type="button"
                  disabled={!(submittedQuery || searchQuery).trim() || busyAction !== null}
                  onClick={() => void handleDialogueReplace(true)}
                  className="slab-btn !py-1.5 !px-3 !text-xs disabled:opacity-45"
                >
                  Dry-Run Preview
                </button>
                <button
                  type="button"
                  disabled={!(submittedQuery || searchQuery).trim() || !workingMod || busyAction !== null}
                  onClick={() => void handleDialogueReplace(false)}
                  className="slab-btn primary !py-1.5 !px-3 !text-xs disabled:opacity-45"
                >
                  <Replace size={12} /> Apply to Mod
                </button>
              </div>
            </div>

            {/* Results + Live TextBox Preview */}
            <div className="flex-1 min-h-0 grid grid-cols-1 lg:grid-cols-[1fr_460px] gap-3">
              {/* Hits or Dry-Run Previews */}
              <div
                className="rounded-md p-2.5 flex flex-col min-h-0 overflow-hidden"
                style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
              >
                {replacePreview ? (
                  <>
                    <div className="flex items-center justify-between text-[11px] mb-2 shrink-0">
                      <span className="font-bold flex items-center gap-1.5" style={{ color: "var(--good)" }}>
                        <CheckCircle2 size={12} />
                        {replacePreview.dryRun ? "Dry-run: " : "Applied: "}
                        {replacePreview.replacedCount} of {replacePreview.matchCount} lines
                      </span>
                      {replacePreview.overflowCount > 0 && (
                        <span className="font-semibold flex items-center gap-1" style={{ color: "var(--warn)" }}>
                          <AlertTriangle size={12} /> {replacePreview.overflowCount} overflow
                        </span>
                      )}
                    </div>
                    <div className="flex-1 min-h-0 overflow-y-auto space-y-1.5 pr-1">
                      {replacePreview.previews.map((p) => (
                        <button
                          key={p.id}
                          type="button"
                          onClick={() => {
                            setPreviewAfterMarkup(p.after ?? p.before);
                            setSelectedHit({
                              id: p.id,
                              file: p.file,
                              label: p.label,
                              character: p.character,
                              characterName: p.character,
                              situation: p.label,
                              markup: p.after ?? p.before,
                              plainText: p.after ?? p.before,
                              bySwap: false,
                              ranges: [],
                            });
                          }}
                          className="w-full text-left p-2.5 rounded space-y-1 cursor-pointer"
                          style={{
                            background: "var(--surface)",
                            border: `1px solid ${p.overflows ? "var(--warn)" : "var(--border)"}`,
                          }}
                        >
                          <div className="flex items-center justify-between text-[10.5px]">
                            <span className="font-bold" style={{ color: "var(--gold)" }}>
                              {p.character || p.file} · {p.label}
                            </span>
                            {p.overflows && (
                              <span style={{ color: "var(--warn)" }}>⚠ Overflow</span>
                            )}
                          </div>
                          <div className="text-[11px] line-through opacity-65">{p.before}</div>
                          {p.after && (
                            <div className="text-xs font-semibold" style={{ color: "var(--good)" }}>
                              {p.after}
                            </div>
                          )}
                        </button>
                      ))}
                    </div>
                  </>
                ) : (
                  <>
                    <div className="text-[11px] font-bold mb-2 shrink-0" style={{ color: "var(--gold)" }}>
                      {searchRes
                        ? `Matches (${searchRes.hits.length} of ${searchRes.totalHits})`
                        : "Search Results"}
                    </div>
                    <div className="flex-1 min-h-0 overflow-y-auto space-y-1.5 pr-1">
                      {!submittedQuery ? (
                        <div className="text-xs p-3" style={{ color: "var(--muted)" }}>
                          Type a word or phrase above and press Enter to search every dialogue box in
                          the game.
                        </div>
                      ) : searching ? (
                        <div className="text-xs p-3" style={{ color: "var(--muted)" }}>
                          Searching EventFlowMsg files…
                        </div>
                      ) : (searchRes?.hits.length ?? 0) === 0 ? (
                        <div className="text-xs p-3" style={{ color: "var(--muted)" }}>
                          No dialogue matches found for “{submittedQuery}”.
                        </div>
                      ) : (
                        searchRes!.hits.map((hit) => {
                          const active = selectedHit?.id === hit.id;
                          return (
                            <button
                              key={hit.id}
                              type="button"
                              onClick={() => {
                                setSelectedHit(hit);
                                setPreviewAfterMarkup(null);
                              }}
                              className="w-full text-left p-2.5 rounded space-y-1 cursor-pointer transition"
                              style={{
                                background: active ? "var(--surface-alt)" : "var(--surface)",
                                border: `1px solid ${active ? "var(--gold-solid)" : "var(--border)"}`,
                              }}
                            >
                              <div className="flex items-center justify-between gap-2 text-[10.5px]">
                                <span className="font-bold truncate" style={{ color: "var(--gold)" }}>
                                  {hit.characterName || hit.character || hit.file}
                                  {hit.situation ? ` · ${hit.situation}` : ""}
                                </span>
                                <span className="font-mono shrink-0" style={{ color: "var(--muted)" }}>
                                  {hit.label}
                                </span>
                              </div>
                              <div className="text-xs line-clamp-2 whitespace-pre-line">
                                {hit.plainText}
                              </div>
                            </button>
                          );
                        })
                      )}
                    </div>
                  </>
                )}
              </div>

              {/* Right Live Canvas TextBoxPreview */}
              <div
                className="rounded-md p-3 flex flex-col gap-2.5 min-h-0"
                style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
              >
                <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
                  Live Dialogue Box Preview
                </div>
                <TextBoxPreview
                  markup={
                    previewAfterMarkup ??
                    selectedHit?.markup ??
                    "Select any search result to render it with the Switch 2 game font & talk window."
                  }
                  speaker={selectedHit?.characterName || selectedHit?.character}
                  metrics={textBoxMetrics}
                  loadFontBytes={loadFontBytes}
                />
                {selectedHit && (
                  <div
                    className="p-2.5 rounded text-[11px] space-y-1"
                    style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
                  >
                    <div className="font-mono truncate" style={{ color: "var(--muted)" }}>
                      {selectedHit.file} :: {selectedHit.label}
                    </div>
                    <div className="font-mono text-[10.5px] whitespace-pre-wrap break-words">
                      {previewAfterMarkup ?? selectedHit.markup}
                    </div>
                  </div>
                )}
              </div>
            </div>
          </div>
        )}
      </section>
    </div>
  );
}
