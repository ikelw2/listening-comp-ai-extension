// Messages between the side panel, the service worker, and the offscreen document.
// chrome.runtime.sendMessage reaches every extension page, so each message names its target.

/** Side panel -> service worker. */
export type WorkerRequest =
  | { target: 'worker'; type: 'start-capture' }
  | { target: 'worker'; type: 'stop-capture' }
  | { target: 'worker'; type: 'discard-recording' };

/** Service worker -> offscreen document. */
export type OffscreenRequest =
  | { target: 'offscreen'; type: 'start'; streamId: string; maxSeconds: number }
  | { target: 'offscreen'; type: 'stop' }
  | { target: 'offscreen'; type: 'discard' };

/** Offscreen document -> service worker. */
export type OffscreenEvent =
  | { target: 'worker'; type: 'offscreen-started'; startedAt: number }
  | { target: 'worker'; type: 'offscreen-stopped'; recording: Recording }
  | { target: 'worker'; type: 'offscreen-error'; message: string };

/** Offscreen document -> side panel, sent directly while recording. */
export type PanelEvent = { target: 'panel'; type: 'level'; rms: number; peak: number };

export type WorkerMessage = WorkerRequest | OffscreenEvent;

export interface Recording {
  /** blob: URL owned by the offscreen document; valid until it is discarded. */
  blobUrl: string;
  mimeType: string;
  size: number;
  durationMs: number;
}

export interface TargetTab {
  id: number;
  url?: string;
  title?: string;
}

/** Kept in chrome.storage.session under STATE_KEYS.capture so it survives service worker restarts. */
export type CaptureState =
  | { status: 'idle' }
  | { status: 'starting' }
  | { status: 'recording'; startedAt: number; maxSeconds: number }
  | { status: 'recorded'; recording: Recording }
  | { status: 'error'; message: string };

export const STATE_KEYS = {
  capture: 'capture',
  targetTab: 'targetTab',
} as const;
