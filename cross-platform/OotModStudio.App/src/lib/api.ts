import type {
  AnimationsListResponse,
  AudioBanksResponse,
  AudioCuesResponse,
  AudioReplaceResponse,
  AudioRestoreResponse,
  CatalogResponse,
  CatalogStateDto,
  DialogueReplaceResponse,
  DialogueSearchResponse,
  DropItemDto,
  EquipmentResponse,
  ExportPlayableRequestDto,
  ExportZipResponse,
  FilesModelsResponse,
  GameModesResponse,
  HealthResponse,
  ImportBudgetDto,
  ImportBuildRequestDto,
  ImportInspectResponse,
  InstallStatusDto,
  ModAddFilesResponse,
  ModCheckResponse,
  ModFilesStatusResponse,
  ModRecompressResponse,
  ModsResponse,
  NupInfoResponse,
  NupLsResponse,
  NupSearchResponse,
  PreviewModelMeta,
  ReadinessResponse,
  ScheduleDetailResponse,
  ScheduleEditResponse,
  ScheduleSaveResponse,
  SchedulesListResponse,
  ScheduleUndoRedoResponse,
  SidecarConnection,
  StudioConfigDto,
  SwapCandidatesResponse,
  SwapPlanResponse,
  SwapRequestDto,
  SwapRestoreResponse,
  SwapRestoreStatusResponse,
  TargetDto,
  TextBoxAssetsResponse,
  VoiceSwapCandidatesResponse,
  VoiceSwapPlanResponse,
} from "./types";

export class SidecarApi {
  readonly baseUrl: string;
  readonly token: string;

  constructor(conn: SidecarConnection) {
    this.baseUrl = conn.baseUrl.replace(/\/+$/, "");
    this.token = conn.token;
  }

  private headers(extra?: Record<string, string>): HeadersInit {
    return {
      Authorization: `Bearer ${this.token}`,
      ...extra,
    };
  }

  private async requestJson<T>(path: string, init?: RequestInit): Promise<T> {
    const res = await fetch(`${this.baseUrl}${path}`, {
      ...init,
      headers: this.headers(
        init?.body
          ? { "Content-Type": "application/json", ...(init.headers as Record<string, string>) }
          : (init?.headers as Record<string, string>),
      ),
    });
    if (!res.ok) {
      let msg = `${res.status} ${res.statusText}`;
      try {
        const body = (await res.json()) as { error?: string };
        if (body.error) msg = body.error;
      } catch {
        // fallback to status text
      }
      throw new Error(msg);
    }
    return (await res.json()) as T;
  }

  // --------------------------------------------------------------------------
  // M1: Health, Readiness, Config, Targets, Drop, Mods, Install, Catalog, Preview
  // --------------------------------------------------------------------------
  getHealth(): Promise<HealthResponse> {
    return this.requestJson("/api/v1/health");
  }

  getReadiness(): Promise<ReadinessResponse> {
    return this.requestJson("/api/v1/readiness");
  }

  getConfig(): Promise<StudioConfigDto> {
    return this.requestJson("/api/v1/config");
  }

  patchConfig(patch: Partial<StudioConfigDto>): Promise<StudioConfigDto> {
    return this.requestJson("/api/v1/config", {
      method: "PATCH",
      body: JSON.stringify(patch),
    });
  }

  getTargets(): Promise<{ targets: TargetDto[] }> {
    return this.requestJson("/api/v1/targets");
  }

  detectTargets(): Promise<{ added: number; targets: TargetDto[] }> {
    return this.requestJson("/api/v1/targets/detect", { method: "POST" });
  }

  addTarget(req: { name: string; path: string; layout?: string; enabled?: boolean }): Promise<TargetDto> {
    return this.requestJson("/api/v1/targets", {
      method: "POST",
      body: JSON.stringify(req),
    });
  }

  patchTarget(index: number, patch: Partial<TargetDto>): Promise<TargetDto> {
    return this.requestJson(`/api/v1/targets/${index}`, {
      method: "PATCH",
      body: JSON.stringify(patch),
    });
  }

  deleteTarget(index: number): Promise<{ removed: string }> {
    return this.requestJson(`/api/v1/targets/${index}`, { method: "DELETE" });
  }

  identifyDrop(paths: string[]): Promise<{ items: DropItemDto[] }> {
    return this.requestJson("/api/v1/drop/identify", {
      method: "POST",
      body: JSON.stringify({ paths }),
    });
  }

