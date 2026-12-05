import { useCallback, useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  CheckCircle2,
  Pause,
  Play,
  RotateCcw,
  Search,
  Sparkles,
  Trash2,
  Upload,
  Volume2,
  Wand2,
} from "lucide-react";
import type { SidecarApi } from "../lib/api";
import { studioAudioPlayer, type AudioPlaybackState } from "../lib/audioPlayer";
import { pickFileDialog } from "../lib/native";
import type {
  AudioCueDto,
  ModDto,
  VoiceSwapCandidateDto,
  VoiceSwapPlanResponse,
} from "../lib/types";
import { useStudioStore } from "../store/studioStore";
import { SidePanel } from "../components/shell/SidePanel";
import { AudioPlayerBar } from "../components/audio/AudioPlayerBar";

interface AudioViewProps {
  api: SidecarApi;
  workingMod: ModDto | null;
}

function fmtDur(sec: number): string {
  if (!Number.isFinite(sec) || sec <= 0) return "0:00";
  if (sec < 10) return `${sec.toFixed(1)}s`;
  const m = Math.floor(sec / 60);
  const s = Math.floor(sec % 60);
  return `${m}:${s < 10 ? "0" : ""}${s}`;
}

export function AudioView({ api, workingMod }: AudioViewProps) {
  const queryClient = useQueryClient();
  const pushToast = useStudioStore((s) => s.pushToast);

  // Left: Banks state
  const [selectedCategory, setSelectedCategory] = useState("All");
  const [bankFilter, setBankFilter] = useState("");
  const [selectedBankId, setSelectedBankId] = useState<string | null>(null);

  // Center: Cues & playback state
  const [cueQuery, setCueQuery] = useState("");
  const [modifiedOnly, setModifiedOnly] = useState(false);
  const [selectedCueId, setSelectedCueId] = useState<string | null>(null);
  const [shuffle, setShuffle] = useState(false);
  const [playerState, setPlayerState] = useState<AudioPlaybackState>(() =>
    studioAudioPlayer.getState(),
  );
  const [busyCue, setBusyCue] = useState<string | null>(null);

  // Right: Voice swap state
  const [voiceTarget, setVoiceTarget] = useState<"Player_Adult" | "Player_Child">("Player_Adult");
  const [voiceLang, setVoiceLang] = useState("USen");
  const [voiceFilter, setVoiceFilter] = useState("");
  const [selectedVoice, setSelectedVoice] = useState<VoiceSwapCandidateDto | null>(null);
  const [voicePlan, setVoicePlan] = useState<VoiceSwapPlanResponse | null>(null);
  const [voiceBusy, setVoiceBusy] = useState<"plan" | "apply" | "remove" | null>(null);

  useEffect(() => {
    return studioAudioPlayer.subscribe(setPlayerState);
  }, []);

  // Stop audio when unmounting AudioView? Keep playing if user browses? Clean pause on unmount avoids phantom audio.
  useEffect(() => {
    return () => {
      studioAudioPlayer.setOnEnded(null);
    };
  }, []);

  const { data: banksRes, isLoading: banksLoading } = useQuery({
    queryKey: ["audio-banks", workingMod?.id ?? ""],
    staleTime: 60_000,
    queryFn: () => api.getAudioBanks(workingMod?.id),
  });

  const categories = useMemo(() => {
    const raw = banksRes?.categories ?? [];
    return ["All", ...raw];
  }, [banksRes]);

  const filteredBanks = useMemo(() => {
    const list = banksRes?.banks ?? [];
    const q = bankFilter.trim().toLowerCase();
    return list.filter((b) => {
      if (selectedCategory !== "All" && b.category.toLowerCase() !== selectedCategory.toLowerCase()) {
        return false;
      }
      if (!q) return true;
      return (
        b.name.toLowerCase().includes(q) ||
        b.group.toLowerCase().includes(q) ||
        b.category.toLowerCase().includes(q)
      );
    });
  }, [banksRes, selectedCategory, bankFilter]);

  const activeBank = useMemo(() => {
    if (filteredBanks.length === 0) return null;
    return filteredBanks.find((b) => b.id === selectedBankId) ?? filteredBanks[0];
  }, [filteredBanks, selectedBankId]);

  useEffect(() => {
    if (activeBank && activeBank.id !== selectedBankId) {
      setSelectedBankId(activeBank.id);
    }
  }, [activeBank, selectedBankId]);

  const { data: cuesRes, isLoading: cuesLoading } = useQuery({
    queryKey: [
      "audio-cues",
      activeBank?.id ?? "",
      cueQuery.trim(),
      workingMod?.id ?? "",
    ],
    enabled: Boolean(activeBank?.id || cueQuery.trim()),
    staleTime: 30_000,
    queryFn: () =>
      api.getAudioCues({
        bank: cueQuery.trim() ? undefined : activeBank?.id,
        category:
          cueQuery.trim() && selectedCategory !== "All" ? selectedCategory : undefined,
        q: cueQuery.trim() || undefined,
        mod: workingMod?.id,
        limit: 500,
      }),
  });

  const cues = useMemo(() => {
    const list = cuesRes?.cues ?? [];
    return modifiedOnly ? list.filter((c) => c.modified) : list;
  }, [cuesRes, modifiedOnly]);

  const playCue = useCallback(
    (cue: AudioCueDto) => {
      setSelectedCueId(cue.cue);
      const cacheKey = `${workingMod?.id ?? "vanilla"}::${cue.bank}::${cue.cue}::${cue.pickType}::${cue.pickValue ?? ""}`;
      if (playerState.key === cacheKey && playerState.playing) {
        studioAudioPlayer.togglePlayPause();
        return;
      }
      void studioAudioPlayer.playBuffer(cacheKey, cue.name || cue.cue, () =>
        api.fetchAudioWav({
          cue: cue.cue,
          bank: cue.bank,
          mod: workingMod?.id,
        }),
      );
    },
    [api, workingMod?.id, playerState.key, playerState.playing],
  );

  const stepCue = useCallback(
    (delta: number) => {
      if (cues.length === 0) return;
      if (shuffle && delta > 0) {
        const pick = cues[Math.floor(Math.random() * cues.length)];
        if (pick) playCue(pick);
        return;
      }
      const idx = cues.findIndex((c) => c.cue === selectedCueId);
      const nextIdx =
        idx < 0 ? 0 : (idx + delta + cues.length) % cues.length;
      playCue(cues[nextIdx]);
    },
    [cues, selectedCueId, shuffle, playCue],
  );

  // Keyboard shortcuts (Space, Left/Right ±5s, R repeat)
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      const tag = (e.target as HTMLElement | null)?.tagName;
      if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return;
      if (e.code === "Space") {
        e.preventDefault();
        if (playerState.duration > 0) studioAudioPlayer.togglePlayPause();
        else if (cues[0]) playCue(cues[0]);
      } else if (e.key === "ArrowLeft" && !e.metaKey && !e.ctrlKey) {
        e.preventDefault();
        studioAudioPlayer.seek(playerState.position - 5);
      } else if (e.key === "ArrowRight" && !e.metaKey && !e.ctrlKey) {
        e.preventDefault();
        studioAudioPlayer.seek(playerState.position + 5);
      } else if (e.key.toLowerCase() === "r" && !e.metaKey && !e.ctrlKey) {
        studioAudioPlayer.setRepeat(!playerState.repeat);
      }
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [playerState.duration, playerState.position, playerState.repeat, cues, playCue]);

  const handleReplaceCue = async (cue: AudioCueDto) => {
    if (!workingMod) {
      pushToast({ tone: "warn", text: "Select or create a working mod first to replace audio." });
      return;
    }
    const picked = await pickFileDialog({
      title: `Replace "${cue.name || cue.cue}" with WAV / OGG / BWAV`,
      filters: [{ name: "Audio Files", extensions: ["wav", "ogg", "bwav"] }],
    });
    if (!picked) return;
    setBusyCue(cue.cue);
    try {
      const res = await api.replaceAudio({
        cue: cue.cue,
        sourceFile: picked,
        mod: workingMod.id,
      });
      studioAudioPlayer.invalidateCache(`${workingMod.id}::`);
      pushToast({
        tone: "good",
        text: `Replaced "${cue.name || cue.cue}" (${res.writtenCount} bank file(s) updated).`,
      });
      void queryClient.invalidateQueries({ queryKey: ["audio-cues"] });
      void queryClient.invalidateQueries({ queryKey: ["audio-banks"] });
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Audio replace failed" });
    } finally {
      setBusyCue(null);
    }
  };

  const handleRestoreCue = async (cue: AudioCueDto) => {
    if (!workingMod) return;
    setBusyCue(cue.cue);
    try {
      await api.restoreAudio({ cue: cue.cue, mod: workingMod.id });
      studioAudioPlayer.invalidateCache(`${workingMod.id}::`);
      pushToast({ tone: "good", text: `Restored "${cue.name || cue.cue}" to vanilla audio.` });
      void queryClient.invalidateQueries({ queryKey: ["audio-cues"] });
      void queryClient.invalidateQueries({ queryKey: ["audio-banks"] });
      void queryClient.invalidateQueries({ queryKey: ["mods"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Restore failed" });
    } finally {
      setBusyCue(null);
    }
  };

  // Voice Swap Queries & Handlers
  const { data: voiceRes, isLoading: voiceLoading } = useQuery({
    queryKey: ["voice-swap-candidates", voiceLang],
    staleTime: 120_000,
    queryFn: () => api.getVoiceSwapCandidates(voiceLang),
  });

  const filteredVoices = useMemo(() => {
    const list = voiceRes?.candidates ?? [];
    const q = voiceFilter.trim().toLowerCase();
    if (!q) return list;
    return list.filter(
      (c) =>
        c.name.toLowerCase().includes(q) ||
        c.bankName.toLowerCase().includes(q) ||
        c.id.toLowerCase().includes(q),
    );
  }, [voiceRes, voiceFilter]);

  const handlePlanVoiceSwap = async () => {
    if (!selectedVoice) return;
    setVoiceBusy("plan");
    try {
      const res = await api.planVoiceSwap({
        sourceId: selectedVoice.id,
        target: voiceTarget,
        lang: voiceLang,
      });
      setVoicePlan(res);
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Voice swap plan failed" });
    } finally {
      setVoiceBusy(null);
    }
  };

  const handleApplyVoiceSwap = async () => {
    if (!selectedVoice || !workingMod) {
      pushToast({ tone: "warn", text: "Pick a voice candidate and a working mod first." });
      return;
    }
    setVoiceBusy("apply");
    try {
      await api.applyVoiceSwap({
        sourceId: selectedVoice.id,
        target: voiceTarget,
        mod: workingMod.id,
        lang: voiceLang,
      });
      studioAudioPlayer.invalidateCache(`${workingMod.id}::`);
      pushToast({
        tone: "info",
        text: `Applying ${selectedVoice.name} voice onto ${voiceTarget} in "${workingMod.name}"…`,
      });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Voice swap failed" });
    } finally {
      setVoiceBusy(null);
    }
  };

  const handleRemoveVoiceSwap = async () => {
    if (!workingMod) return;
    setVoiceBusy("remove");
    try {
      const res = await api.removeVoiceSwap({ target: voiceTarget, mod: workingMod.id });
      studioAudioPlayer.invalidateCache(`${workingMod.id}::`);
      setVoicePlan(null);
      pushToast({
        tone: "good",
        text:
          res.removed.length > 0
            ? `Removed voice swap for ${voiceTarget} (${res.removed.length} file(s)).`
            : `No custom voice swap files found for ${voiceTarget}.`,
      });
      void queryClient.invalidateQueries({ queryKey: ["audio-banks"] });
      void queryClient.invalidateQueries({ queryKey: ["audio-cues"] });
    } catch (err) {
      pushToast({ tone: "bad", text: err instanceof Error ? err.message : "Remove voice swap failed" });
    } finally {
      setVoiceBusy(null);
    }
  };

  return (
    <div className="flex-1 min-h-0 flex gap-3 px-3 pb-2.5 pt-0.5">
      {/* LEFT: Sound & Voice Banks */}
      <SidePanel
        title="Sound Banks"
        className="w-[295px] shrink-0"
        headerRight={
          banksRes && (
            <span className="text-[10.5px] font-mono" style={{ color: "var(--muted)" }}>
              {banksRes.totalCues.toLocaleString()} cues
            </span>
          )
        }
      >
        <div
          className="mb-2 px-2.5 py-1.5 rounded text-xs flex items-center gap-2 shrink-0"
          style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
        >
          <Search size={13} />
          <input
            type="text"
            value={bankFilter}
            onChange={(e) => setBankFilter(e.target.value)}
            placeholder="Filter banks (Link, Hyrule, BGM…)"
            className="bg-transparent outline-none flex-1 text-xs"
            style={{ color: "var(--text)" }}
          />
        </div>

        {/* Category Pills */}
        <div className="flex flex-wrap gap-1 mb-2 shrink-0">
          {categories.map((c) => (
            <button
              key={c}
              type="button"
              onClick={() => setSelectedCategory(c)}
              className="px-2 py-0.5 rounded text-[11px] cursor-pointer"
              style={{
                background: selectedCategory === c ? "var(--accent)" : "var(--surface)",
                color: selectedCategory === c ? "var(--on-accent)" : "var(--muted)",
                border: `1px solid ${selectedCategory === c ? "var(--accent)" : "var(--border)"}`,
                fontWeight: selectedCategory === c ? 700 : 500,
              }}
            >
              {c}
            </button>
          ))}
        </div>

        {/* Bank List */}
        {banksLoading ? (
          <div className="flex-1 flex flex-col items-center justify-center gap-2 p-4">
            <div className="magic-meter-track w-44">
              <div className="magic-meter-indeterminate" />
            </div>
            <span className="text-xs" style={{ color: "var(--muted)" }}>
              Indexing BARS sound banks…
            </span>
          </div>
        ) : (
          <div className="flex-1 min-h-0 overflow-y-auto space-y-1 pr-0.5">
            {filteredBanks.map((b) => {
              const active = activeBank?.id === b.id;
              return (
                <button
                  key={b.id}
                  type="button"
                  onClick={() => {
                    setSelectedBankId(b.id);
                    setCueQuery("");
                  }}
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
                      {b.name}
                    </div>
                    <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
                      {b.category}
                      {b.group && b.group !== b.name ? ` · ${b.group}` : ""} · {b.cueCount} cues
                    </div>
                  </div>
                  {b.modifiedCount > 0 && (
                    <span
                      className="px-1.5 py-0.5 rounded text-[10px] font-bold shrink-0"
                      style={{
                        background: "rgba(232,196,112,0.18)",
                        border: "1px solid var(--gold-solid)",
                        color: "var(--gold)",
                      }}
                    >
                      {b.modifiedCount}
                    </span>
                  )}
                </button>
              );
            })}
          </div>
        )}
      </SidePanel>

      {/* CENTER: Cue Table + Web Audio Player Bar */}
      <section className="flex-1 min-w-0 flex flex-col gap-2.5">
        {/* Cue Search & Filter Header */}
        <div
          className="px-3.5 py-2.5 rounded-md flex flex-wrap items-center justify-between gap-2.5 shrink-0"
          style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
        >
          <div className="flex items-center gap-2 min-w-0">
            <Volume2 size={16} style={{ color: "var(--gold)" }} />
            <h2 className="text-sm font-bold truncate" style={{ color: "var(--gold)" }}>
              {cueQuery.trim()
                ? `Search: "${cueQuery.trim()}"`
                : (activeBank?.name ?? "Audio Cues")}
            </h2>
            <span className="text-[11px] font-mono" style={{ color: "var(--muted)" }}>
              ({cues.length}
              {cuesRes?.total && cuesRes.total > cues.length ? ` of ${cuesRes.total}` : ""})
            </span>
          </div>

          <div className="flex items-center gap-2">
            <div
              className="px-2.5 py-1 rounded flex items-center gap-1.5 w-56"
              style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
            >
              <Search size={12} />
              <input
                type="text"
                value={cueQuery}
                onChange={(e) => setCueQuery(e.target.value)}
                placeholder="Search all cues (Ocarina, Attack…)"
                className="bg-transparent outline-none flex-1 text-xs"
                style={{ color: "var(--text)" }}
              />
            </div>

            <label
              className="inline-flex items-center gap-1.5 text-[11px] cursor-pointer shrink-0"
              style={{ color: "var(--muted)" }}
            >
              <input
                type="checkbox"
                checked={modifiedOnly}
                onChange={(e) => setModifiedOnly(e.target.checked)}
                className="accent-[#10a5a0] cursor-pointer"
              />
              Modified only
            </label>
          </div>
        </div>

        {/* Cue Table */}
        <div
          className="flex-1 min-h-0 rounded-md overflow-hidden flex flex-col"
          style={{ background: "var(--panel)", border: "1px solid var(--border)" }}
        >
          {/* Column Header */}
          <div
            className="grid grid-cols-[40px_1fr_76px_132px_138px] gap-2 px-3 py-1.5 text-[10.5px] font-bold uppercase tracking-wide border-b shrink-0"
            style={{
              background: "var(--surface)",
              borderColor: "var(--border)",
              color: "var(--muted)",
            }}
          >
            <span />
            <span>Cue</span>
            <span className="text-right">Length</span>
            <span>Format</span>
            <span className="text-right">Actions</span>
          </div>

          <div className="flex-1 min-h-0 overflow-y-auto divide-y" style={{ borderColor: "var(--border)" }}>
            {cuesLoading ? (
              <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                Loading cues…
              </div>
            ) : cues.length === 0 ? (
              <div className="p-6 text-center text-xs" style={{ color: "var(--muted)" }}>
                No sound cues match the current bank or filter.
              </div>
            ) : (
              cues.map((c) => {
                const isSelected = selectedCueId === c.cue;
                const isThisPlaying =
                  playerState.playing &&
                  playerState.key?.includes(`::${c.cue}::`);
                return (
                  <div
                    key={`${c.bank}::${c.cue}`}
                    onClick={() => setSelectedCueId(c.cue)}
                    onDoubleClick={() => playCue(c)}
                    className="grid grid-cols-[40px_1fr_76px_132px_138px] gap-2 items-center px-3 py-1.5 text-xs transition cursor-pointer"
                    style={{
                      background: isSelected ? "var(--surface-alt)" : "transparent",
                      borderColor: "rgba(255,255,255,0.05)",
                    }}
                  >
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        playCue(c);
                      }}
                      className="w-7 h-7 rounded-full flex items-center justify-center cursor-pointer transition"
                      style={{
                        background: isThisPlaying ? "var(--gold)" : "var(--surface)",
                        color: isThisPlaying ? "var(--back)" : "var(--gold)",
                        border: `1px solid ${isThisPlaying ? "var(--gold)" : "var(--border)"}`,
                      }}
                      title={isThisPlaying ? "Pause" : `Play ${c.name || c.cue}`}
                    >
                      {isThisPlaying ? <Pause size={12} /> : <Play size={12} />}
                    </button>

                    <div className="min-w-0">
                      <div className="flex items-center gap-1.5 min-w-0">
                        <span
                          className="font-semibold truncate"
                          style={{ color: isSelected ? "var(--gold)" : "var(--text)" }}
                        >
                          {c.name || c.cue}
                        </span>
                        {c.modified && (
                          <span
                            className="px-1.5 py-0.2 rounded text-[9.5px] font-bold shrink-0"
                            style={{
                              background: "rgba(232,196,112,0.18)",
                              border: "1px solid var(--gold-solid)",
                              color: "var(--gold)",
                            }}
                          >
                            Modded
                          </span>
                        )}
                      </div>
                      <div className="text-[10px] font-mono truncate" style={{ color: "var(--muted)" }}>
                        {c.cue}
                        {c.pickValue ? ` → ${c.pickValue}` : ""}
                      </div>
                    </div>

                    <div className="text-right font-mono text-[11px]" style={{ color: "var(--text)" }}>
                      {fmtDur(c.duration)}
                    </div>

                    <div className="text-[10.5px] truncate" style={{ color: "var(--muted)" }}>
                      {Math.round(c.sampleRate / 1000)}kHz · {c.channels}ch
                      {c.loops ? " · Loop" : ""}
                    </div>

                    <div
                      className="flex items-center justify-end gap-1"
                      onClick={(e) => e.stopPropagation()}
                    >
                      <button
                        type="button"
                        disabled={busyCue === c.cue}
                        onClick={() => void handleReplaceCue(c)}
                        className="slab-btn !py-0.5 !px-2 !text-[10.5px]"
                        title="Replace this cue with a .wav / .ogg / .bwav file"
                      >
                        <Upload size={10} /> Replace
                      </button>
                      {c.modified && (
                        <button
                          type="button"
                          disabled={busyCue === c.cue}
                          onClick={() => void handleRestoreCue(c)}
                          className="slab-btn !py-0.5 !px-1.5 !text-[10.5px]"
                          title="Restore vanilla audio"
                        >
                          <RotateCcw size={10} />
                        </button>
                      )}
                    </div>
                  </div>
                );
              })
            )}
          </div>
        </div>

        {/* Bottom Authentic Triforce Web Audio Player Bar */}
        <AudioPlayerBar
          state={playerState}
          shuffle={shuffle}
          onToggleShuffle={() => setShuffle((v) => !v)}
          onPrevious={() => stepCue(-1)}
          onPlayPause={() => {
            if (playerState.duration > 0) studioAudioPlayer.togglePlayPause();
            else if (cues[0]) playCue(cues[0]);
          }}
          onNext={() => stepCue(1)}
          onToggleRepeat={() => studioAudioPlayer.setRepeat(!playerState.repeat)}
          onSeek={(sec) => studioAudioPlayer.seek(sec)}
        />
      </section>

      {/* RIGHT: Voice Swap Studio */}
      <SidePanel title="Voice Swap" className="w-[310px] shrink-0">
        <div className="flex-1 min-h-0 flex flex-col gap-2.5 text-xs overflow-y-auto pr-0.5">
          {/* Target Link Toggle */}
          <div className="space-y-1 shrink-0">
            <div className="text-[11px] font-bold" style={{ color: "var(--gold)" }}>
              Target Player Voice
            </div>
            <div
              className="grid grid-cols-2 p-0.5 rounded text-[11px]"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              {(["Player_Adult", "Player_Child"] as const).map((t) => (
                <button
                  key={t}
                  type="button"
                  onClick={() => {
                    setVoiceTarget(t);
                    setVoicePlan(null);
                  }}
                  className="py-1 rounded cursor-pointer font-semibold"
                  style={{
                    background: voiceTarget === t ? "var(--accent)" : "transparent",
                    color: voiceTarget === t ? "var(--on-accent)" : "var(--muted)",
                  }}
                >
                  {t === "Player_Adult" ? "Adult Link" : "Young Link"}
                </button>
              ))}
            </div>
          </div>

          {/* Language Selector */}
          {(voiceRes?.languages?.length ?? 0) > 1 && (
            <div className="flex items-center justify-between gap-2 text-[11px] shrink-0">
              <span style={{ color: "var(--muted)" }}>Language</span>
              <select
                value={voiceLang}
                onChange={(e) => {
                  setVoiceLang(e.target.value);
                  setVoicePlan(null);
                }}
                className="px-2 py-0.5 rounded text-[11px] outline-none"
                style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--text)" }}
              >
                {voiceRes!.languages.map((l) => (
                  <option key={l} value={l}>
                    {l}
                  </option>
                ))}
              </select>
            </div>
          )}

          {/* Voice Candidate Filter */}
          <div
            className="px-2 py-1 rounded flex items-center gap-1.5 shrink-0"
            style={{ background: "var(--surface)", border: "1px solid var(--border)", color: "var(--muted)" }}
          >
            <Search size={12} />
            <input
              type="text"
              value={voiceFilter}
              onChange={(e) => setVoiceFilter(e.target.value)}
              placeholder="Filter character voices…"
              className="bg-transparent outline-none flex-1 text-[11.5px]"
              style={{ color: "var(--text)" }}
            />
          </div>

          {/* Candidate List */}
          <div
            className="max-h-[195px] min-h-[100px] overflow-y-auto rounded p-1 space-y-0.5 shrink-0"
            style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
          >
            {voiceLoading ? (
              <div className="p-2 text-[11px]" style={{ color: "var(--muted)" }}>
                Scanning voice banks…
              </div>
            ) : filteredVoices.length === 0 ? (
              <div className="p-2 text-[11px]" style={{ color: "var(--muted)" }}>
                No matching character voice banks.
              </div>
            ) : (
              filteredVoices.map((v) => {
                const active = selectedVoice?.id === v.id;
                return (
                  <button
                    key={v.id}
                    type="button"
                    onClick={() => {
                      setSelectedVoice(v);
                      setVoicePlan(null);
                    }}
                    className="w-full text-left px-2 py-1.5 rounded cursor-pointer transition"
                    style={{
                      background: active ? "var(--surface-alt)" : "transparent",
                      borderLeft: active ? "2.5px solid var(--gold-solid)" : "2.5px solid transparent",
                    }}
                  >
                    <div
                      className="text-[11.5px] font-semibold truncate"
                      style={{ color: active ? "var(--gold)" : "var(--text)" }}
                    >
                      {v.name}
                    </div>
                    <div className="text-[10px] truncate" style={{ color: "var(--muted)" }}>
                      {v.bankName} · {v.how}
                    </div>
                  </button>
                );
              })
            )}
          </div>

          {/* Actions */}
          <div className="grid grid-cols-2 gap-1.5 shrink-0">
            <button
              type="button"
              disabled={!selectedVoice || voiceBusy !== null}
              onClick={() => void handlePlanVoiceSwap()}
              className="slab-btn !py-1.5 !text-[11px] disabled:opacity-45"
            >
              <Sparkles size={12} /> {voiceBusy === "plan" ? "Planning…" : "Plan Swap"}
            </button>
            <button
              type="button"
              disabled={!selectedVoice || !workingMod || voiceBusy !== null}
              onClick={() => void handleApplyVoiceSwap()}
              className="slab-btn primary !py-1.5 !text-[11px] disabled:opacity-45"
            >
              <Wand2 size={12} /> {voiceBusy === "apply" ? "Applying…" : "Apply Voice"}
            </button>
          </div>

          {/* Dry-Run Voice Plan Preview */}
          {voicePlan && (
            <div
              className="p-2.5 rounded space-y-1.5 shrink-0"
              style={{ background: "var(--surface)", border: "1px solid var(--accent)" }}
            >
              <div className="flex items-center gap-1 text-[11px] font-bold" style={{ color: "var(--good)" }}>
                <CheckCircle2 size={12} /> {voicePlan.replacedCount}/{voicePlan.totalCount} cues mapped
              </div>
              <div className="text-[11px] leading-snug">{voicePlan.summary}</div>
              {voicePlan.notes.slice(0, 2).map((n, i) => (
                <div key={i} className="text-[10.5px]" style={{ color: "var(--muted)" }}>
                  • {n}
                </div>
              ))}
              {voicePlan.cues.length > 0 && (
                <div className="max-h-[120px] overflow-y-auto space-y-0.5 pt-1 border-t" style={{ borderColor: "var(--border)" }}>
                  {voicePlan.cues.slice(0, 14).map((c, idx) => (
                    <div key={idx} className="flex items-center justify-between gap-1 text-[10px] font-mono">
                      <span className="truncate">{c.cue}</span>
                      <span className="truncate text-right" style={{ color: "var(--gold)" }}>
                        {c.sourceClip || c.reason}
                      </span>
                    </div>
                  ))}
                </div>
              )}
            </div>
          )}

          {/* Remove existing voice swap */}
          <button
            type="button"
            disabled={!workingMod || voiceBusy !== null}
            onClick={() => void handleRemoveVoiceSwap()}
            className="slab-btn danger !py-1.5 !text-[11px] mt-auto shrink-0 disabled:opacity-45"
          >
            <Trash2 size={11} /> Remove {voiceTarget === "Player_Adult" ? "Adult" : "Young"} Link Voice Swap
          </button>
        </div>
      </SidePanel>
    </div>
  );
}
