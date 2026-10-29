import { useEffect, useRef, useState } from 'react';
import { api, type TextToolResult, type UsageRecord } from '../shared/api';
import { API_BASE_URL } from '../shared/config';
import { STATE_KEYS, type ArticleState, type CaptureState, type TargetTab, type VideoTime, type WorkerRequest } from '../shared/messages';
import { ConfirmUploadDialog } from './ConfirmUploadDialog';
import { CropEditor, type CropRange } from './CropEditor';
import { SoundMeter } from './SoundMeter';

type ToolState = { status: 'idle' } | { status: 'busy' | 'done' | 'error'; message: string };

/** A crop in milliseconds; null when the whole recording is used. */
type CropSpan = { startMs: number; endMs: number };

type UploadState =
  | { status: 'idle' }
  | { status: 'uploading' }
  | { status: 'done'; passageId: string }
  | { status: 'error'; message: string };

function sendToWorker(type: WorkerRequest['type']): void {
  void chrome.runtime.sendMessage({ target: 'worker', type } satisfies WorkerRequest);
}

function useSessionValue<T>(key: string, fallback: T): T {
  const [value, setValue] = useState<T>(fallback);
  useEffect(() => {
    void chrome.storage.session.get(key).then((s) => setValue((s[key] as T | undefined) ?? fallback));
    const onChanged = (changes: Record<string, chrome.storage.StorageChange>, area: string) => {
      if (area === 'session' && key in changes) setValue((changes[key].newValue as T | undefined) ?? fallback);
    };
    chrome.storage.onChanged.addListener(onChanged);
    return () => chrome.storage.onChanged.removeListener(onChanged);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);
  return value;
}

/**
 * The editable article text. It's saved to session storage so trimming survives
 * closing the panel, and replaced whenever the service worker extracts again.
 */
function useArticleText(): [string, (text: string) => void] {
  const [text, setText] = useState('');
  const seenExtraction = useRef<number | null>(null);

  useEffect(() => {
    void chrome.storage.session.get([STATE_KEYS.article, STATE_KEYS.articleText]).then((s) => {
      seenExtraction.current = (s[STATE_KEYS.article] as ArticleState | undefined)?.extractedAt ?? null;
      setText((s[STATE_KEYS.articleText] as string | undefined) ?? '');
    });
    const onChanged = (changes: Record<string, chrome.storage.StorageChange>, area: string) => {
      const article = changes[STATE_KEYS.article]?.newValue as ArticleState | undefined;
      if (area !== 'session' || !article || article.extractedAt === seenExtraction.current) return;
      seenExtraction.current = article.extractedAt;
      if (article.status === 'ok') {
        setText(article.paragraphs.join('\n\n'));
        void chrome.storage.session.set({ [STATE_KEYS.textSource]: 'article', [STATE_KEYS.transcribedCrop]: null });
      }
    };
    chrome.storage.onChanged.addListener(onChanged);
    return () => chrome.storage.onChanged.removeListener(onChanged);
  }, []);

  function update(value: string) {
    setText(value);
    void chrome.storage.session.set({ [STATE_KEYS.articleText]: value });
  }

  return [text, update];
}

/** Opens the review page in a tab: one passage, or the list of all passages. */
function openReview(passageId?: string) {
  const url = chrome.runtime.getURL(passageId ? `review.html?id=${passageId}` : 'review.html');
  void chrome.tabs.create({ url });
}

/**
 * A YouTube link that opens at the given second (&t=83s), or null for other sites.
 * Any time already in the link is replaced.
 */
function youTubeAt(url: string | undefined, seconds: number): string | null {
  if (!url) return null;
  try {
    const u = new URL(url);
    const host = u.hostname.replace(/^(www|m|music)\./, '');
    if (host !== 'youtube.com' && host !== 'youtu.be') return null;
    u.searchParams.set('t', `${Math.floor(seconds)}s`);
    return u.toString();
  } catch {
    return null;
  }
}

function countParagraphs(text: string): number {
  return text.split(/\n\s*\n/).filter((p) => p.trim() !== '').length;
}

/**
 * Turns single line breaks into spaces (e.g. a pasted YouTube transcript, one
 * caption per line). Blank lines stay, since they separate paragraphs.
 */
function joinLineBreaks(text: string): string {
  return text
    .replace(/\r\n?/g, '\n')
    .split(/(\n[ \t]*(?:\n[ \t]*)+)/)
    .map((part, i) => (i % 2 === 1 ? part : part.replace(/[ \t]*\n[ \t]*/g, ' ').replace(/ {2,}/g, ' ')))
    .join('');
}

/**
 * The file's length from its metadata, in milliseconds; 1 when the browser can't tell
 * (MediaRecorder WebM files often report no duration). The API only logs it.
 */
function durationMs(file: File): Promise<number> {
  return new Promise((resolve) => {
    const url = URL.createObjectURL(file);
    const audio = new Audio();
    const done = (ms: number) => {
      URL.revokeObjectURL(url);
      resolve(ms);
    };
    audio.onloadedmetadata = () => done(Number.isFinite(audio.duration) ? Math.max(1, Math.round(audio.duration * 1000)) : 1);
    audio.onerror = () => done(1);
    audio.preload = 'metadata';
    audio.src = url;
  });
}

/** 75 → "1:15". */
function minutesSeconds(seconds: number): string {
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

function useElapsedSeconds(since: number | null): number {
  const [now, setNow] = useState(Date.now());
  useEffect(() => {
    if (since === null) return;
    const timer = setInterval(() => setNow(Date.now()), 250);
    return () => clearInterval(timer);
  }, [since]);
  return since === null ? 0 : Math.max(0, Math.floor((now - since) / 1000));
}

export function App() {
  const capture = useSessionValue<CaptureState>(STATE_KEYS.capture, { status: 'idle' });
  const target = useSessionValue<TargetTab | null>(STATE_KEYS.targetTab, null);
  const elapsed = useElapsedSeconds(capture.status === 'recording' ? capture.startedAt : null);
  const article = useSessionValue<ArticleState | null>(STATE_KEYS.article, null);
  const [text, setText] = useArticleText();
  const textRef = useRef<HTMLTextAreaElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  // Off by default: speaker labels need the diarizing model, which costs several times more.
  const [labelSpeakers, setLabelSpeakers] = useState(false);
  const textSource = useSessionValue<string>(STATE_KEYS.textSource, 'article');
  const pendingUsage = useSessionValue<UsageRecord[]>(STATE_KEYS.pendingUsage, []);
  const transcribedCrop = useSessionValue<CropSpan | null>(STATE_KEYS.transcribedCrop, null);
  // The text (and its source) before the last change; pressing Undo swaps it back in, so the
  // button then reads Redo and a paid-for transcript is never lost by one click.
  const [swap, setSwap] = useState<{ text: string; source: string; redo: boolean } | null>(null);
  const [tool, setTool] = useState<ToolState>({ status: 'idle' });
  const [upload, setUpload] = useState<UploadState>({ status: 'idle' });
  const [crop, setCrop] = useState<CropRange | null>(null);
  const [confirming, setConfirming] = useState(false);

  const videoTime = useSessionValue<VideoTime | null>(STATE_KEYS.videoTime, null);

  const busy = capture.status === 'starting' || capture.status === 'recording';
  // For a YouTube video, the link points at where the kept audio starts: the video's position
  // when recording began, plus the crop's start.
  const videoStartSeconds = videoTime && capture.status === 'recorded' ? videoTime.seconds + (crop?.startMs ?? 0) / 1000 : null;
  const timedUrl = videoStartSeconds === null ? null : youTubeAt(videoTime?.url ?? target?.url, videoStartSeconds);
  const sourceUrl = timedUrl ?? target?.url;
  const toolBusy = tool.status === 'busy';
  const cropSpan: CropSpan | null =
    capture.status !== 'recorded' ? null : crop ? { startMs: crop.startMs, endMs: crop.endMs } : null;
  const cropChanged =
    textSource.startsWith('transcribed:') &&
    capture.status === 'recorded' &&
    transcribedCrop !== null &&
    cropSpan !== null &&
    (Math.abs(cropSpan.startMs - transcribedCrop.startMs) > 50 || Math.abs(cropSpan.endMs - transcribedCrop.endMs) > 50);

  /** Puts new text in the box, keeping the old text (and its source) for Undo. */
  function replaceText(next: string, source: string) {
    setSwap({ text, source: textSource, redo: false });
    setText(next);
    void chrome.storage.session.set({ [STATE_KEYS.textSource]: source });
  }

  function swapBack() {
    if (!swap) return;
    setSwap({ text, source: textSource, redo: !swap.redo });
    setText(swap.text);
    void chrome.storage.session.set({ [STATE_KEYS.textSource]: swap.source });
  }

  /**
   * Runs a paid model call that replaces the text. The current text is copied to the clipboard
   * first, while the click still counts as a user gesture, so it can always be pasted back.
   */
  async function runTextTool(label: string, call: () => Promise<TextToolResult>, sourceOf: (r: TextToolResult) => string, extra?: Record<string, unknown>) {
    let copied = false;
    if (text.trim()) {
      try {
        await navigator.clipboard.writeText(text);
        copied = true;
      } catch {
        // Not fatal: Undo still has the old text.
      }
    }
    setTool({ status: 'busy', message: label });
    try {
      const result = await call();
      replaceText(result.text, sourceOf(result));
      await chrome.storage.session.set({ [STATE_KEYS.pendingUsage]: [...pendingUsage, result.usage, ...(result.extra_usage ?? [])], ...extra });
      setTool({
        status: 'done',
        message: `Done.${copied ? ' The previous text is on the clipboard.' : ''}`,
      });
    } catch (err) {
      setTool({ status: 'error', message: err instanceof Error ? err.message : String(err) });
    }
  }

  function transcribe() {
    if (capture.status !== 'recorded') return;
    const { recording } = capture;
    void runTextTool(
      'Transcribing the audio… this can take a minute.',
      async () => {
        const audio = await (await fetch(recording.blobUrl)).blob();
        const form = new FormData();
        form.append('audio', audio, 'capture.webm');
        form.append('language', 'ru');
        form.append('speakers', String(labelSpeakers));
        form.append('durationMs', String(Math.round(crop?.durationMs ?? recording.durationMs)));
        if (crop && (crop.startMs > 0 || crop.endMs < crop.durationMs)) {
          form.append('cropStartMs', String(Math.round(crop.startMs)));
          form.append('cropEndMs', String(Math.round(crop.endMs)));
        }
        return api.transcribe(form);
      },
      (r) => `transcribed:${r.usage.model}`,
      { [STATE_KEYS.transcribedCrop]: cropSpan },
    );
  }

  /**
   * Transcribes an MP3 or WebM picked from disk into the text box. The file is only used for the
   * transcript; the passage's audio is still the tab recording.
   */
  function transcribeFile(file: File) {
    void runTextTool(
      `Transcribing ${file.name}… this can take a minute.`,
      async () => {
        const form = new FormData();
        form.append('audio', file, file.name);
        form.append('language', 'ru');
        form.append('speakers', String(labelSpeakers));
        form.append('durationMs', String(await durationMs(file)));
        return api.transcribe(form);
      },
      (r) => `transcribed:${r.usage.model}`,
      // No crop applies to a file, so there's nothing to compare later crops against.
      { [STATE_KEYS.transcribedCrop]: null },
    );
  }

  function paragraphize() {
    void runTextTool('Splitting into paragraphs…', () => api.paragraphize(text, 'ru'), () => textSource);
  }

  async function uploadRecording() {
    if (capture.status !== 'recorded') return;
    const { recording } = capture;
    setUpload({ status: 'uploading' });
    try {
      // The blob: URL belongs to the offscreen document; same extension origin, so it can be fetched here.
      const audio = await (await fetch(recording.blobUrl)).blob();
      const form = new FormData();
      form.append('audio', audio, 'capture.webm');
      form.append('text', text);
      if (sourceUrl) form.append('sourceUrl', sourceUrl);
      // Prefer the decoded length; the recorder's wall-clock time is a little off.
      form.append('durationMs', String(crop?.durationMs ?? recording.durationMs));
      if (crop && (crop.startMs > 0 || crop.endMs < crop.durationMs)) {
        form.append('cropStartMs', String(crop.startMs));
        form.append('cropEndMs', String(crop.endMs));
      }
      form.append('language', 'ru');
      form.append('targetModality', 'listening');
      form.append('textSource', textSource);
      if (pendingUsage.length > 0) form.append('usage', JSON.stringify(pendingUsage));

      const res = await fetch(`${API_BASE_URL}/api/passages`, { method: 'POST', body: form });
      if (!res.ok) throw new Error(`${res.status} ${res.statusText}: ${await res.text()}`);
      const body = (await res.json()) as { passageId: string };
      setUpload({ status: 'done', passageId: body.passageId });
      // Those costs now belong to the passage.
      void chrome.storage.session.set({ [STATE_KEYS.pendingUsage]: [] });
      sendToWorker('discard-recording');
    } catch (err) {
      setUpload({ status: 'error', message: err instanceof Error ? err.message : String(err) });
    }
  }

  /** Joins lines in the selection, or in the whole text when nothing is selected. */
  function joinLines() {
    const el = textRef.current;
    const start = el?.selectionStart ?? 0;
    const end = el?.selectionEnd ?? 0;
    const next = end > start ? text.slice(0, start) + joinLineBreaks(text.slice(start, end)) + text.slice(end) : joinLineBreaks(text);
    if (next === text) return;
    replaceText(next, textSource);
  }

  function startRecording() {
    setUpload({ status: 'idle' });
    setCrop(null);
    sendToWorker('start-capture');
  }

  return (
    <main>
      <div className="row">
        <h1>LComp capture</h1>
        <button className="link push-right" onClick={() => openReview()}>
          All passages
        </button>
      </div>

      <section className="target">
        {target ? (
          <>
            <div className="label">Recording tab</div>
            <div className="tab-title" title={target.url}>
              {target.title || target.url || `Tab ${target.id}`}
            </div>
          </>
        ) : (
          <p>Click the LComp toolbar icon on the tab you want to record.</p>
        )}
      </section>

      <section className="controls">
        {busy ? (
          <>
            <button onClick={() => sendToWorker('stop-capture')} disabled={capture.status === 'starting'}>
              Stop
            </button>
            <span className="status recording">
              {capture.status === 'starting'
                ? 'Starting…'
                : `Recording ${minutesSeconds(elapsed)} / ${minutesSeconds(capture.maxSeconds)}`}
            </span>
          </>
        ) : (
          <button onClick={startRecording} disabled={!target}>
            {capture.status === 'recorded' ? 'Record again' : 'Start recording'}
          </button>
        )}
        <label
          className="speakers-option push-right"
          title="Start a new paragraph for each speaker and label it «[Спикер 1, ж]» (ж female, м male, from the voice). Applies to Transcribe audio and Transcribe file. Costs several times more than plain transcription."
        >
          <input type="checkbox" checked={labelSpeakers} onChange={(e) => setLabelSpeakers(e.target.checked)} />
          Label speakers
        </label>
        <button
          className="secondary"
          onClick={transcribe}
          disabled={capture.status !== 'recorded' || toolBusy}
          title="Write the transcript from the recording (only the cropped part) with a speech-to-text model, replacing the text below. The old text is copied to the clipboard first."
        >
          Transcribe audio
        </button>
      </section>

      {capture.status === 'recording' && <SoundMeter />}

      {capture.status === 'error' && <p className="error">{capture.message}</p>}

      {capture.status === 'recorded' && (
        <section className="recorded">
          <div className="label">Drag the red handles to crop · {(capture.recording.size / 1024).toFixed(0)} KB</div>
          <CropEditor blobUrl={capture.recording.blobUrl} onChange={setCrop} />
          {timedUrl && videoStartSeconds !== null && (
            <div className="meta">
              Source link starts at {minutesSeconds(Math.floor(videoStartSeconds))} in the video:{' '}
              <a href={timedUrl} target="_blank" rel="noreferrer">
                {timedUrl}
              </a>
            </div>
          )}
          <ConfirmUploadDialog
            open={confirming}
            text={text}
            audioMs={crop ? crop.endMs - crop.startMs : capture.recording.durationMs}
            onCancel={() => setConfirming(false)}
            onConfirm={() => {
              setConfirming(false);
              void uploadRecording();
            }}
          />

          <div className="row">
            <button onClick={() => setConfirming(true)} disabled={upload.status === 'uploading'}>
              {upload.status === 'uploading' ? 'Uploading…' : 'Upload audio and text'}
            </button>
            <button className="secondary" onClick={() => sendToWorker('discard-recording')}>
              Discard audio
            </button>
          </div>
        </section>
      )}

      {target && (
        <section className="article">
          <div className="row article-head">
            <label htmlFor="text">Article text</label>
            <span className="meta">
              {text.trim() ? `${countParagraphs(text)} paragraphs · ${text.length.toLocaleString()} chars` : ''}
            </span>
            <button
              className="link"
              onClick={() => {
                setSwap(null);
                sendToWorker('extract-article');
              }}
              title="Read the text from the page again, replacing your edits"
            >
              Re-extract
            </button>
          </div>
          {article?.status === 'error' && <p className="error">Couldn't read the article: {article.message}</p>}
          <textarea
            id="text"
            ref={textRef}
            rows={12}
            value={text}
            onChange={(e) => {
              setSwap(null);
              setText(e.target.value);
            }}
            placeholder="The article text appears here. Trim anything that isn't spoken; keep a blank line between paragraphs."
          />
          {cropChanged && (
            <p className="warning">The crop changed after transcribing, so the text may not match the audio. Transcribe again?</p>
          )}
          <div className="row wrap">
            <button
              className="secondary small"
              onClick={joinLines}
              disabled={!text.includes('\n')}
              title="Replace single line breaks with spaces (in the selection, if any). Blank lines between paragraphs stay."
            >
              Join YouTube transcript lines
            </button>
            <button
              className="secondary small"
              onClick={paragraphize}
              disabled={!text.trim() || toolBusy}
              title="Split the text into paragraphs with a model. Only blank lines are added; the words stay as they are. The old text is copied to the clipboard first."
            >
              Paragraphize
            </button>
            <button
              className="secondary small"
              onClick={() => fileRef.current?.click()}
              disabled={toolBusy}
              title="Pick an MP3 or WebM file and write its transcript with a speech-to-text model, replacing the text. The old text is copied to the clipboard first. The file isn't uploaded as the passage's audio."
            >
              Transcribe file…
            </button>
            <input
              ref={fileRef}
              type="file"
              accept=".mp3,.webm,audio/mpeg,audio/webm,video/webm"
              hidden
              onChange={(e) => {
                const file = e.target.files?.[0];
                e.target.value = ''; // so picking the same file again still fires
                if (file) transcribeFile(file);
              }}
            />
            {swap !== null && (
              <button className="link" onClick={swapBack}>
                {swap.redo ? 'Redo' : 'Undo'}
              </button>
            )}
            <button
              className="secondary small"
              onClick={() => replaceText('', 'article')}
              disabled={text === ''}
              title="Clear the text box (Undo brings it back)"
            >
              Discard text
            </button>
          </div>
          {tool.status !== 'idle' && (
            <p className={tool.status === 'error' ? 'error' : tool.status === 'busy' ? 'meta' : 'ok'}>{tool.message}</p>
          )}
          {textSource.startsWith('transcribed:') && (
            <div className="meta">Text transcribed from the audio by {textSource.slice('transcribed:'.length)}.</div>
          )}
        </section>
      )}

      {upload.status === 'done' && (
        <div className="uploaded">
          <p className="ok">
            Uploaded. Passage <code>{upload.passageId}</code>
          </p>
          <button onClick={() => openReview(upload.passageId)}>Review questions</button>
        </div>
      )}
      {upload.status === 'error' && <p className="error">Upload failed: {upload.message}</p>}
    </main>
  );
}
