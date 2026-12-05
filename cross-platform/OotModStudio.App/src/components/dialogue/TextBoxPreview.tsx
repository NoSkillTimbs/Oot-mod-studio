import { useEffect, useMemo, useRef, useState } from "react";
import { ChevronLeft, ChevronRight, Eye, Play, RotateCcw } from "lucide-react";

export interface TextBoxMetrics {
  canvasWidth?: number;
  canvasHeight?: number;
  boxWidth?: number;
  boxHeight?: number;
  fontSize?: number;
  charSpace?: number;
  lineSpace?: number;
  maxLines?: number;
  lettersPerSecond?: number;
}

interface TextBoxPreviewProps {
  markup: string;
  speaker?: string | null;
  truth?: boolean;
  metrics?: TextBoxMetrics | null;
  loadFontBytes?: (face: string) => Promise<ArrayBuffer>;
  loadTextureUrl?: (name: string) => Promise<string | null>;
  className?: string;
}

interface ParsedRun {
  text: string;
  color: number; // -1 = normal, 0 = highlight red, 1 = truth violet
  size: number;  // percent (100 = normal)
  pause: number; // -1 none, 0/1/2 pause
}

interface ParsedPage {
  runs: ParsedRun[];
  plainText: string;
  truthVoice: boolean;
}

/**
 * Port of src/Dialogue/TextBox/TextRuns.cs + MarkupTokens.cs:
 * Parses OoT dialogue markup ({page}, {color:N}, {/color}, {size:N}, {pause[:N]}) cleanly on every keystroke.
 */
export function parseDialoguePages(markup: string): ParsedPage[] {
  const src = (markup ?? "").replace(/\r\n/g, "\n").replace(/\r/g, "\n");
  const pages: ParsedPage[] = [];
  let runs: ParsedRun[] = [];
  let buf = "";
  let color = -1;
  let size = 100;

  const flush = () => {
    if (buf.length > 0) {
      runs.push({ text: buf, color, size, pause: -1 });
      buf = "";
    }
  };
  const endPage = () => {
    flush();
    let plain = "";
    let truthVoice = false;
    for (const r of runs) {
      plain += r.text;
      if (r.color === 1 && r.text.length > 0) truthVoice = true;
    }
    pages.push({ runs: [...runs], plainText: plain, truthVoice });
    runs = [];
    color = -1;
    size = 100;
  };

  let i = 0;
  while (i < src.length) {
    const ch = src[i];
    if (ch === "{") {
      if (src[i + 1] === "{") {
        buf += "{";
        i += 2;
        continue;
      }
      const close = src.indexOf("}", i + 1);
      if (close < 0) {
        buf += src.slice(i);
        break;
      }
      const inside = src.slice(i + 1, close).trim();
      const colon = inside.indexOf(":");
      const head = (colon >= 0 ? inside.slice(0, colon) : inside).trim().toLowerCase();
      const arg = colon >= 0 ? inside.slice(colon + 1).trim() : "";

      if (head === "page") {
        endPage();
      } else if (head === "/color" && arg === "") {
        flush();
        color = -1;
      } else if (head === "color") {
        const n = Number.parseInt(arg, 10);
        if (!Number.isNaN(n)) {
          flush();
          color = n === 0xffff ? -1 : n;
        }
      } else if (head === "size") {
        const n = Number.parseInt(arg, 10);
        if (!Number.isNaN(n)) {
          flush();
          size = Math.max(10, Math.min(400, n));
        }
      } else if (head === "pause") {
        const n = arg === "" ? 0 : Number.parseInt(arg, 10);
        flush();
        runs.push({ text: "", color, size, pause: Number.isNaN(n) ? 0 : Math.max(0, Math.min(2, n)) });
      }
      // Other tags ({anim:...}, {tag ...}) are hidden in visual text box
      i = close + 1;
      continue;
    }
    if (ch === "}" && src[i + 1] === "}") {
      buf += "}";
      i += 2;
      continue;
    }
    buf += ch;
    i++;
  }
  endPage();
  return pages;
}

let cachedFontLoaded = false;
let cachedFontPromise: Promise<boolean> | null = null;

