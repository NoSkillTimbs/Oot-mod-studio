import type { ThemeMode } from "./types";

/**
 * Exact 1:1 procedural port of src/Gui/Sky.cs:
 * 5-stop File-Select night gradient + Park-Miller seed=23 -10° tilted cirrus streaks & puffs.
 */
export function drawFileSelectSky(canvas: HTMLCanvasElement, theme: ThemeMode): void {
  const ctx = canvas.getContext("2d");
  if (!ctx) return;
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth;
  const h = canvas.clientHeight;
  if (w < 2 || h < 2) return;
  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

  if (theme !== "dark") {
    ctx.clearRect(0, 0, w, h);
    return;
  }

  const grad = ctx.createLinearGradient(0, 0, 0, h);
  grad.addColorStop(0.0, "rgb(0, 1, 6)");
  grad.addColorStop(0.3, "rgb(1, 3, 12)");
  grad.addColorStop(0.52, "rgb(4, 13, 52)");
  grad.addColorStop(0.8, "rgb(7, 22, 82)");
  grad.addColorStop(1.0, "rgb(21, 66, 200)");
  ctx.fillStyle = grad;
  ctx.fillRect(0, 0, w, h);

  ctx.save();
  ctx.scale(w / 1366, h / 768);
  ctx.translate(683, 200);
  ctx.rotate((-10 * Math.PI) / 180);
  ctx.translate(-683, -200);

  let seed = 23;
  const rnd = () => {
    seed = (seed * 16807) % 2147483647;
    return (seed - 1) / 2147483646.0;
  };
  const gauss = () => (rnd() + rnd() + rnd() - 1.5) / 1.5;

  const puff = (cx: number, cy: number, rx: number, ry: number, alpha: number, rgb: string) => {
    if (rx < 2 || ry < 1) return;
    ctx.save();
    ctx.translate(cx, cy);
    ctx.scale(rx, ry);
    const g = ctx.createRadialGradient(0, 0, 0, 0, 0, 1);
    const a = Math.min(1, Math.max(0, alpha / 255));
    g.addColorStop(0, `rgba(${rgb}, ${a.toFixed(3)})`);
    g.addColorStop(1, `rgba(${rgb}, 0)`);
    ctx.fillStyle = g;
    ctx.beginPath();
    ctx.arc(0, 0, 1, 0, Math.PI * 2);
    ctx.fill();
    ctx.restore();
  };

  const body = "238, 243, 255";
  const white = "255, 255, 255";
  let mx = -120;
  while (mx < 1480) {
    const s = 0.5 + rnd() * 1.0;
    const my = 200 + gauss() * 55;
    puff(mx, my, 150 * s, 30 * s, 70, body);
    const nStreaks = 4 + Math.floor(rnd() * 6);
    for (let k = 0; k < nStreaks; k++) {
      const x = mx + (rnd() - 0.35) * 240 * s;
      const y = my + gauss() * 26 * s;
      puff(x, y, (70 + rnd() * 150) * s, (2.5 + rnd() * 5) * s, 60 + Math.floor(rnd() * 60), body);
    }
    if (rnd() < 0.75) {
      const nCores = 2 + Math.floor(rnd() * 4);
      for (let k = 0; k < nCores; k++) {
        puff(
          mx + gauss() * 50 * s,
          my + gauss() * 9 * s,
          (22 + rnd() * 32) * s,
          (8 + rnd() * 10) * s,
          80 + Math.floor(rnd() * 70),
          white,
        );
      }
    }
    mx += rnd() < 0.22 ? 230 + rnd() * 160 : 110 + rnd() * 120;
  }
  ctx.restore();
}

function addSpiral(
  ctx: CanvasRenderingContext2D,
  cx: number,
  cy: number,
  r: number,
  turns: number,
  dir: number,
  start: number,
): void {
  const steps = 36;
  ctx.beginPath();
  for (let i = 0; i <= steps; i++) {
    const t = i / steps;
    const a = start + dir * t * turns * Math.PI * 2;
    const rr = r * (1 - t * 0.82);
    const x = cx + rr * Math.cos(a);
    const y = cy + rr * Math.sin(a);
    if (i === 0) ctx.moveTo(x, y);
    else ctx.lineTo(x, y);
  }
  ctx.stroke();
}

/**
 * Exact 1:1 procedural port of src/Gui/Ornaments.cs:
 * CornerCarving (Hyrule 7-branch Bezier wood carving fading toward center),
 * DrawFrame (outer Border + inset Ornament + 4 gold corner spirals),
 * and DrawRule (curled divider under panel header).
 */