  getMods(): Promise<ModsResponse> {
    return this.requestJson("/api/v1/mods");
  }

  createMod(name: string): Promise<unknown> {
    return this.requestJson("/api/v1/mods", {
      method: "POST",
      body: JSON.stringify({ name }),
    });
  }

  importMod(path: string, name?: string): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/mods/import", {
      method: "POST",
      body: JSON.stringify({ path, name, applyFixes: true }),
    });
  }

  patchMod(id: string, patch: { enabled?: boolean; name?: string }): Promise<unknown> {
    return this.requestJson(`/api/v1/mods/${encodeURIComponent(id)}`, {
      method: "PATCH",
      body: JSON.stringify(patch),
    });
  }

  reorderMods(req: { order?: string[]; id?: string; newIndex?: number }): Promise<{ order: string[] }> {
    return this.requestJson("/api/v1/mods/order", {
      method: "PUT",
      body: JSON.stringify(req),
    });
  }

  setWorkingMod(id: string | null): Promise<{ workingMod: string | null }> {
    return this.requestJson("/api/v1/mods/working", {
      method: "PUT",
      body: JSON.stringify({ modId: id }),
    });
  }

  deleteMod(id: string): Promise<{ removed: string; undoToken: string }> {
    return this.requestJson(`/api/v1/mods/${encodeURIComponent(id)}`, {
      method: "DELETE",
    });
  }

  undoModDelete(token: string): Promise<{ restored: string }> {
    return this.requestJson(`/api/v1/mods/undo/${encodeURIComponent(token)}`, {
      method: "POST",
    });
  }

  getInstallStatus(): Promise<InstallStatusDto> {
    return this.requestJson("/api/v1/install/status");
  }

  startInstall(forceSizeTable = true): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/install", {
      method: "POST",
      body: JSON.stringify({ forceSizeTable }),
    });
  }

  cancelJob(jobId: string): Promise<{ cancelled: boolean }> {
    return this.requestJson(`/api/v1/jobs/${encodeURIComponent(jobId)}`, {
      method: "DELETE",
    });
  }

  getCatalog(params?: {
    q?: string;
    kind?: string;
    category?: string;
    limit?: number;
    load?: boolean;
  }): Promise<CatalogResponse> {
    const qs = new URLSearchParams();
    if (params?.q) qs.set("q", params.q);
    if (params?.kind) qs.set("kind", params.kind);
    if (params?.category) qs.set("category", params.category);
    if (params?.limit) qs.set("limit", String(params.limit));
    if (params?.load !== undefined) qs.set("load", String(params.load));
    const qStr = qs.toString();
    return this.requestJson(`/api/v1/catalog${qStr ? `?${qStr}` : ""}`);
  }

  triggerCatalogLoad(): Promise<CatalogStateDto> {
    return this.requestJson("/api/v1/catalog/load", { method: "POST" });
  }

  async fetchPreviewGlb(opts: {
    path: string;
    scope?: "game" | "mod" | "loadorder";
    mod?: string;
    detail?: number;
    maxTexSize?: number;
    signal?: AbortSignal;
  }): Promise<ArrayBuffer> {
    const qs = new URLSearchParams({
      path: opts.path,
      scope: opts.scope ?? "game",
      detail: String(opts.detail ?? 0),
      maxTexSize: String(opts.maxTexSize ?? 0),
    });
    if (opts.mod) qs.set("mod", opts.mod);
    const res = await fetch(`${this.baseUrl}/api/v1/preview/model?${qs.toString()}`, {
      headers: this.headers(),
      signal: opts.signal,
    });
    if (!res.ok) {
      let msg = `Preview failed (${res.status})`;
      try {
        const b = (await res.json()) as { error?: string };
        if (b.error) msg = b.error;
      } catch {
        // ignore
      }
      throw new Error(msg);
    }
    return res.arrayBuffer();
  }

  fetchPreviewMeta(opts: {
    path: string;
    scope?: "game" | "mod" | "loadorder";
    mod?: string;
    detail?: number;
    signal?: AbortSignal;
  }): Promise<PreviewModelMeta> {
    const qs = new URLSearchParams({
      path: opts.path,
      scope: opts.scope ?? "game",
      detail: String(opts.detail ?? 0),
    });
    if (opts.mod) qs.set("mod", opts.mod);
    return this.requestJson(`/api/v1/preview/model/meta?${qs.toString()}`, {
      signal: opts.signal,
    });
  }

  // --------------------------------------------------------------------------
  // M2: Animations
  // --------------------------------------------------------------------------
  getAnimations(opts: {
    path: string;
    scope?: "game" | "mod" | "loadorder";
    mod?: string;
    signal?: AbortSignal;
  }): Promise<AnimationsListResponse> {
    const qs = new URLSearchParams({ path: opts.path, scope: opts.scope ?? "loadorder" });
    if (opts.mod) qs.set("mod", opts.mod);
    return this.requestJson(`/api/v1/preview/animations?${qs.toString()}`, {
      signal: opts.signal,
    });
  }

  async fetchAnimationGlb(opts: {
    path: string;
    set: string;
    clip: string;
    scope?: "game" | "mod" | "loadorder";
    mod?: string;
    signal?: AbortSignal;
  }): Promise<ArrayBuffer> {
    const qs = new URLSearchParams({
      path: opts.path,
      set: opts.set,
      clip: opts.clip,
      scope: opts.scope ?? "loadorder",
      withModel: "false",
    });
    if (opts.mod) qs.set("mod", opts.mod);
    const res = await fetch(`${this.baseUrl}/api/v1/preview/animation?${qs.toString()}`, {
      headers: this.headers(),
      signal: opts.signal,
    });
    if (!res.ok) {
      let msg = `Animation failed (${res.status})`;
      try {
        const b = (await res.json()) as { error?: string };
        if (b.error) msg = b.error;
      } catch {
        // ignore
      }
      throw new Error(msg);
    }
    return res.arrayBuffer();
  }

  exportAnimations(body: {
    actorOrModel: string;
    mod?: string | null;
    clips: { setPath: string; clip: string; cutscene?: boolean }[];
    folder: string;
    format: "glb" | "game" | "game-unpacked";
    withModel?: boolean;
  }): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/animations/export", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  importAnimation(body: {
    source: string;
    targetModel: string;
    targetArchive: string;
    mod: string;
    name?: string;
    replace?: string;
    loop?: boolean;
    inPlace?: boolean;
    matchRestPose?: boolean;
  }): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/animations/import", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  // --------------------------------------------------------------------------
  // M2: Swaps & Equipment
  // --------------------------------------------------------------------------
  getSwapCandidates(target: string, onlyGood = true): Promise<SwapCandidatesResponse> {
    const qs = new URLSearchParams({ target, onlyGood: String(onlyGood) });
    return this.requestJson(`/api/v1/swaps/candidates?${qs.toString()}`);
  }

  planSwap(req: SwapRequestDto): Promise<SwapPlanResponse> {
    return this.requestJson("/api/v1/swaps/plan", {
      method: "POST",
      body: JSON.stringify(req),
    });
  }

  applySwap(req: SwapRequestDto): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/swaps/apply", {
      method: "POST",
      body: JSON.stringify(req),
    });
  }

  getSwapRestoreStatus(mod: string, target: string): Promise<SwapRestoreStatusResponse> {
    const qs = new URLSearchParams({ mod, target });
    return this.requestJson(`/api/v1/swaps/restore/status?${qs.toString()}`);
  }

  restoreSwap(mod: string, target: string): Promise<SwapRestoreResponse> {
    return this.requestJson("/api/v1/swaps/restore", {
      method: "POST",
      body: JSON.stringify({ mod, target }),
    });
  }

  getEquipment(mod: string, player: "Player_Adult" | "Player_Child"): Promise<EquipmentResponse> {
    const qs = new URLSearchParams({ mod, player });
    return this.requestJson(`/api/v1/swaps/equipment?${qs.toString()}`);
  }

  saveEquipment(body: {
    mod: string;
    player: "Player_Adult" | "Player_Child";
    autoFit?: boolean;
    points?: {
      bone: string;
      state: "hand" | "reset";
      offset: [number, number, number];
      turn: [number, number, number];
    }[];
  }): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/swaps/equipment", {
      method: "PUT",
      body: JSON.stringify(body),
    });
  }

  // --------------------------------------------------------------------------
  // M2: Custom 3D Import
  // --------------------------------------------------------------------------
  inspectImport(body: {
    source: string;
    targetRomfsPath?: string;
    madeFrom?: string;
    keepColors?: boolean;
    keepProportions?: boolean;
    playAsColours?: boolean;
    size?: "hip" | "height" | "oot";
  }): Promise<ImportInspectResponse> {
    return this.requestJson("/api/v1/import/inspect", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  getImportBudget(romfsPath: string, sourceTriangles: number): Promise<ImportBudgetDto> {
    const qs = new URLSearchParams({
      romfsPath,
      sourceTriangles: String(sourceTriangles),
    });
    return this.requestJson(`/api/v1/import/budget?${qs.toString()}`);
  }

  buildImport(body: ImportBuildRequestDto): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/import/build", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  // --------------------------------------------------------------------------
  // M3: Audio & Voice Swap
  // --------------------------------------------------------------------------
  getAudioBanks(mod?: string | null): Promise<AudioBanksResponse> {
    const qs = new URLSearchParams();
    if (mod) qs.set("mod", mod);
    const q = qs.toString();
    return this.requestJson(`/api/v1/audio/banks${q ? `?${q}` : ""}`);
  }

  getAudioCues(opts: {
    bank?: string;
    category?: string;
    q?: string;
    mod?: string | null;
    limit?: number;
  }): Promise<AudioCuesResponse> {
    const qs = new URLSearchParams();
    if (opts.bank) qs.set("bank", opts.bank);
    if (opts.category) qs.set("category", opts.category);
    if (opts.q) qs.set("q", opts.q);
    if (opts.mod) qs.set("mod", opts.mod);
    if (opts.limit) qs.set("limit", String(opts.limit));
    const q = qs.toString();
    return this.requestJson(`/api/v1/audio/cues${q ? `?${q}` : ""}`);
  }

  async fetchAudioWav(opts: {
    cue: string;
    bank?: string;
    mod?: string | null;
    original?: boolean;
    signal?: AbortSignal;
  }): Promise<ArrayBuffer> {
    const qs = new URLSearchParams({ cue: opts.cue });
    if (opts.bank) qs.set("bank", opts.bank);
    if (opts.mod) qs.set("mod", opts.mod);
    if (opts.original) qs.set("original", "true");
    const res = await fetch(`${this.baseUrl}/api/v1/audio/preview.wav?${qs.toString()}`, {
      headers: this.headers(),
      signal: opts.signal,
    });
    if (!res.ok) {
      let msg = `Audio preview failed (${res.status})`;
      try {
        const b = (await res.json()) as { error?: string };
        if (b.error) msg = b.error;
      } catch {
        // ignore
      }
      throw new Error(msg);
    }
    return res.arrayBuffer();
  }

  replaceAudio(body: {
    cue: string;
    sourceFile?: string;
    sourceCue?: string;
    mod?: string | null;
  }): Promise<AudioReplaceResponse> {
    return this.requestJson("/api/v1/audio/replace", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  restoreAudio(body: { cue: string; mod?: string | null }): Promise<AudioRestoreResponse> {
    return this.requestJson("/api/v1/audio/restore", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  getVoiceSwapCandidates(lang = "USen"): Promise<VoiceSwapCandidatesResponse> {
    const qs = new URLSearchParams({ lang });
    return this.requestJson(`/api/v1/audio/voice-swap/candidates?${qs.toString()}`);
  }

  planVoiceSwap(body: {
    sourceId: string;
    target: "Player_Adult" | "Player_Child";
    lang?: string;
  }): Promise<VoiceSwapPlanResponse> {
    return this.requestJson("/api/v1/audio/voice-swap/plan", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  applyVoiceSwap(body: {
    sourceId: string;
    target: "Player_Adult" | "Player_Child";
    mod?: string | null;
    lang?: string;
  }): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/audio/voice-swap/apply", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  removeVoiceSwap(body: {
    target: "Player_Adult" | "Player_Child";
    mod?: string | null;
  }): Promise<{ removed: string[]; target: string }> {
    return this.requestJson("/api/v1/audio/voice-swap/remove", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  // --------------------------------------------------------------------------
  // M3: Schedules
  // --------------------------------------------------------------------------
  getSchedules(opts?: { all?: boolean; mod?: string | null }): Promise<SchedulesListResponse> {
    const qs = new URLSearchParams();
    if (opts?.all) qs.set("all", "true");
    if (opts?.mod) qs.set("mod", opts.mod);
    const q = qs.toString();
    return this.requestJson(`/api/v1/schedules${q ? `?${q}` : ""}`);
  }

  getScheduleDetail(npc: string, mod?: string | null): Promise<ScheduleDetailResponse> {
    const qs = new URLSearchParams();
    if (mod) qs.set("mod", mod);
    const q = qs.toString();
    return this.requestJson(`/api/v1/schedules/${encodeURIComponent(npc)}${q ? `?${q}` : ""}`);
  }

  editSchedule(
    npc: string,
    body: {
      action: "insert" | "replace";
      table: number;
      startMinute?: number;
      minutes?: number;
      stepIndex?: number;
      animation: string;
    },
  ): Promise<ScheduleEditResponse> {
    return this.requestJson(`/api/v1/schedules/${encodeURIComponent(npc)}/edit`, {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  refreshSchedules(): Promise<{ count: number; refreshed: boolean }> {
    return this.requestJson("/api/v1/schedules/refresh", { method: "POST" });
  }

  saveSchedules(mod?: string | null): Promise<ScheduleSaveResponse> {
    return this.requestJson("/api/v1/schedules/save", {
      method: "POST",
      body: JSON.stringify({ mod: mod ?? undefined }),
    });
  }

  undoSchedule(): Promise<ScheduleUndoRedoResponse> {
    return this.requestJson("/api/v1/schedules/undo", { method: "POST" });
  }

  redoSchedule(): Promise<ScheduleUndoRedoResponse> {
    return this.requestJson("/api/v1/schedules/redo", { method: "POST" });
  }

  // --------------------------------------------------------------------------
  // M3: Dialogue & TextBox Preview
  // --------------------------------------------------------------------------
  searchDialogue(opts: {
    q: string;
    quoted?: boolean;
    matchCase?: boolean;
    wholeWord?: boolean;
    lang?: string;
    mod?: string | null;
    limit?: number;
  }): Promise<DialogueSearchResponse> {
    const qs = new URLSearchParams({ q: opts.q });
    if (opts.quoted) qs.set("quoted", "true");
    if (opts.matchCase) qs.set("matchCase", "true");
    if (opts.wholeWord) qs.set("wholeWord", "true");
    if (opts.lang) qs.set("lang", opts.lang);
    if (opts.mod) qs.set("mod", opts.mod);
    if (opts.limit) qs.set("limit", String(opts.limit));
    return this.requestJson(`/api/v1/dialogue/search?${qs.toString()}`);
  }

  replaceDialogue(body: {
    query: string;
    replacement: string;
    quoted?: boolean;
    matchCase?: boolean;
    wholeWord?: boolean;
    lang?: string;
    mod?: string | null;
    dryRun?: boolean;
    ids?: string[];
  }): Promise<DialogueReplaceResponse> {
    return this.requestJson("/api/v1/dialogue/replace", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  getTextBoxAssets(): Promise<TextBoxAssetsResponse> {
    return this.requestJson("/api/v1/dialogue/textbox/assets");
  }

  async fetchDialogueFont(face: string): Promise<ArrayBuffer> {
    const res = await fetch(`${this.baseUrl}/api/v1/dialogue/font/${encodeURIComponent(face)}`, {
      headers: this.headers(),
    });
    if (!res.ok) {
      throw new Error(`Font load failed (${res.status})`);
    }
    return res.arrayBuffer();
  }

  // --------------------------------------------------------------------------
  // M4: NUP Explorer, Files/Workshop, Mod Check, Export Playable, Game Modes
  // --------------------------------------------------------------------------
  getNupInfo(): Promise<NupInfoResponse> {
    return this.requestJson("/api/v1/nup/info");
  }

  lsNup(packageIndex: number, dir = ""): Promise<NupLsResponse> {
    const qs = new URLSearchParams({ package: String(packageIndex), dir });
    return this.requestJson(`/api/v1/nup/ls?${qs.toString()}`);
  }

  searchNup(q: string, limit = 200): Promise<NupSearchResponse> {
    const qs = new URLSearchParams({ q, limit: String(limit) });
    return this.requestJson(`/api/v1/nup/search?${qs.toString()}`);
  }

  extractNup(body: {
    mode?: "subtree" | "package" | "all" | "single";
    package?: number;
    subtree?: string;
    fileIndex?: number;
    destination?: string;
  }): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/nup/extract", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  verifyNup(deep = false): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/nup/verify", {
      method: "POST",
      body: JSON.stringify({ deep }),
    });
  }

  getFilesModels(opts?: {
    q?: string;
    group?: string;
    kind?: string;
    mod?: string | null;
    limit?: number;
  }): Promise<FilesModelsResponse> {
    const qs = new URLSearchParams();
    if (opts?.q) qs.set("q", opts.q);
    if (opts?.group && opts.group !== "All") qs.set("group", opts.group);
    if (opts?.kind && opts.kind !== "All") qs.set("kind", opts.kind);
    if (opts?.mod) qs.set("mod", opts.mod);
    if (opts?.limit) qs.set("limit", String(opts.limit));
    const q = qs.toString();
    return this.requestJson(`/api/v1/files/models${q ? `?${q}` : ""}`);
  }

  addFilesToMod(body: {
    romfsPaths?: string[];
    sourceFile?: string;
    mod?: string | null;
    overwrite?: boolean;
  }): Promise<ModAddFilesResponse> {
    return this.requestJson("/api/v1/files/mod-add", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  recompressModFiles(mod?: string | null): Promise<ModRecompressResponse> {
    return this.requestJson("/api/v1/files/mod-recompress", {
      method: "POST",
      body: JSON.stringify({ mod: mod ?? undefined }),
    });
  }

  getModFilesStatus(mod?: string | null): Promise<ModFilesStatusResponse> {
    const qs = new URLSearchParams();
    if (mod) qs.set("mod", mod);
    const q = qs.toString();
    return this.requestJson(`/api/v1/files/mod-status${q ? `?${q}` : ""}`);
  }

  checkMod(body: { mod?: string; path?: string }): Promise<ModCheckResponse> {
    return this.requestJson("/api/v1/mods/check", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  exportPlayableMod(body: ExportPlayableRequestDto): Promise<{ jobId: string }> {
    return this.requestJson("/api/v1/mods/export-playable", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  exportModZip(body: { mod: string; destination?: string }): Promise<ExportZipResponse> {
    return this.requestJson("/api/v1/mods/export-zip", {
      method: "POST",
      body: JSON.stringify(body),
    });
  }

  getGameModes(): Promise<GameModesResponse> {
    return this.requestJson("/api/v1/games/modes");
  }

  setGameMode(mode: string): Promise<{
    currentMode: string;
    mode: { id: string; title: string; game: string; platform: string; description: string };
  }> {
    return this.requestJson("/api/v1/games/mode", {
      method: "POST",
      body: JSON.stringify({ mode }),
    });
  }

  // --------------------------------------------------------------------------
  // SSE Event Stream (Bearer-authenticated fetch + ReadableStream)
  // --------------------------------------------------------------------------
  subscribeEvents(
    onEvent: (type: string, data: unknown) => void,
    onError?: (err: unknown) => void,
  ): () => void {
    const ctrl = new AbortController();
    let closed = false;

    const connect = async () => {
      while (!closed) {
        try {
          const res = await fetch(`${this.baseUrl}/api/v1/events`, {
            headers: this.headers({ Accept: "text/event-stream" }),
            signal: ctrl.signal,
          });
          if (!res.ok || !res.body) {
            throw new Error(`SSE HTTP ${res.status}`);
          }
          const reader = res.body.getReader();
          const decoder = new TextDecoder();
          let buffer = "";
          let eventType = "message";
          let dataLines: string[] = [];

          while (!closed) {
            const { value, done } = await reader.read();
            if (done) break;
            buffer += decoder.decode(value, { stream: true });
            const lines = buffer.split(/\r?\n/);
            buffer = lines.pop() ?? "";
            for (const line of lines) {
              if (line === "") {
                if (dataLines.length > 0) {
                  const raw = dataLines.join("\n");
                  try {
                    onEvent(eventType, JSON.parse(raw));
                  } catch {
                    onEvent(eventType, raw);
                  }
                }
                eventType = "message";
                dataLines = [];
              } else if (line.startsWith("event:")) {
                eventType = line.slice(6).trim();
              } else if (line.startsWith("data:")) {
                dataLines.push(line.slice(5).trim());
              }
            }
          }
        } catch (err) {
          if (closed || ctrl.signal.aborted) return;
          onError?.(err);
          await new Promise((r) => setTimeout(r, 1500));
        }
      }
    };

    void connect();
    return () => {
      closed = true;
      ctrl.abort();
    };
  }
}
