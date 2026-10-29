import type { ExtractedArticle } from '../content/extractArticle';

// Messages between the side panel, the service worker, and the offscreen document.
// chrome.runtime.sendMessage reaches every extension page, so each message names its target.

/** Side panel -> service worker. */
export type WorkerRequest =
  | { target: 'worker'; type: 'start-capture' }
  | { target: 'worker'; type: 'stop-capture' }
  | { target: 'worker'; type: 'discard-recording' }
  | { target: 'worker'; type: 'extract-article' };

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

/**
 * Where the page's video was when recording started, kept under STATE_KEYS.videoTime.
 * Used to add the start time to a YouTube source URL (&t=83s).
 */
export interface VideoTime {
  /** The video's position, in seconds, at the moment the recording started. */
  seconds: number;
  /** The page's URL when it was read (YouTube switches videos without reloading). */
  url?: string;
}

/** Result of the last article extraction, kept under STATE_KEYS.article. */
export type ArticleState =
  | ({ status: 'ok'; tabId: number; extractedAt: number } & ExtractedArticle)
  | { status: 'error'; tabId: number; extractedAt: number; url?: string; message: string };

export const STATE_KEYS = {
  capture: 'capture',
  targetTab: 'targetTab',
  article: 'article',
  /** The article text as the user has trimmed it in the side panel. */
  articleText: 'articleText',
  /** "article", or "transcribed:{model}" after Transcribe audio. */
  textSource: 'textSource',
  /** Model calls paid for in the side panel (transcription, paragraphize), sent with the next upload. */
  pendingUsage: 'pendingUsage',
  /** The crop the current transcript was made from, to warn when the crop changes afterwards. */
  transcribedCrop: 'transcribedCrop',
  /** VideoTime of the current recording; null when the page had no playing video. */
  videoTime: 'videoTime',
} as const;
