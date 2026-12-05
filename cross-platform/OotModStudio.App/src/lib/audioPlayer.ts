/**
 * Singleton Web Audio API player for OotModStudio (replaces WinForms WavePlayer/winmm).
 * Decodes 16-bit PCM WAV buffers from /api/v1/audio/preview.wav, extracts normalized waveform
 * peaks for the seekable player bar, and manages clean single-voice playback + seeking + repeat.
 */

export interface AudioPlaybackState {
  key: string | null;
  label: string;
  playing: boolean;
  loading: boolean;
  position: number;
  duration: number;
  repeat: boolean;
  peaks: number[];
  sampleRate: number;
  channels: number;
  error: string | null;
}

type Listener = (state: AudioPlaybackState) => void;

const INITIAL_STATE: AudioPlaybackState = {
  key: null,
  label: "",
  playing: false,
  loading: false,
  position: 0,
  duration: 0,
  repeat: false,
  peaks: [],
  sampleRate: 0,
  channels: 0,
  error: null,
};

function computePeaks(buffer: AudioBuffer, bars = 96): number[] {
  const ch0 = buffer.getChannelData(0);
  const ch1 = buffer.numberOfChannels > 1 ? buffer.getChannelData(1) : null;
  const total = ch0.length;
  if (total === 0) return [];
  const step = Math.max(1, Math.floor(total / bars));
  const peaks: number[] = new Array(bars).fill(0);
  let maxPeak = 0.001;

  for (let i = 0; i < bars; i++) {
    const start = i * step;
    const end = Math.min(total, start + step);
    let peak = 0;
    const stride = Math.max(1, Math.floor((end - start) / 64));
    for (let j = start; j < end; j += stride) {
      let v = Math.abs(ch0[j]);
      if (ch1) v = Math.max(v, Math.abs(ch1[j]));
      if (v > peak) peak = v;
    }
    peaks[i] = peak;
    if (peak > maxPeak) maxPeak = peak;
  }

  // Normalize gently so quiet SFX stay legible
  const norm = maxPeak > 0.02 ? maxPeak : 1;
  return peaks.map((p) => Math.min(1, Math.max(0.05, p / norm)));
}

class StudioAudioPlayer {
  private ctx: AudioContext | null = null;
  private source: AudioBufferSourceNode | null = null;
  private currentBuffer: AudioBuffer | null = null;
  private startedAtCtxTime = 0;
  private offsetSeconds = 0;
  private rafId: number | null = null;
  private loadSeq = 0;
  private cache = new Map<string, AudioBuffer>();
  private listeners = new Set<Listener>();
  private state: AudioPlaybackState = { ...INITIAL_STATE };
  private onEndedCallback: (() => void) | null = null;

