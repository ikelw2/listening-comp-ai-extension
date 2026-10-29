import { extractArticle, type ExtractedArticle } from '../content/extractArticle';
import { MAX_RECORDING_SECONDS } from '../shared/config';
import {
  STATE_KEYS,
  type ArticleState,
  type CaptureState,
  type OffscreenRequest,
  type TargetTab,
  type VideoTime,
  type WorkerMessage,
} from '../shared/messages';

const OFFSCREEN_URL = chrome.runtime.getURL('offscreen.html');

// Clicking the toolbar icon is the user gesture that grants activeTab, which
// tabCapture.getMediaStreamId needs. It also marks that tab as the one to record.
chrome.action.onClicked.addListener((tab) => {
  // sidePanel.open must run synchronously inside the gesture, before any await.
  void chrome.sidePanel.open({ windowId: tab.windowId });
  if (tab.id !== undefined) {
    const target: TargetTab = { id: tab.id, url: tab.url, title: tab.title };
    void chrome.storage.session.set({ [STATE_KEYS.targetTab]: target });
    void extractIfNew(target);
  }
});

chrome.runtime.onMessage.addListener((message: WorkerMessage) => {
  if (message?.target !== 'worker') return;
  void handle(message);
});

async function handle(message: WorkerMessage): Promise<void> {
  switch (message.type) {
    case 'start-capture':
      return startCapture();
    case 'stop-capture':
      return sendToOffscreen({ target: 'offscreen', type: 'stop' });
    case 'discard-recording':
      return discardRecording();
    case 'extract-article': {
      const target = await getTargetTab();
      if (target) return extractArticleText(target.id);
      return;
    }
    case 'offscreen-started':
      await setState({ status: 'recording', startedAt: message.startedAt, maxSeconds: MAX_RECORDING_SECONDS });
      return recordVideoTime(message.startedAt);
    case 'offscreen-stopped':
      return setState({ status: 'recorded', recording: message.recording });
    case 'offscreen-error':
      await setState({ status: 'error', message: message.message });
      return closeOffscreen();
  }
}

async function startCapture(): Promise<void> {
  const state = await getState();
  if (state.status === 'starting' || state.status === 'recording') return;

  const target = await getTargetTab();
  if (!target) {
    return setState({ status: 'error', message: 'Click the LComp toolbar icon on the tab you want to record.' });
  }

  await setState({ status: 'starting' });
  await chrome.storage.session.set({ [STATE_KEYS.videoTime]: null });
  try {
    // A previous take may still be held by the offscreen document.
    await sendToOffscreen({ target: 'offscreen', type: 'discard' });
    const streamId = await chrome.tabCapture.getMediaStreamId({ targetTabId: target.id });
    await ensureOffscreen();
    await sendToOffscreen({ target: 'offscreen', type: 'start', streamId, maxSeconds: MAX_RECORDING_SECONDS });
  } catch (err) {
    let message = err instanceof Error ? err.message : String(err);
    if (/invoked|activeTab/i.test(message)) {
      message = 'Chrome needs a fresh click on the LComp toolbar icon for this tab (it resets when the page navigates). ' + message;
    }
    await setState({ status: 'error', message });
  }
}

/**
 * Reads where the page's video (e.g. YouTube) was when recording started, so the source URL can
 * point at that moment. It's read a little after the start, so the time since then is taken off.
 * Pages without a video, or ones the script can't reach, just get no time.
 */
