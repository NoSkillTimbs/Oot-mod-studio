export type ThemeMode = "hyrule" | "dark";

export type TopTab = "Mods" | "Characters" | "Items" | "Audio" | "Schedules" | "Files" | "Settings";

export interface SidecarConnection {
  baseUrl: string;
  token: string;
  port: number;
  pid: number;
  protocolVersion: number;
  platform: string;
}

export interface HealthResponse {
  ok: boolean;
  protocolVersion: number;
  version: string;
  platform: string;
  pid: number;
}

export interface ReadinessRow {
  key: string;
  label: string;
  state: "ready" | "warning" | "missing" | "optional";
  detail: string;
  action?: string | null;
}

export interface ReadinessResponse {
  ready: boolean;
  readyCount: number;
  totalCount: number;
  rows: ReadinessRow[];
  capabilities: {
    hasDump: boolean;
    hasGame: boolean;
    hasAssimp: boolean;
    hasBlender: boolean;
    platform: string;
  };
}

export interface StudioConfigDto {
  gameNup: string | null;
  gameRomfs: string | null;
  modLibrary: string | null;
  modRoot: string | null;
  dataRoot: string | null;
  blenderExe: string | null;
  version: number | null;
  theme: ThemeMode;
  hyruleStyle: boolean;
  darkMode: boolean;
  studioLook: boolean;
  studioLookStyle: boolean;
  light3d: boolean | null;
  previewTextured: boolean;
  previewSkeleton: boolean;
  welcomeSeen: boolean;
  autoRestbl: boolean;
  autoRecompress: boolean;
  panelWidths: Record<string, number>;
  uiFolds: Record<string, boolean>;
  loadProblem: string | null;
}

export interface TargetDto {
  index: number;
  name: string;
  path: string;
  layout: string;
  enabled: boolean;
  autoAdded: boolean;
}

export interface ModModelChoice {
  romfsPath: string;
  name: string;
  kind: string;
  age?: string | null;
}

export interface ModClashDto {
  resource: string;
  what: string;
  outcome: string;
  winner?: string | null;
  reason?: string | null;
}

export interface ModDto {
  id: string;
  name: string;
  folder: string;
  enabled: boolean;
  isImported: boolean;
  order: number;
  isWorking: boolean;
  summary: string;
  author?: string | null;
  version?: string | null;
  targetCharacter?: string | null;
  fileCount: number;
  codePatchCount: number;
  modelChoices: ModModelChoice[];
  clashes: ModClashDto[];
}

export interface InstallStatusDto {
  state: "no_target" | "up_to_date" | "waiting" | "installing" | "failed" | "checking";
  changes: number;
  detail: string;
  waiting: string[];
  clashes: ModClashDto[];
  installing: boolean;
}

export interface ModsResponse {
  libraryRoot: string;
  workingMod: string | null;
  listProblem: string | null;
  installStatus: InstallStatusDto;
  mods: ModDto[];
}

export interface CatalogStateDto {
  state: "no_dump" | "dump_missing" | "unloaded" | "loading" | "ready" | "failed";
  done: number;
  total: number;
  item?: string | null;
  error?: string | null;
  entryCount: number;
}

export interface CatalogEntryDto {
  id: string;
  displayName: string;
  romfsPath: string;
  archive: string;
  modelName: string;
  category: string;
  kind: string;
  slot?: string | null;
  boneCount: number;
  meshCount: number;
  materialCount: number;
  actors: string[];
}

export interface CatalogResponse {
  state: CatalogStateDto;
  total?: number;
  categories?: string[];
  slots?: string[];
  entries: CatalogEntryDto[];
}

export interface PreviewMaterialMeta {
  name: string;
  albedo?: string | null;
  eyeLayer: "none" | "shadow" | "cornea";
  maskTexture?: string | null;
  maskSrgb: boolean;
  maskIsRed: boolean;
  alphaTest: boolean;
  alphaRef: number;
  translucent: boolean;
  vertexColours: boolean;
  constantColor?: number[] | null;
  textures: Record<string, string>;
}