async function ensureGameFont(
  loadFontBytes?: (face: string) => Promise<ArrayBuffer>,
): Promise<boolean> {
  if (cachedFontLoaded) return true;
  if (!loadFontBytes || typeof FontFace === "undefined") return false;
  if (cachedFontPromise) return cachedFontPromise;

  cachedFontPromise = (async () => {
    try {
      const buf = await loadFontBytes("CetraDisplayPro-Regular");
      const face = new FontFace("OotDialogue", buf);
      const loaded = await face.load();
      document.fonts.add(loaded);
      cachedFontLoaded = true;
      return true;
    } catch {
      cachedFontPromise = null;
      return false;
    }
  })();

  return cachedFontPromise;
}

const COLOR_NORMAL = "#f4efe4";
const COLOR_TRUTH = "#d1cbf0"; // TextBoxApprox ToSrgb(0.64, 0.60, 0.88)
const COLOR_RED = "#ff6f61";   // TextBoxApprox MarkupColor(0) ToSrgb(1, 0.16, 0.12)
const COLOR_OVERFLOW = "#ff9b38"; // TextBoxApprox.Overflow ToSrgb(1, 0.33, 0.04)

/**
 * HTML5 Canvas 2D authentic OoT dialogue box preview:
 * - Loads unwrapped Switch 2 OTF font via FontFace API (/api/v1/dialogue/font/{face})
 * - Renders centered dialogue block, speaker name plate, color/size tags, Mask of Truth theme,
 *   overflow highlights (> box width or > 3 lines), multi-page stepper, and type-out animation.
 */