async function recordVideoTime(startedAt: number): Promise<void> {
  let videoTime: VideoTime | null = null;
  const target = await getTargetTab();
  try {
    if (target) {
      const [injection] = await chrome.scripting.executeScript({
        target: { tabId: target.id },
        func: () => {
          const videos = [...document.querySelectorAll('video')].filter((v) => v.duration > 0);
          const video = videos.find((v) => !v.paused) ?? videos[0];
          return video
            ? { currentTime: video.currentTime, rate: video.playbackRate, paused: video.paused, readAt: Date.now(), url: location.href }
            : null;
        },
      });
      const v = injection?.result as { currentTime: number; rate: number; paused: boolean; readAt: number; url: string } | null | undefined;
      if (v) {
        const drift = v.paused ? 0 : ((v.readAt - startedAt) / 1000) * v.rate;
        // The page's own URL: YouTube changes videos without a page load, so the tab URL saved at the icon click can be stale.
        videoTime = { seconds: Math.max(0, v.currentTime - drift), url: v.url };
      }
    }
  } catch {
    // No access to the page (it navigated, or it's a chrome:// page): no video time.
  }
  await chrome.storage.session.set({ [STATE_KEYS.videoTime]: videoTime });
}

/** Extracts on the first icon click for a page, so a later click doesn't undo the user's trimming. */
async function extractIfNew(target: TargetTab): Promise<void> {
  const stored = await chrome.storage.session.get(STATE_KEYS.article);
  const article = stored[STATE_KEYS.article] as ArticleState | undefined;
  if (article?.status === 'ok' && article.tabId === target.id && article.url === target.url) return;
  await extractArticleText(target.id);
}

/** Step 0.1: reads the article text from the page and replaces the side panel's text. */
async function extractArticleText(tabId: number): Promise<void> {
  let state: ArticleState;
  try {
    const [injection] = await chrome.scripting.executeScript({ target: { tabId }, func: extractArticle });
    const article = injection?.result as ExtractedArticle | undefined;
    if (!article) throw new Error('The page returned no text.');
    state = { status: 'ok', tabId, extractedAt: Date.now(), ...article };
  } catch (err) {
    let message = err instanceof Error ? err.message : String(err);
    if (/permission|activeTab|Cannot access/i.test(message)) {
      message = 'Click the LComp toolbar icon on the page again, then retry. ' + message;
    }
    state = { status: 'error', tabId, extractedAt: Date.now(), message };
  }
  await chrome.storage.session.set({
    [STATE_KEYS.article]: state,
    ...(state.status === 'ok' ? { [STATE_KEYS.articleText]: state.paragraphs.join('\n\n') } : {}),
  });
}

async function getTargetTab(): Promise<TargetTab | undefined> {
  const stored = await chrome.storage.session.get(STATE_KEYS.targetTab);
  return stored[STATE_KEYS.targetTab] as TargetTab | undefined;
}

async function discardRecording(): Promise<void> {
  await sendToOffscreen({ target: 'offscreen', type: 'discard' });
  await closeOffscreen();
  await setState({ status: 'idle' });
}

let creatingOffscreen: Promise<void> | null = null;

async function hasOffscreen(): Promise<boolean> {
  const contexts = await chrome.runtime.getContexts({
    contextTypes: [chrome.runtime.ContextType.OFFSCREEN_DOCUMENT],
    documentUrls: [OFFSCREEN_URL],
  });
  return contexts.length > 0;
}

async function ensureOffscreen(): Promise<void> {
  if (await hasOffscreen()) return;
  creatingOffscreen ??= chrome.offscreen
    .createDocument({
      url: OFFSCREEN_URL,
      reasons: [chrome.offscreen.Reason.USER_MEDIA],
      justification: 'Record tab audio, and play it back so the tab stays audible while recording.',
    })
    .finally(() => {
      creatingOffscreen = null;
    });
  await creatingOffscreen;
}

async function closeOffscreen(): Promise<void> {
  if (await hasOffscreen()) await chrome.offscreen.closeDocument();
}

async function sendToOffscreen(message: OffscreenRequest): Promise<void> {
  if (message.type !== 'start' && !(await hasOffscreen())) return;
  await chrome.runtime.sendMessage(message);
}

async function getState(): Promise<CaptureState> {
  const stored = await chrome.storage.session.get(STATE_KEYS.capture);
  return (stored[STATE_KEYS.capture] as CaptureState | undefined) ?? { status: 'idle' };
}

function setState(state: CaptureState): Promise<void> {
  return chrome.storage.session.set({ [STATE_KEYS.capture]: state });
}