export interface PreviewPartGroupMeta {
  part: string;
  meshes: string[];
}

export interface PreviewModelMeta {
  name: string;
  bounds: { min: number[]; max: number[] };
  defaultHiddenBones: string[];
  hasAlternateForm: boolean;
  lodCount: number;
  stats: {
    meshes: number;
    triangles: number;
    vertices: number;
    bones: number;
    materials: number;
    textures: number;
  };
  partGroups: PreviewPartGroupMeta[];
  materials: PreviewMaterialMeta[];
  warnings: string[];
}

export interface JobEventDto {
  jobId: string;
  key: string;
  title: string;
  fraction?: number | null;
  detail?: string;
  cancellable?: boolean;
  terminal?: boolean;
  outcome?: "running" | "done" | "cancelled" | "failed";
  error?: string | null;
  resultCard?: unknown;
}

export interface LogEntry {
  id: string;
  ts: string;
  tone: "info" | "good" | "warn" | "bad";
  text: string;
  jobKey?: string;
}

export interface ToastItem {
  id: string;
  tone: "info" | "good" | "warn" | "bad";
  text: string;
  undoToken?: string;
}

export interface DropItemDto {
  path: string;
  kind: string;
  reason?: string | null;
  companions?: string[];
  innerPath?: string | null;
  inContainer?: boolean;
}

// ============================================================================
// M2 DTOs: Animations, Swaps, Equipment, Custom 3D Import
// ============================================================================
export interface AnimationClipDto {
  name: string;
  frameCount: number;
  loop: boolean;
  baked: boolean;
  hasMaterialAnim: boolean;
  hasVisibilityAnim: boolean;
}

export interface AnimationSetDto {
  setPath: string;
  name: string;
  cutscene: boolean;
  clips: AnimationClipDto[];
}

export interface AnimationsListResponse {
  romfsPath: string;
  actor?: string | null;
  sets: AnimationSetDto[];
}

export interface SwapCandidateDto {
  id: string;
  actor: string;
  displayName: string;
  romfsPath: string;
  category: string;
  boneCount: number;
  isGoodFit: boolean;
  reason?: string | null;
}

export interface SwapCandidatesResponse {
  target: string;
  isPlayer: boolean;
  candidates: SwapCandidateDto[];
}

export interface SwapRequestDto {
  targetActor: string;
  sourceActor: string;
  mod?: string | null;
  cutscenes?: boolean;
  matchSize?: boolean;
  fixAxes?: boolean;
  tuneDresses?: boolean;
  fitEquipment?: boolean;
  hairOverEquipment?: boolean;
  dialogue?: boolean;
  leftOutMeshes?: string[];
}

export interface SwapPlanResponse {
  targetActor: string;
  sourceActor: string;
  isPlayer: boolean;
  newModel: string;
  fmdb: string;
  fileCount: number;
  animSetCount: number;
  cutsceneCount: number;
  tunics: string[];
  parts: string[];
  leftOut: string[];
  notes: string[];
  warnings: string[];
  files: { romfsPath: string; what: string; isNew: boolean }[];
}

export interface SwapRestoreStatusResponse {
  canRestore: boolean;
  description?: string | null;
  files: string[];
  reason?: string | null;
}

export interface SwapRestoreResponse {
  restored: boolean;
  removedCount: number;
  restoredCount: number;
  notes: string[];
}

export interface EquipmentPointDto {
  bone: string;
  label: string;
  where: string;
  turnHeld: boolean;
  state: "default" | "auto" | "hand" | "reset";
  offset: [number, number, number]; // metres
  turn: [number, number, number];   // degrees
}

export interface EquipmentResponse {
  hasSwap: boolean;
  swapKey?: string | null;
  sourceActor?: string | null;
  newModel?: string | null;
  points: EquipmentPointDto[];
}

export interface ImportTierDto {
  name: string;
  triangles: number;
  note: string;
}

