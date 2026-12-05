import { useEffect, useRef, useState } from "react";
import { Repeat, Shuffle, SkipBack, SkipForward } from "lucide-react";
import type { AudioPlaybackState } from "../../lib/audioPlayer";

interface AudioPlayerBarProps {
  state: AudioPlaybackState;
  shuffle: boolean;
  onToggleShuffle: () => void;
  onPrevious: () => void;
  onPlayPause: () => void;
  onNext: () => void;
  onToggleRepeat: () => void;
  onSeek: (seconds: number) => void;
}

function formatAudioTime(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  const m = Math.floor(s / 60);
  const rem = s % 60;
  return `${m}:${rem < 10 ? "0" : ""}${rem}`;
}

/**
 * Authentic port of src/Gui/Audio/AudioPlayerBar.cs:
 * Centered Shuffle / Previous / Metallic-Gold Triforce Play / Next / Repeat buttons
 * over a seekable waveform + time readout bar.
 */
export function AudioPlayerBar({
  state,
  shuffle,
  onToggleShuffle,
  onPrevious,
  onPlayPause,
  onNext,
  onToggleRepeat,
  onSeek,
}: AudioPlayerBarProps) {
  const trackRef = useRef<HTMLDivElement>(null);
  const [dragging, setDragging] = useState(false);

  const seekFromClientX = (clientX: number) => {
    const el = trackRef.current;
    if (!el || state.duration <= 0) return;
    const rect = el.getBoundingClientRect();
    const frac = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
    onSeek(frac * state.duration);
  };

  useEffect(() => {
    if (!dragging) return;
    const onMove = (e: MouseEvent) => seekFromClientX(e.clientX);
    const onUp = () => setDragging(false);
    window.addEventListener("mousemove", onMove);
    window.addEventListener("mouseup", onUp);
    return () => {
      window.removeEventListener("mousemove", onMove);
      window.removeEventListener("mouseup", onUp);
    };
  });

  const progress = state.duration > 0 ? Math.min(1, state.position / state.duration) : 0;

  return (
    <div
      className="px-4 py-2.5 rounded-md flex flex-col gap-2 shrink-0 select-none"
      style={{
        background: "var(--surface)",
        border: "1px solid var(--gold-solid)",
        boxShadow: "0 4px 14px rgba(0,0,0,0.28)",
      }}
    >
      {/* Top Info + Centered Transport Controls */}
      <div className="flex items-center justify-between gap-3">
        <div className="min-w-0 flex-1">
          <div className="text-xs font-bold truncate" style={{ color: "var(--gold)" }}>
            {state.label || "No sound selected"}
          </div>
          <div className="text-[10.5px] truncate" style={{ color: state.error ? "var(--bad)" : "var(--muted)" }}>
            {state.error
              ? state.error
              : state.loading
                ? "Decoding DSP-ADPCM → PCM…"
                : state.duration > 0
                  ? `${state.sampleRate.toLocaleString()} Hz · ${state.channels === 2 ? "Stereo" : "Mono"} · Web Audio`
                  : "Click ▶ on any cue to audition"}
          </div>
        </div>

        {/* Centered 5-button Transport (Shuffle, Prev, Gold Triforce Play, Next, Repeat) */}
        <div className="flex items-center gap-2.5 shrink-0">
          <button
            type="button"
            onClick={onToggleShuffle}
            className="w-7 h-7 rounded-full flex items-center justify-center cursor-pointer transition"
            style={{
              background: shuffle ? "var(--surface-alt)" : "transparent",
              color: shuffle ? "var(--gold)" : "var(--muted)",
              border: `1px solid ${shuffle ? "var(--gold-solid)" : "transparent"}`,
            }}
            title={shuffle ? "Shuffle on" : "Shuffle"}
          >
            <Shuffle size={13} />
          </button>

          <button
            type="button"
            onClick={onPrevious}
            className="w-7 h-7 rounded-full flex items-center justify-center cursor-pointer transition"
            style={{
              background: "var(--surface-alt)",
              color: "var(--text)",
              border: "1px solid var(--border)",
            }}
            title="Previous cue"
          >
            <SkipBack size={13} />
          </button>

          {/* Iconic Metallic-Gold Triforce-turned-Play Button (AudioPlayerBar.cs) */}
          <button
            type="button"
            onClick={onPlayPause}
            className="w-10 h-10 rounded-full flex items-center justify-center cursor-pointer transition hover:brightness-110 active:scale-95"
            style={{
              background:
                "radial-gradient(circle at 35% 28%, #f8e29b 0%, #d2a44c 52%, #7c561a 100%)",
              border: "1.5px solid #f7dc8c",
              boxShadow: "0 2px 10px rgba(0,0,0,0.45), inset 0 1px 1px rgba(255,255,255,0.45)",
            }}
            title={state.playing ? "Pause (Space)" : "Play (Space)"}
          >
            {state.playing ? (
              <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true">
                <rect x="3.2" y="2.5" width="3.5" height="11" rx="0.8" fill="#1e1508" />
                <rect x="9.3" y="2.5" width="3.5" height="11" rx="0.8" fill="#1e1508" />
              </svg>
            ) : (
              /* Sideways Triforce pointing right ▶ */
              <svg width="18" height="18" viewBox="0 0 20 20" aria-hidden="true">
                <polygon points="18,10 11,6 11,14" fill="#1e1508" />
                <polygon points="10.2,5.6 3.5,2 3.5,9.6" fill="#1e1508" />
                <polygon points="10.2,14.4 3.5,10.4 3.5,18" fill="#1e1508" />
              </svg>
            )}
          </button>

          <button
            type="button"
            onClick={onNext}
            className="w-7 h-7 rounded-full flex items-center justify-center cursor-pointer transition"
            style={{
              background: "var(--surface-alt)",
              color: "var(--text)",
              border: "1px solid var(--border)",
            }}
            title="Next cue"
          >
            <SkipForward size={13} />
          </button>

          <button
            type="button"
            onClick={onToggleRepeat}
            className="w-7 h-7 rounded-full flex items-center justify-center cursor-pointer transition"
            style={{
              background: state.repeat ? "var(--surface-alt)" : "transparent",
              color: state.repeat ? "var(--gold)" : "var(--muted)",
              border: `1px solid ${state.repeat ? "var(--gold-solid)" : "transparent"}`,
            }}
            title={state.repeat ? "Repeat on" : "Repeat"}
          >
            <Repeat size={13} />
          </button>
        </div>

        <div className="flex-1 hidden lg:block text-right text-[10px]" style={{ color: "var(--muted)" }}>
          Space: Play/Pause · ←/→: ±5s · R: Repeat
        </div>
      </div>

      {/* Bottom Seekable Waveform + Time Readout */}
      <div className="flex items-center gap-2.5">
        <span className="font-mono text-[11px] w-10 text-right shrink-0" style={{ color: "var(--muted)" }}>
          {formatAudioTime(state.position)}
        </span>

        <div
          ref={trackRef}
          role="slider"
          aria-label="Audio playback position"
          aria-valuemin={0}
          aria-valuemax={Math.round(state.duration)}
          aria-valuenow={Math.round(state.position)}
          tabIndex={0}
          onMouseDown={(e) => {
            setDragging(true);
            seekFromClientX(e.clientX);
          }}
          className="relative flex-1 h-7 flex items-center gap-[2px] px-1 rounded cursor-pointer overflow-hidden"
          style={{
            background: "var(--panel)",
            border: "1px solid var(--border)",
          }}
        >
          {state.peaks.length > 0 ? (
            state.peaks.map((pk, idx) => {
              const frac = (idx + 0.5) / state.peaks.length;
              const played = frac <= progress;
              return (
                <div
                  key={idx}
                  className="flex-1 rounded-full transition-colors"
                  style={{
                    height: `${Math.max(14, Math.round(pk * 88))}%`,
                    background: played ? "var(--accent)" : "var(--border)",
                    opacity: played ? 1 : 0.72,
                  }}
                />
              );
            })
          ) : (
            <div className="w-full h-1 rounded-full overflow-hidden" style={{ background: "var(--border)" }}>
              <div
                className="h-full"
                style={{ width: `${progress * 100}%`, background: "var(--accent)" }}
              />
            </div>
          )}

          {/* Playhead needle */}
          {state.duration > 0 && (
            <div
              className="absolute top-0 bottom-0 w-[2px] pointer-events-none"
              style={{
                left: `${progress * 100}%`,
                background: "var(--gold)",
                boxShadow: "0 0 6px rgba(232,196,112,0.8)",
              }}
            />
          )}
        </div>

        <span className="font-mono text-[11px] w-10 shrink-0" style={{ color: "var(--muted)" }}>
          {formatAudioTime(state.duration)}
        </span>
      </div>
    </div>
  );
}