  private ensureContext(): AudioContext {
    if (!this.ctx) {
      const AudioCtx =
        window.AudioContext ||
        (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
      this.ctx = new AudioCtx();
    }
    if (this.ctx.state === "suspended") {
      void this.ctx.resume();
    }
    return this.ctx;
  }

  getState(): AudioPlaybackState {
    return this.state;
  }

  subscribe(fn: Listener): () => void {
    this.listeners.add(fn);
    fn(this.state);
    return () => {
      this.listeners.delete(fn);
    };
  }

  setOnEnded(cb: (() => void) | null): void {
    this.onEndedCallback = cb;
  }

  private emit(patch: Partial<AudioPlaybackState>): void {
    this.state = { ...this.state, ...patch };
    for (const fn of this.listeners) fn(this.state);
  }

  private stopSourceOnly(): void {
    if (this.rafId !== null) {
      cancelAnimationFrame(this.rafId);
      this.rafId = null;
    }
    if (this.source) {
      try {
        this.source.onended = null;
        this.source.stop();
        this.source.disconnect();
      } catch {
        // already stopped
      }
      this.source = null;
    }
  }

  private startFrom(seconds: number): void {
    if (!this.currentBuffer) return;
    const ctx = this.ensureContext();
    this.stopSourceOnly();

    const duration = this.currentBuffer.duration;
    const clamped = Math.max(0, Math.min(seconds, Math.max(0, duration - 0.001)));

    const src = ctx.createBufferSource();
    src.buffer = this.currentBuffer;
    src.loop = this.state.repeat;
    src.connect(ctx.destination);

    this.startedAtCtxTime = ctx.currentTime;
    this.offsetSeconds = clamped;
    this.source = src;

    src.onended = () => {
      if (this.source !== src) return;
      this.stopSourceOnly();
      if (!this.state.repeat) {
        this.offsetSeconds = 0;
        this.emit({ playing: false, position: 0 });
        this.onEndedCallback?.();
      }
    };

    src.start(0, clamped);
    this.emit({ playing: true, position: clamped, error: null });

    const tick = () => {
      if (!this.source || !this.ctx || !this.currentBuffer) return;
      const elapsed = this.ctx.currentTime - this.startedAtCtxTime;
      const dur = this.currentBuffer.duration || 1;
      const pos = this.state.repeat
        ? (this.offsetSeconds + elapsed) % dur
        : Math.min(dur, this.offsetSeconds + elapsed);
      this.emit({ position: pos });
      this.rafId = requestAnimationFrame(tick);
    };
    this.rafId = requestAnimationFrame(tick);
  }

  async playBuffer(
    key: string,
    label: string,
    fetcher: () => Promise<ArrayBuffer>,
  ): Promise<void> {
    const seq = ++this.loadSeq;
    this.stopSourceOnly();

    const cached = this.cache.get(key);
    if (cached) {
      this.currentBuffer = cached;
      this.offsetSeconds = 0;
      this.emit({
        key,
        label,
        loading: false,
        duration: cached.duration,
        sampleRate: cached.sampleRate,
        channels: cached.numberOfChannels,
        peaks: computePeaks(cached),
        position: 0,
        error: null,
      });
      this.startFrom(0);
      return;
    }

    this.emit({
      key,
      label,
      loading: true,
      playing: false,
      position: 0,
      duration: 0,
      peaks: [],
      error: null,
    });

    try {
      const wavBytes = await fetcher();
      if (seq !== this.loadSeq) return;

      const ctx = this.ensureContext();
      // Clone slice because decodeAudioData detaches its input ArrayBuffer
      const decoded = await ctx.decodeAudioData(wavBytes.slice(0));
      if (seq !== this.loadSeq) return;

      // Bound cache size to 32 clips
      if (this.cache.size >= 32) {
        const firstKey = this.cache.keys().next().value;
        if (firstKey) this.cache.delete(firstKey);
      }
      this.cache.set(key, decoded);

      this.currentBuffer = decoded;
      this.offsetSeconds = 0;
      this.emit({
        key,
        label,
        loading: false,
        duration: decoded.duration,
        sampleRate: decoded.sampleRate,
        channels: decoded.numberOfChannels,
        peaks: computePeaks(decoded),
        position: 0,
        error: null,
      });
      this.startFrom(0);
    } catch (err) {
      if (seq !== this.loadSeq) return;
      this.emit({
        loading: false,
        playing: false,
        error: err instanceof Error ? err.message : "Audio decode failed",
      });
    }
  }

  togglePlayPause(): void {
    if (!this.currentBuffer) return;
    if (this.state.playing) {
      const ctx = this.ctx;
      const elapsed = ctx ? ctx.currentTime - this.startedAtCtxTime : 0;
      const dur = this.currentBuffer.duration || 1;
      this.offsetSeconds = this.state.repeat
        ? (this.offsetSeconds + elapsed) % dur
        : Math.min(dur, this.offsetSeconds + elapsed);
      this.stopSourceOnly();
      this.emit({ playing: false, position: this.offsetSeconds });
    } else {
      const startAt =
        this.offsetSeconds >= this.currentBuffer.duration - 0.02 ? 0 : this.offsetSeconds;
      this.startFrom(startAt);
    }
  }

  seek(seconds: number): void {
    if (!this.currentBuffer) return;
    const clamped = Math.max(0, Math.min(seconds, this.currentBuffer.duration));
    this.offsetSeconds = clamped;
    if (this.state.playing) {
      this.startFrom(clamped);
    } else {
      this.emit({ position: clamped });
    }
  }

  setRepeat(repeat: boolean): void {
    if (this.source) {
      this.source.loop = repeat;
    }
    this.emit({ repeat });
  }

  stop(): void {
    this.loadSeq++;
    this.stopSourceOnly();
    this.offsetSeconds = 0;
    this.emit({ playing: false, loading: false, position: 0 });
  }

  invalidateCache(prefix?: string): void {
    if (!prefix) {
      this.cache.clear();
      return;
    }
    for (const k of Array.from(this.cache.keys())) {
      if (k.startsWith(prefix)) this.cache.delete(k);
    }
  }
}

export const studioAudioPlayer = new StudioAudioPlayer();