export interface ImportBudgetDto {
  romfsPath?: string;
  vanillaTriangles?: number;
  recommendedTriangles: number;
  maxTriangles: number;
  tiers: ImportTierDto[];
}

export interface ImportInspectResponse {
  source: string;
  hasAssimp: boolean;
  hasBlender: boolean;
  meshes: number;
  triangles: number;
  bones: number;
  materials: number;
  parts: { name: string; triangles: number; hiddenInFile: boolean }[];
  bodyCoverage: string;
  fitWarnings: string[];
  fitNotes: string[];
  materialLines: string[];
  budget?: ImportBudgetDto | null;
  guessedMadeFrom?: string | null;
  looksLikeGameEdit: boolean;
}

export interface ImportBuildRequestDto {
  source: string;
  targetRomfsPath: string;
  mod: string;
  triangles?: number;
  tier?: string;
  madeFrom?: string;
  keepHead?: boolean;
  gameWeights?: boolean;
  keepColors?: boolean;
  keepProportions?: boolean;
  playAsColours?: boolean;
  size?: "hip" | "height" | "oot";
  physics?: boolean;
  cutscenes?: boolean;
  leftOut?: string[];
}

// ============================================================================
// M3 DTOs: Audio, Voice Swap, Schedules, Dialogue & TextBox Preview
// ============================================================================
export interface AudioBankDto {
  id: string;
  name: string;
  category: string;
  group: string;
  cueCount: number;
  modifiedCount: number;
}

export interface AudioBanksResponse {
  categories: string[];
  totalCues: number;
  banks: AudioBankDto[];
}

export interface AudioCueDto {
  cue: string;
  name: string;
  category: string;
  group: string;
  bank: string;
  banks: string[];
  duration: number;
  sampleRate: number;
  channels: number;
  loops: boolean;
  streamed: boolean;
  kindText: string;
  compatKey?: string | null;
  modified: boolean;
  pickType: "original" | "cue" | "file";
  pickValue?: string | null;
}

export interface AudioCuesResponse {
  total: number;
  cues: AudioCueDto[];
}

export interface AudioReplaceResponse {
  cue: string;
  writtenCount: number;
  bankSizes?: Record<string, number>;
  pickType: string;
  pickValue?: string | null;
}

export interface AudioRestoreResponse {
  cue: string;
  restored: boolean;
  writtenCount: number;
}

export interface VoiceSwapCandidateDto {
  id: string;
  name: string;
  bankName: string;
  bankPath: string;
  how: string;
}

export interface VoiceSwapCandidatesResponse {
  targets: string[];
  languages: string[];
  candidates: VoiceSwapCandidateDto[];
}

export interface VoiceSwapPlanCueDto {
  cue: string;
  family: string;
  group?: string | null;
  seconds: number;
  sourceClip?: string | null;
  sourceSeconds?: number | null;
  reason: string;
}

export interface VoiceSwapPlanResponse {
  target: string;
  barsPath: string;
  bankName: string;
  summary: string;
  replacedCount: number;
  totalCount: number;
  notes: string[];
  cues: VoiceSwapPlanCueDto[];
}

export interface ScheduleSummaryDto {
  name: string;
  character: string;
  friendlyName: string;
  region?: string | null;
  inPack: boolean;
  hasClock: boolean;
  tableCount: number;
  stepCount: number;
  readFromMod?: boolean;
  dirty: boolean;
}

export interface SchedulesListResponse {
  loaded: boolean;
  modRoot?: string | null;
  canUndo: boolean;
  canRedo: boolean;
  undoLabel?: string | null;
  redoLabel?: string | null;
  hasUnsaved: boolean;
  schedules: ScheduleSummaryDto[];
}

export interface ScheduleSegmentDto {
  index: number;
  startMinute: number;
  endMinute: number;
  startClock: string;
  endClock: string;
  action: string;
  animation: string;
  arrivalAS?: string | null;
  waitArrivalAS?: string | null;
  movingAS?: string | null;
  emotion?: string | null;
  where?: string | null;
}

