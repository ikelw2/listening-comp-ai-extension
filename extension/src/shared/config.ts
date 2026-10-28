// Must match host_permissions in public/manifest.json.
export const API_BASE_URL: string = import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5104';

/** Recording stops on its own after this long (PLAN.md Step 0.2). */
export const MAX_RECORDING_SECONDS = 5 * 60;

/** How often the offscreen document reports the input level to the side panel. */
export const LEVEL_INTERVAL_MS = 100;

export const RECORDING_MIME_TYPE = 'audio/webm;codecs=opus';