export function TextBoxPreview({
  markup,
  speaker,
  truth,
  metrics,
  loadFontBytes,
  className = "",
}: TextBoxPreviewProps) {
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const [fontReady, setFontReady] = useState(cachedFontLoaded);
  const [pageIdx, setPageIdx] = useState(0);
  const [forceTruth, setForceTruth] = useState<boolean | null>(null);
  const [typingActive, setTypingActive] = useState(false);
  const [revealed, setRevealed] = useState(Number.MAX_SAFE_INTEGER);
  const [overflowWarnings, setOverflowWarnings] = useState<string[]>([]);

  const pages = useMemo(() => parseDialoguePages(markup), [markup]);
  const safePageIdx = Math.min(pageIdx, Math.max(0, pages.length - 1));
  const currentPage = pages[safePageIdx] ?? pages[0];
  const isTruth = forceTruth ?? truth ?? Boolean(currentPage?.truthVoice);

  useEffect(() => {
    setPageIdx(0);
    setTypingActive(false);
    setRevealed(Number.MAX_SAFE_INTEGER);
  }, [markup]);

  // Load unwrapped Switch 2 CetraDisplayPro font once
  useEffect(() => {
    if (fontReady || !loadFontBytes) return;
    let alive = true;
    void ensureGameFont(loadFontBytes).then((ok) => {
      if (alive && ok) setFontReady(true);
    });
    return () => {
      alive = false;
    };
  }, [fontReady, loadFontBytes]);

  // Optional 64-chars/sec live type-out replay
  useEffect(() => {
    if (!typingActive || !currentPage) return;
    const cps = metrics?.lettersPerSecond ?? 64;
    const start = performance.now();
    let raf = 0;

    const tick = (now: number) => {
      const elapsedSec = (now - start) / 1000;
      const chars = Math.floor(elapsedSec * cps);
      if (chars >= currentPage.plainText.length) {
        setRevealed(Number.MAX_SAFE_INTEGER);
        setTypingActive(false);
        return;
      }
      setRevealed(chars);
      raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  }, [typingActive, currentPage, metrics?.lettersPerSecond]);

  // Paint OoT Talk / Mask of Truth dialogue box on Canvas 2D
  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas || !currentPage) return;

    const dpr = Math.min(window.devicePixelRatio || 1, 2);
    const cssW = canvas.clientWidth || 620;
    const cssH = canvas.clientHeight || 190;
    canvas.width = Math.max(1, Math.round(cssW * dpr));
    canvas.height = Math.max(1, Math.round(cssH * dpr));

    const ctx = canvas.getContext("2d");
    if (!ctx) return;

    ctx.save();
    ctx.scale(dpr, dpr);
    ctx.clearRect(0, 0, cssW, cssH);

    // Virtual layout coordinates derived from MessageDialog_00 (2200 × 640 window view)
    const viewW = 2200;
    const viewH = 640;
    const scale = Math.min((cssW - 16) / viewW, (cssH - 16) / viewH);
    const ox = (cssW - viewW * scale) / 2;
    const oy = (cssH - viewH * scale) / 2;

    ctx.translate(ox, oy);
    ctx.scale(scale, scale);

    // 1. Dialogue box backdrop (Talk window vs Mask of Truth violet crystal window)
    const boxX = 75;
    const boxY = 128;
    const boxW = 2050;
    const boxH = 420;
    const radius = 36;

    const drawRoundRect = (x: number, y: number, w: number, h: number, r: number) => {
      ctx.beginPath();
      ctx.moveTo(x + r, y);
      ctx.lineTo(x + w - r, y);
      ctx.quadraticCurveTo(x + w, y, x + w, y + r);
      ctx.lineTo(x + w, y + h - r);
      ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
      ctx.lineTo(x + r, y + h);
      ctx.quadraticCurveTo(x, y + h, x, y + h - r);
      ctx.lineTo(x, y + r);
      ctx.quadraticCurveTo(x, y, x + r, y);
      ctx.closePath();
    };

    // Soft outer glow
    ctx.save();
    ctx.shadowColor = isTruth ? "rgba(130, 100, 230, 0.45)" : "rgba(0, 0, 0, 0.65)";
    ctx.shadowBlur = 42;
    ctx.shadowOffsetY = 12;
    drawRoundRect(boxX, boxY, boxW, boxH, radius);
    const bgGrad = ctx.createLinearGradient(0, boxY, 0, boxY + boxH);
    if (isTruth) {
      bgGrad.addColorStop(0, "rgba(26, 20, 56, 0.92)");
      bgGrad.addColorStop(0.5, "rgba(18, 13, 42, 0.94)");
      bgGrad.addColorStop(1, "rgba(12, 9, 30, 0.96)");
    } else {
      bgGrad.addColorStop(0, "rgba(18, 16, 14, 0.88)");
      bgGrad.addColorStop(0.5, "rgba(12, 11, 10, 0.92)");
      bgGrad.addColorStop(1, "rgba(8, 7, 7, 0.95)");
    }
    ctx.fillStyle = bgGrad;
    ctx.fill();
    ctx.restore();

    // Carved gold / lavender rim + inner hairline
    drawRoundRect(boxX, boxY, boxW, boxH, radius);
    ctx.lineWidth = 7;
    ctx.strokeStyle = isTruth ? "rgba(176, 158, 240, 0.72)" : "rgba(222, 186, 110, 0.68)";
    ctx.stroke();

    drawRoundRect(boxX + 16, boxY + 16, boxW - 32, boxH - 32, radius - 12);
    ctx.lineWidth = 2.5;
    ctx.strokeStyle = isTruth ? "rgba(176, 158, 240, 0.25)" : "rgba(222, 186, 110, 0.24)";
    ctx.stroke();

    // Corner filigree accents
    const cornerDots = [
      [boxX + 32, boxY + 32],
      [boxX + boxW - 32, boxY + 32],
      [boxX + 32, boxY + boxH - 32],
      [boxX + boxW - 32, boxY + boxH - 32],
    ];
    ctx.fillStyle = isTruth ? "rgba(209, 203, 240, 0.75)" : "rgba(232, 196, 112, 0.78)";
    for (const [cx, cy] of cornerDots) {
      ctx.beginPath();
      ctx.moveTo(cx, cy - 11);
      ctx.lineTo(cx + 11, cy);
      ctx.lineTo(cx, cy + 11);
      ctx.lineTo(cx - 11, cy);
      ctx.closePath();
      ctx.fill();
    }

    const fontFamily = fontReady
      ? `"OotDialogue", "Georgia", serif`
      : `"Georgia", "Palatino Linotype", serif`;

    // 2. Speaker Name Plate (stretching fit rule, seated cleanly above box rim so 3-line quotes never touch it)
    const trimmedSpeaker = speaker?.trim() ?? "";
    if (trimmedSpeaker) {
      ctx.font = `600 50px ${fontFamily}`;
      const nameW = ctx.measureText(trimmedSpeaker).width;
      const plateW = Math.max(250, nameW + 132);
      const plateH = 76;
      const plateX = boxX + 86;
      const plateY = boxY - 62;

      drawRoundRect(plateX, plateY, plateW, plateH, 20);
      const plateGrad = ctx.createLinearGradient(0, plateY, 0, plateY + plateH);
      if (isTruth) {
        plateGrad.addColorStop(0, "#3b2f72");
        plateGrad.addColorStop(1, "#211948");
      } else {
        plateGrad.addColorStop(0, "#493722");
        plateGrad.addColorStop(1, "#261c11");
      }
      ctx.fillStyle = plateGrad;
      ctx.fill();
      ctx.lineWidth = 5;
      ctx.strokeStyle = isTruth ? "#c8bbf4" : "#e8c470";
      ctx.stroke();

      ctx.fillStyle = isTruth ? "#ebe6ff" : "#f7e6bf";
      ctx.textBaseline = "middle";
      ctx.textAlign = "left";
      ctx.fillText(trimmedSpeaker, plateX + 66, plateY + plateH / 2 + 2);
    }

    // 3. Message Text Layout (CentreBlock = true, exact overflow detection)
    const paneW = metrics?.boxWidth ?? 1860;
    const baseFontSize = metrics?.fontSize ?? 62;
    const lineSpace = metrics?.lineSpace ?? 22;
    const maxLines = metrics?.maxLines ?? 3;
    const paneLeft = viewW / 2 - paneW / 2;
    const paneCenterY = boxY + boxH / 2 + (trimmedSpeaker ? 18 : 6);

    // Split runs into lines with per-character style
    type StyledChar = { ch: string; color: number; size: number; idx: number };
    const lines: StyledChar[][] = [[]];
    let charIdx = 0;
    for (const r of currentPage.runs) {
      for (const ch of r.text) {
        if (ch === "\n") {
          lines.push([]);
        } else {
          lines[lines.length - 1].push({ ch, color: r.color, size: r.size, idx: charIdx });
        }
        charIdx++;
      }
    }

    // Measure lines
    const lineMetrics = lines.map((line) => {
      let w = 0;
      let maxSz = 100;
      const positions: { item: StyledChar; x: number; adv: number; px: number }[] = [];
      for (const item of line) {
        const px = (baseFontSize * item.size) / 100;
        if (item.size > maxSz) maxSz = item.size;
        ctx.font = `500 ${px}px ${fontFamily}`;
        const adv = ctx.measureText(item.ch).width;
        positions.push({ item, x: w, adv, px });
        w += adv;
      }
      const lineH = (baseFontSize * maxSz) / 100;
      return { width: w, height: lineH, positions };
    });

    const blockW = lineMetrics.reduce((m, l) => Math.max(m, l.width), 0);
    const totalH = lineMetrics.reduce(
      (sum, l, i) => sum + l.height + (i < lineMetrics.length - 1 ? lineSpace : 0),
      0,
    );

    const blockLeft = paneLeft + (paneW - blockW) / 2;
    let curY = paneCenterY - totalH / 2;

    const warnings: string[] = [];
    if (lines.length > maxLines) {
      warnings.push(`Page has ${lines.length} lines (game box fits ${maxLines})`);
    }

    ctx.textBaseline = "alphabetic";
    ctx.textAlign = "left";

    lineMetrics.forEach((lm, lineNo) => {
      if (lm.width > paneW + 1) {
        const pct = Math.max(1, Math.round(((lm.width - paneW) / paneW) * 100));
        warnings.push(`Line ${lineNo + 1} is ${pct}% too wide`);
      }

      const baseline = curY + lm.height * 0.82;
      for (const p of lm.positions) {
        if (p.item.idx >= revealed) continue;
        const gx = blockLeft + p.x;
        const overflow =
          gx < paneLeft - 1 || gx + p.adv > paneLeft + paneW + 1 || lineNo >= maxLines;

        ctx.font = `500 ${p.px}px ${fontFamily}`;

        // Drop shadow
        ctx.fillStyle = "rgba(0, 0, 0, 0.72)";
        ctx.fillText(p.item.ch, gx + 3, baseline + 4);

        // Foreground glyph color
        if (overflow) {
          ctx.fillStyle = COLOR_OVERFLOW;
        } else if (p.item.color === 0) {
          ctx.fillStyle = COLOR_RED;
        } else if (p.item.color === 1) {
          ctx.fillStyle = COLOR_TRUTH;
        } else {
          ctx.fillStyle = isTruth ? COLOR_TRUTH : COLOR_NORMAL;
        }
        ctx.fillText(p.item.ch, gx, baseline);
      }
      curY += lm.height + lineSpace;
    });

    // 4. Press-A prompt diamond at bottom center when fully revealed
    if (revealed >= currentPage.plainText.length) {
      const px = viewW / 2;
      const py = boxY + boxH + 10;
      ctx.save();
      ctx.beginPath();
      ctx.moveTo(px - 22, py - 12);
      ctx.lineTo(px + 22, py - 12);
      ctx.lineTo(px, py + 18);
      ctx.closePath();
      ctx.fillStyle = isTruth ? "#c8bbf4" : "#22c493";
      ctx.fill();
      ctx.lineWidth = 4;
      ctx.strokeStyle = "#11100d";
      ctx.stroke();
      ctx.restore();
    }

    ctx.restore();
    setOverflowWarnings(warnings);
  }, [currentPage, speaker, isTruth, fontReady, revealed, metrics]);

  return (
    <div className={`flex flex-col gap-1.5 ${className}`}>
      <div
        className="relative rounded-md overflow-hidden"
        style={{
          background:
            "radial-gradient(ellipse at 50% 45%, rgba(28,34,42,0.55) 0%, rgba(8,10,14,0.88) 100%)",
          border: "1px solid var(--border)",
        }}
      >
        <canvas ref={canvasRef} className="w-full h-[185px] block" />

        {/* Overlay Controls */}
        <div className="absolute top-2 right-2 flex items-center gap-1">
          <button
            type="button"
            onClick={() => {
              setRevealed(0);
              setTypingActive(true);
            }}
            className="px-2 py-0.5 rounded text-[10.5px] inline-flex items-center gap-1 cursor-pointer"
            style={{
              background: "rgba(0,0,0,0.58)",
              border: "1px solid var(--border)",
              color: "var(--gold)",
            }}
            title="Replay type-out animation (64 chars/sec)"
          >
            {typingActive ? <RotateCcw size={10} /> : <Play size={10} />} Type
          </button>

          <button
            type="button"
            onClick={() => setForceTruth((v) => (v === null ? !isTruth : v ? false : null))}
            className="px-2 py-0.5 rounded text-[10.5px] inline-flex items-center gap-1 cursor-pointer"
            style={{
              background: isTruth ? "rgba(130, 100, 230, 0.35)" : "rgba(0,0,0,0.58)",
              border: `1px solid ${isTruth ? "#c8bbf4" : "var(--border)"}`,
              color: isTruth ? "#ebe6ff" : "var(--muted)",
            }}
            title="Toggle Mask of Truth window preview"
          >
            <Eye size={10} /> {isTruth ? "Truth" : "Talk"}
          </button>
        </div>

        {/* Font badge */}
        <div
          className="absolute top-2 left-2 px-2 py-0.5 rounded text-[10px] pointer-events-none"
          style={{
            background: "rgba(0,0,0,0.52)",
            color: fontReady ? "var(--good)" : "var(--muted)",
            border: "1px solid rgba(255,255,255,0.1)",
          }}
        >
          {fontReady ? "Game Font (CetraDisplayPro)" : "Fallback Serif"}
        </div>
      </div>

      {/* Footer Strip: Page Stepper + Overflow Warnings */}
      <div className="flex items-center justify-between gap-2 text-[11px] min-h-[20px]">
        <div className="flex items-center gap-1.5 min-w-0">
          {overflowWarnings.length > 0 ? (
            <span className="truncate font-semibold" style={{ color: "var(--warn)" }}>
              ⚠ {overflowWarnings.join(" · ")}
            </span>
          ) : (
            <span style={{ color: "var(--good)" }}>✓ Fits dialogue box</span>
          )}
        </div>

        {pages.length > 1 && (
          <div className="flex items-center gap-1 shrink-0">
            <button
              type="button"
              disabled={safePageIdx <= 0}
              onClick={() => {
                setPageIdx((p) => Math.max(0, p - 1));
                setRevealed(Number.MAX_SAFE_INTEGER);
                setTypingActive(false);
              }}
              className="p-0.5 rounded cursor-pointer disabled:opacity-35"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <ChevronLeft size={12} />
            </button>
            <span className="font-mono text-[10.5px]" style={{ color: "var(--muted)" }}>
              Page {safePageIdx + 1}/{pages.length}
            </span>
            <button
              type="button"
              disabled={safePageIdx >= pages.length - 1}
              onClick={() => {
                setPageIdx((p) => Math.min(pages.length - 1, p + 1));
                setRevealed(Number.MAX_SAFE_INTEGER);
                setTypingActive(false);
              }}
              className="p-0.5 rounded cursor-pointer disabled:opacity-35"
              style={{ background: "var(--surface)", border: "1px solid var(--border)" }}
            >
              <ChevronRight size={12} />
            </button>
          </div>
        )}
      </div>
    </div>
  );
}
