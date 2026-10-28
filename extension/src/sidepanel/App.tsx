import { useEffect, useRef, useState } from 'react';
import { API_BASE_URL } from '../shared/config';
import { STATE_KEYS, type ArticleState, type CaptureState, type TargetTab, type WorkerRequest } from '../shared/messages';
import { ConfirmUploadDialog } from './ConfirmUploadDialog';
import { CropEditor, type CropRange } from './CropEditor';
import { SoundMeter } from './SoundMeter';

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
      if (article.status === 'ok') setText(article.paragraphs.join('\n\n'));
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
  const [undoText, setUndoText] = useState<string | null>(null);
  const [upload, setUpload] = useState<UploadState>({ status: 'idle' });
  const [crop, setCrop] = useState<CropRange | null>(null);
  const [confirming, setConfirming] = useState(false);

  const busy = capture.status === 'starting' || capture.status === 'recording';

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
      if (target?.url) form.append('sourceUrl', target.url);
      // Prefer the decoded length; the recorder's wall-clock time is a little off.
      form.append('durationMs', String(crop?.durationMs ?? recording.durationMs));
      if (crop && (crop.startMs > 0 || crop.endMs < crop.durationMs)) {
        form.append('cropStartMs', String(crop.startMs));
        form.append('cropEndMs', String(crop.endMs));
      }
      form.append('language', 'ru');
      form.append('targetModality', 'listening');

      const res = await fetch(`${API_BASE_URL}/api/passages`, { method: 'POST', body: form });
      if (!res.ok) throw new Error(`${res.status} ${res.statusText}: ${await res.text()}`);
      const body = (await res.json()) as { passageId: string };
      setUpload({ status: 'done', passageId: body.passageId });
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
    setUndoText(text);
    setText(next);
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
                : `Recording ${elapsed}s / ${capture.maxSeconds}s`}
            </span>
          </>
        ) : (
          <button onClick={startRecording} disabled={!target}>
            {capture.status === 'recorded' ? 'Record again' : 'Start recording'}
          </button>
        )}
      </section>

      {capture.status === 'recording' && <SoundMeter />}

      {capture.status === 'error' && <p className="error">{capture.message}</p>}

      {capture.status === 'recorded' && (
        <section className="recorded">
          <div className="label">Drag the red handles to crop · {(capture.recording.size / 1024).toFixed(0)} KB</div>
          <CropEditor blobUrl={capture.recording.blobUrl} onChange={setCrop} />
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
                setUndoText(null);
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
              setUndoText(null);
              setText(e.target.value);
            }}
            placeholder="The article text appears here. Trim anything that isn't spoken; keep a blank line between paragraphs."
          />
          <div className="row">
            <button
              className="secondary small"
              onClick={joinLines}
              disabled={!text.includes('\n')}
              title="Replace single line breaks with spaces (in the selection, if any). Blank lines between paragraphs stay."
            >
              Join YouTube transcript lines
            </button>
            {undoText !== null && (
              <button
                className="link"
                onClick={() => {
                  setText(undoText);
                  setUndoText(null);
                }}
              >
                Undo
              </button>
            )}
            <button
              className="secondary small"
              onClick={() => {
                setUndoText(text);
                setText('');
              }}
              disabled={text === ''}
              title="Clear the text box (Undo brings it back)"
            >
              Discard text
            </button>
          </div>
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