export function drawSidePanelOrnaments(
  canvas: HTMLCanvasElement,
  theme: ThemeMode,
  ruleY = 42,
): void {
  const ctx = canvas.getContext("2d");
  if (!ctx) return;
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth;
  const h = canvas.clientHeight;
  if (w < 40 || h < 40) return;
  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const isHyrule = theme === "hyrule";
  const borderCol = isHyrule ? "rgb(90, 70, 48)" : "rgb(70, 108, 200)";
  const ornCol = isHyrule ? "rgb(122, 90, 46)" : "rgb(96, 140, 236)";
  const goldSolid = isHyrule ? "rgb(214, 172, 86)" : "rgb(120, 162, 250)";

  const pad = 2;
  const rx = pad;
  const ry = pad;
  const rw = w - pad * 2;
  const rh = h - pad * 2;

  if (isHyrule) {
    const off = document.createElement("canvas");
    off.width = canvas.width;
    off.height = canvas.height;
    const octx = off.getContext("2d");
    if (octx) {
      octx.setTransform(dpr, 0, 0, dpr, 0, 0);
      const fan: [number, number, number, number][] = [
        [0.1, 120, 16, 8],
        [0.32, 96, -14, 7],
        [0.55, 165, 24, 11],
        [0.785, 200, -22, 13],
        [1.02, 165, 24, 11],
        [1.25, 96, -14, 7],
        [1.47, 120, 16, 8],
      ];
      const reach = Math.min(1, rw / 368);
      const corners: [number, number, number, number][] = [
        [rx + 10, ry + 10, 1, 1],
        [rx + rw - 10, ry + 10, -1, 1],
        [rx + 10, ry + rh - 10, 1, -1],
        [rx + rw - 10, ry + rh - 10, -1, -1],
      ];

      octx.lineCap = "round";
      octx.lineJoin = "round";
      octx.strokeStyle = "rgba(122, 90, 46, 0.60)";

      for (const [ox, oy, sx, sy] of corners) {
        const P = (lx: number, ly: number): [number, number] => [ox + sx * lx, oy + sy * ly];
        const turn = sx * sy;
        for (let i = 0; i < fan.length; i++) {
          const [a, len, bend0, rad0] = fan[i];
          const dx = Math.cos(a);
          const dy = Math.sin(a);
          const px = -dy;
          const py = dx;
          const L = len * reach;
          const bend = bend0 * reach;
          const rad = Math.max(5, rad0 * (0.5 + reach / 2));
          const s0 = P(dx * 8, dy * 8);
          const c1 = P(dx * L * 0.3 + px * bend, dy * L * 0.3 + py * bend);
          const c2 = P(dx * L * 0.7 - px * bend * 0.5, dy * L * 0.7 - py * bend * 0.5);
          const e = P(dx * L, dy * L);

          octx.lineWidth = 4.2;
          octx.beginPath();
          octx.moveTo(s0[0], s0[1]);
          octx.bezierCurveTo(c1[0], c1[1], c2[0], c2[1], e[0], e[1]);
          octx.stroke();

          const roll = (i % 2 === 1 ? 1 : -1) * turn;
          const endAng = Math.atan2(sy * dy, sx * dx);
          octx.lineWidth = 3.2;
          addSpiral(
            octx,
            e[0] + sx * dx * rad * 0.8,
            e[1] + sy * dy * rad * 0.8,
            rad,
            1.2,
            roll,
            endAng + Math.PI,
          );

          if (L > 110 * reach) {
            const bud = P(dx * L * 0.5 + px * bend * 0.85, dy * L * 0.5 + py * bend * 0.85);
            const sgn = Math.sign(bend) || 1;
            addSpiral(
              octx,
              bud[0],
              bud[1],
              5.5,
              1.0,
              -roll,
              Math.atan2(sy * py * sgn, sx * px * sgn),
            );
          }
        }
      }

      octx.globalCompositeOperation = "destination-in";
      octx.save();
      octx.translate(w / 2, h / 2);
      octx.scale(w * 0.68, h * 0.58);
      const fade = octx.createRadialGradient(0, 0, 0.28, 0, 0, 1.0);
      fade.addColorStop(0, "rgba(0,0,0,0)");
      fade.addColorStop(0.62, "rgba(0,0,0,0.22)");
      fade.addColorStop(1, "rgba(0,0,0,1)");
      octx.fillStyle = fade;
      octx.fillRect(-2, -2, 4, 4);
      octx.restore();
      ctx.drawImage(off, 0, 0, w, h);
    }
  }

  // Outer Border + inset Ornament hairlines
  ctx.lineWidth = 1.5;
  ctx.strokeStyle = borderCol;
  ctx.beginPath();
  ctx.roundRect(rx + 0.5, ry + 0.5, rw - 1, rh - 1, 6);
  ctx.stroke();

  ctx.lineWidth = 1;
  ctx.strokeStyle = ornCol;
  ctx.beginPath();
  ctx.roundRect(rx + 5, ry + 5, rw - 10, rh - 10, 3);
  ctx.stroke();

  // Four corner gold curls
  ctx.lineWidth = 1.8;
  ctx.lineCap = "round";
  ctx.lineJoin = "round";
  ctx.strokeStyle = goldSolid;
  const cDefs: [number, number, number, number][] = [
    [rx, ry, 1, 1],
    [rx + rw, ry, -1, 1],
    [rx, ry + rh, 1, -1],
    [rx + rw, ry + rh, -1, -1],
  ];
  for (const [x, y, sx, sy] of cDefs) {
    ctx.beginPath();
    ctx.moveTo(x + sx * 28, y + sy * 6);
    ctx.lineTo(x + sx * 10, y + sy * 6);
    ctx.stroke();
    addSpiral(ctx, x + sx * 12, y + sy * 12, 6, 0.9, sx * sy, sx > 0 ? Math.PI : 0);
    ctx.beginPath();
    ctx.moveTo(x + sx * 6, y + sy * 28);
    ctx.lineTo(x + sx * 6, y + sy * 14);
    ctx.stroke();
  }

  // Curled divider rule under panel title
  if (ruleY > 0 && rw > 80) {
    const left = 18;
    const right = w - 18;
    const curl = 5.5;
    ctx.lineWidth = 1.5;
    ctx.strokeStyle = goldSolid;
    ctx.beginPath();
    ctx.moveTo(left + curl * 2.4, ruleY);
    ctx.lineTo(right - curl * 2.4, ruleY);
    ctx.stroke();
    addSpiral(ctx, left + curl * 1.4, ruleY, curl, 1.1, -1, 0);
    addSpiral(ctx, right - curl * 1.4, ruleY, curl, 1.1, 1, Math.PI);
  }
}