export interface ScheduleEventDto {
  type: string;
  eventName?: string | null;
  talkEvent?: string | null;
  nearEvent?: string | null;
  isGathering: boolean;
}

export interface ScheduleTableDto {
  index: number;
  key: string;
  label: string;
  friendlyLabel: string;
  condition?: string | null;
  reverse: boolean;
  segments: ScheduleSegmentDto[];
  events: ScheduleEventDto[];
}

export interface SchedulePlacementDto {
  scene: string;
  region: string;
  x: number;
  y: number;
  z: number;
  moveRadius: number;
  anchors: { name: string; x: number; y: number; z: number }[];
}

export interface ScheduleLocationSlotDto {
  key: string;
  location: string;
  title: string;
  tables: number[];
  everywhere: boolean;
}

export interface ScheduleLineDto {
  id: string;
  file: string;
  label: string;
  situation: string;
  detail?: string | null;
  markup: string;
  plainText: string;
  gameMarkup?: string | null;
  fromMod?: boolean;
}

export interface ScheduleDetailResponse {
  name: string;
  character: string;
  friendlyName: string;
  romfsPath: string;
  inPack: boolean;
  readFromMod?: boolean;
  dirty: boolean;
  tables: ScheduleTableDto[];
  placements: SchedulePlacementDto[];
  locationSlots: ScheduleLocationSlotDto[];
  sequences: { name: string; clips: string[] }[];
  lines: ScheduleLineDto[];
}

export interface ScheduleEditResponse {
  ok: boolean;
  label?: string | null;
  errors: string[];
  warnings: string[];
  canUndo: boolean;
  canRedo: boolean;
  undoLabel?: string | null;
}

export interface ScheduleSaveResponse {
  written: string[];
  refused: { schedule: string; why: string }[];
  lines: string[];
}

export interface ScheduleUndoRedoResponse {
  ok: boolean;
  label?: string | null;
  canUndo: boolean;
  canRedo: boolean;
  undoLabel?: string | null;
  redoLabel?: string | null;
}

export interface DialogueHitDto {
  id: string;
  file: string;
  label: string;
  character: string;
  characterName: string;
  situation: string;
  detail?: string | null;
  markup: string;
  plainText: string;
  gameMarkup?: string | null;
  fromMod?: boolean;
  bySwap: boolean;
  ranges: { start: number; length: number }[];
}

export interface DialogueSearchResponse {
  query: string;
  term: string;
  language: string;
  totalHits: number;
  languages: string[];
  hits: DialogueHitDto[];
}

export interface DialogueReplacePreviewDto {
  id: string;
  file: string;
  label: string;
  character: string;
  before: string;
  after?: string | null;
  overflows: boolean;
  fitProblems: string[];
  skipped?: boolean;
}

export interface DialogueReplaceResponse {
  dryRun: boolean;
  matchCount: number;
  replacedCount: number;
  overflowCount: number;
  previews: DialogueReplacePreviewDto[];
  writtenFile?: string | null;
}

export interface TextBoxAssetsResponse {
  dialogLayout: string;
  canvasWidth: number;
  canvasHeight: number;
  messageBox: {
    width: number;
    height: number;
    fontSize: number;
    charSpace: number;
    lineSpace: number;
    centreX: number;
  };
  fonts: {
    dialogue: string;
    symbol?: string | null;
    unitsPerEm: number;
    ascender: number;
    descender: number;
  };
  textures: string[];
  missingTextures: string[];
  panes: {
    name: string;
    kind: string;
    visible: boolean;
    x: number;
    y: number;
    width: number;
    height: number;
    alpha: number;
    originX: number;
    originY: number;
    texture?: string | null;
  }[];
}

