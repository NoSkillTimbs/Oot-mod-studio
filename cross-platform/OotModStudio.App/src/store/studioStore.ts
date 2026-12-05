import { create } from "zustand";
import type {
  CatalogStateDto,
  InstallStatusDto,
  JobEventDto,
  LogEntry,
  ThemeMode,
  ToastItem,
  TopTab,
} from "../lib/types";

export interface PreviewOptions {
  pbr: boolean;
  textured: boolean;
  wireframe: boolean;
  skeleton: boolean;
  shadow: boolean;
  vertexColors: boolean;
  light3d: boolean;
}

interface StudioState {
  activeTab: TopTab;
  theme: ThemeMode;
  activityOpen: boolean;
  selectedModId: string | null;
  selectedCatalogId: string | null;
  selectedItemId: string | null;
  previewOpts: PreviewOptions;
  logs: LogEntry[];
  activeJobs: Record<string, JobEventDto>;
  completedJobs: Record<string, JobEventDto>;
  toasts: ToastItem[];
  catalogState: CatalogStateDto | null;
  liveInstallStatus: InstallStatusDto | null;
  dropHint: string | null;
  countdownEndsAt: number | null;
  countdownSwitches: number;

  setActiveTab: (tab: TopTab) => void;
  setTheme: (theme: ThemeMode) => void;
  toggleActivity: (open?: boolean) => void;
  setSelectedModId: (id: string | null) => void;
  setSelectedCatalogId: (id: string | null) => void;
  setSelectedItemId: (id: string | null) => void;
  togglePreviewOpt: (key: keyof PreviewOptions) => void;
  setPreviewOpts: (patch: Partial<PreviewOptions>) => void;
  pushLog: (entry: Omit<LogEntry, "id">) => void;
  upsertJob: (job: JobEventDto) => void;
  pushToast: (toast: Omit<ToastItem, "id">) => void;
  dismissToast: (id: string) => void;
  setCatalogState: (state: CatalogStateDto) => void;
  setLiveInstallStatus: (status: InstallStatusDto) => void;
  setDropHint: (hint: string | null) => void;
  pokeInstallCountdown: () => void;
  clearInstallCountdown: () => void;
}

let seq = 0;

export const useStudioStore = create<StudioState>((set) => ({
  activeTab: "Mods",
  theme: "hyrule",
  activityOpen: false,
  selectedModId: null,
  selectedCatalogId: null,
  selectedItemId: null,
  previewOpts: {
    pbr: true,
    textured: true,
    wireframe: false,
    skeleton: false,
    shadow: true,
    vertexColors: false,
    light3d: false,
  },
  logs: [],
  activeJobs: {},
  completedJobs: {},
  toasts: [],
  catalogState: null,
  liveInstallStatus: null,
  dropHint: null,
  countdownEndsAt: null,
  countdownSwitches: 0,

  setActiveTab: (activeTab) => set({ activeTab, activityOpen: false }),
  setTheme: (theme) => {
    document.documentElement.setAttribute("data-theme", theme);
    set({ theme });
  },
  toggleActivity: (open) =>
    set((s) => ({ activityOpen: open === undefined ? !s.activityOpen : open })),
  setSelectedModId: (selectedModId) => set({ selectedModId }),
  setSelectedCatalogId: (selectedCatalogId) => set({ selectedCatalogId }),
  setSelectedItemId: (selectedItemId) => set({ selectedItemId }),
  togglePreviewOpt: (key) =>
    set((s) => ({ previewOpts: { ...s.previewOpts, [key]: !s.previewOpts[key] } })),
  setPreviewOpts: (patch) =>
    set((s) => ({ previewOpts: { ...s.previewOpts, ...patch } })),
  pushLog: (entry) =>
    set((s) => ({
      logs: [...s.logs.slice(-249), { ...entry, id: `log-${++seq}` }],
    })),
  upsertJob: (job) =>
    set((s) => {
      const next = { ...s.activeJobs };
      const completed = { ...s.completedJobs };
      if (job.terminal) {
        const merged = { ...(next[job.jobId] ?? {}), ...job };
        delete next[job.jobId];
        completed[job.jobId] = merged;
        const keys = Object.keys(completed);
        if (keys.length > 20) {
          for (const k of keys.slice(0, keys.length - 20)) {
            delete completed[k];
          }
        }
      } else {
        next[job.jobId] = { ...(next[job.jobId] ?? {}), ...job };
      }
      return { activeJobs: next, completedJobs: completed };
    }),
  pushToast: (toast) => {
    const id = `toast-${++seq}`;
    set((s) => ({ toasts: [...s.toasts.slice(-4), { ...toast, id }] }));
    window.setTimeout(() => {
      set((s) => ({ toasts: s.toasts.filter((t) => t.id !== id) }));
    }, 6500);
  },
  dismissToast: (id) => set((s) => ({ toasts: s.toasts.filter((t) => t.id !== id) })),
  setCatalogState: (catalogState) => set({ catalogState }),
  setLiveInstallStatus: (liveInstallStatus) => set({ liveInstallStatus }),
  setDropHint: (dropHint) => set({ dropHint }),
  pokeInstallCountdown: () =>
    set((s) => ({
      countdownEndsAt: Date.now() + 7000,
      countdownSwitches: s.countdownSwitches + 1,
    })),
  clearInstallCountdown: () => set({ countdownEndsAt: null, countdownSwitches: 0 }),
}));