/**
 * Exact 1:1 procedural port of Ornaments.DrawConvergingVine around the liquid-glass 3D stage
 * plus the curled title rule beneath it.
 */
export function drawPreviewVines(
  canvas: HTMLCanvasElement,
  theme: ThemeMode,
  stageEl: HTMLElement | null,
  ruleEl: HTMLElement | null,
): void {
  const ctx = canvas.getContext("2d");
  if (!ctx || !canvas.parentElement) return;
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth;
  const h = canvas.clientHeight;
  if (w < 60 || h < 60) return;
  canvas.width = Math.round(w * dpr);
  canvas.height = Math.round(h * dpr);
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const isHyrule = theme === "hyrule";
  const goldSolid = isHyrule ? "rgb(214, 172, 86)" : "rgb(120, 162, 250)";
  const pRect = canvas.parentElement.getBoundingClientRect();

  if (isHyrule && stageEl) {
    const sRect = stageEl.getBoundingClientRect();
    const frame = {
      x: sRect.left - pRect.left,
      y: sRect.top - pRect.top,
      w: sRect.width,
      h: sRect.height,
    };

    if (frame.w > 40 && frame.h > 40) {
      const ring = (th: number, d: number) => {
        const se = 8;
        const c = Math.cos(th);
        const s = Math.sin(th);
        const a = frame.w / 2 + d;
        const b = frame.h / 2 + d;
        const x = Math.sign(c) * Math.pow(Math.abs(c), 2 / se) * a;
        const y = Math.sign(s) * Math.pow(Math.abs(s), 2 / se) * b;
        const nx0 = (Math.sign(x) * Math.pow(Math.abs(x / a), se - 1)) / a;
        const ny0 = (Math.sign(y) * Math.pow(Math.abs(y / b), se - 1)) / b;
        const nl = Math.max(1e-9, Math.hypot(nx0, ny0));
        return {
          x: frame.x + frame.w / 2 + x,
          y: frame.y + frame.h / 2 + y,
          nx: nx0 / nl,
          ny: ny0 / nl,
        };
      };

      const off = document.createElement("canvas");
      off.width = canvas.width;
      off.height = canvas.height;
      const octx = off.getContext("2d");
      if (octx) {
        octx.setTransform(dpr, 0, 0, dpr, 0, 0);
        octx.lineCap = "round";
        octx.lineJoin = "round";

        // 16 sweeping Bezier tendrils
        octx.strokeStyle = "rgba(122, 90, 46, 0.58)";
        octx.lineWidth = 4.2;
        for (let i = 0; i < 16; i++) {
          const th = ((i + 0.5) / 16) * Math.PI * 2;
          const far = ring(th, 150);
          const mid = ring(th + (i % 2 === 1 ? 0.16 : -0.16), 82);
          const near = ring(th, 34);
          const tx = -far.ny;
          const ty = far.nx;
          const sw = (i % 2 === 1 ? 1 : -1) * 38;
          octx.beginPath();
          octx.moveTo(far.x, far.y);
          octx.bezierCurveTo(
            far.x - far.nx * 32 + tx * sw,
            far.y - far.ny * 32 + ty * sw,
            mid.x + tx * sw * 0.6,
            mid.y + ty * sw * 0.6,
            mid.x,
            mid.y,
          );
          octx.bezierCurveTo(
            mid.x - tx * sw * 0.6,
            mid.y - ty * sw * 0.6,
            near.x - tx * sw * 0.5,
            near.y - ty * sw * 0.5,
            near.x,
            near.y,
          );
          octx.stroke();
          addSpiral(
            octx,
            far.x + far.nx * 8,
            far.y + far.ny * 8,
            8.5,
            1.1,
            i % 2 === 1 ? -1 : 1,
            Math.atan2(-far.ny, -far.nx),
          );
        }

        // Wavy carved vine around superellipse
        octx.strokeStyle = "rgba(122, 90, 46, 0.72)";
        octx.lineWidth = 3.5;
        octx.beginPath();
        for (let i = 0; i <= 200; i++) {
          const th = (i / 200) * Math.PI * 2;
          const v = ring(th, 17);
          const wave = 4.2 * Math.sin(th * 26);
          const x = v.x + v.nx * wave;
          const y = v.y + v.ny * wave;
          if (i === 0) octx.moveTo(x, y);
          else octx.lineTo(x, y);
        }
        octx.stroke();

        // 26 curls budding off vine
        octx.strokeStyle = "rgba(122, 90, 46, 0.76)";
        octx.lineWidth = 3.0;
        for (let i = 0; i < 26; i++) {
          const q = ring(((i + 0.25) / 26) * Math.PI * 2, 29);
          addSpiral(octx, q.x, q.y, 7.5, 1.15, i % 2 === 1 ? 1 : -1, Math.atan2(q.ny, q.nx) + Math.PI);
        }

        octx.globalCompositeOperation = "destination-in";
        const cx = frame.x + frame.w / 2;
        const cy = frame.y + frame.h / 2;
        const rad = Math.max(frame.w, frame.h) * 0.78;
        const rg = octx.createRadialGradient(cx, cy, rad * 0.42, cx, cy, rad * 1.05);
        rg.addColorStop(0, "rgba(0,0,0,1)");
        rg.addColorStop(1, "rgba(0,0,0,0)");
        octx.fillStyle = rg;
        octx.fillRect(0, 0, w, h);

        ctx.drawImage(off, 0, 0, w, h);
      }

      // Thin gold hugging superellipse line
      ctx.strokeStyle = "rgba(214, 172, 86, 0.48)";
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      for (let i = 0; i <= 180; i++) {
        const hPt = ring((i / 180) * Math.PI * 2, 6);
        if (i === 0) ctx.moveTo(hPt.x, hPt.y);
        else ctx.lineTo(hPt.x, hPt.y);
      }
      ctx.stroke();
    }
  }

  // Curled title rule
  if (ruleEl) {
    const rRect = ruleEl.getBoundingClientRect();
    const ry = rRect.top - pRect.top + rRect.height / 2;
    const rw = Math.min(rRect.width, 320);
    const left = (w - rw) / 2;
    const right = left + rw;
    const curl = 5.5;
    ctx.strokeStyle = goldSolid;
    ctx.lineWidth = 1.6;
    ctx.lineCap = "round";
    ctx.beginPath();
    ctx.moveTo(left + curl * 2.4, ry);
    ctx.lineTo(right - curl * 2.4, ry);
    ctx.stroke();
    addSpiral(ctx, left + curl * 1.4, ry, curl, 1.1, -1, 0);
    addSpiral(ctx, right - curl * 1.4, ry, curl, 1.1, 1, Math.PI);
  }
}