// ============================================================================
// M4 DTOs: NUP Explorer, Files/Workshop, Mod Check, Export Playable, Game Modes
// ============================================================================
export interface NupPackageDto {
  index: number;
  titleId: string;
  kind: number;
  kindName: string;
  version: number;
  hasRomFs: boolean;
  hasExeFs: boolean;
  title?: string | null;
  publisher?: string | null;
  displayVersion?: string | null;
  buildId?: string | null;
  fileCount: number;
  uncompressedBytes: number;
  storedBytes: number;
  uncompressedText: string;
  storedText: string;
}

export interface NupInfoResponse {
  available: boolean;
  path?: string | null;
  fileSize: number;
  fileSizeText: string;
  packageCount: number;
  totalFiles: number;
  packages: NupPackageDto[];
}

export interface NupEntryDto {
  name: string;
  path: string;
  isDir: boolean;
  index: number;
  size?: number | null;
  sizeText?: string | null;
  extentSize?: number | null;
  codec?: string | null;
}

export interface NupLsResponse {
  package: number;
  dir: string;
  parent?: string | null;
  entries: NupEntryDto[];
}

export interface NupSearchResponse {
  query: string;
  total: number;
  truncated: boolean;
  results: {
    fileIndex: number;
    path: string;
    name: string;
    size: number;
    sizeText: string;
  }[];
}

export interface FileModelDto {
  romfsPath: string;
  fileName: string;
  actor: string;
  part: string;
  friendlyName: string;
  group: string;
  kind: string;
  codec: string;
  storedSize: number;
  storedSizeText: string;
  inMod: boolean;
  vanillaRestbl?: number | null;
}

export interface FilesModelsResponse {
  total: number;
  groups: string[];
  kinds: string[];
  models: FileModelDto[];
}

export interface ModAddFilesResponse {
  mod: string;
  added: string[];
  notes: string[];
}

export interface ModRecompressResponse {
  mod: string;
  count: number;
  files: { file: string; before: number; after: number; saved: number }[];
}

export interface ModFilesStatusResponse {
  hasMod: boolean;
  mod?: string | null;
  folder?: string | null;
  romfsPath?: string | null;
  fileCount: number;
  exefsCount: number;
  totalBytes: number;
  totalBytesText: string;
  nonDictZsCount: number;
  restbl?: {
    version: number;
    versionName: string;
    files: number;
    modified: number;
    added: number;
    grown: number;
    removed: number;
    changed: number;
    summary: string;
  } | null;
  files: {
    romfsPath: string;
    size: number;
    sizeText: string;
    isZs: boolean;
    dictionaryId: number;
    needsRecompress: boolean;
    kind: string;
  }[];
}

export interface ModCheckFindingDto {
  level: "Problem" | "Warning" | "Info";
  text: string;
  file?: string | null;
  fix?: string | null;
}

export interface ModCheckResponse {
  mod: string;
  folder: string;
  ok: boolean;
  fileCount: number;
  exefsCount: number;
  summary: {
    problems: number;
    warnings: number;
    infos: number;
  };
  findings: ModCheckFindingDto[];
}

export interface ExportPlayableRequestDto {
  mod?: string | null;
  actor?: string | null;
  playerKind?: "Child" | "Adult";
  name?: string | null;
  author?: string | null;
  modVersion?: string | null;
  description?: string | null;
  layout?: "zip" | "eden" | "ryujinx";
  destination?: string | null;
  gameVersion?: number;
  includeCharacterSwaps?: boolean;
  includeOtherFiles?: boolean;
  verify?: boolean;
}

export interface ExportZipResponse {
  mod: string;
  zipPath: string;
  folderName: string;
  sizeBytes: number;
  sizeText: string;
  whereItGoes: string;
}

export interface GameModeDto {
  id: string;
  title: string;
  game: string;
  platform: string;
  description: string;
  isCurrent: boolean;
  formats: { extension: string; description: string; import: boolean; export: boolean }[];
  features: { feature: string; support: string; how: string }[];
  characters: { id: string; name: string; note: string }[];
  runtimes: { id: string; name: string; help: string }[];
}

export interface GameModesResponse {
  currentMode: string;
  modes: GameModeDto[];
}
