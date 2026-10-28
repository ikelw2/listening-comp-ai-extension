import { useEffect, useState } from 'react';
import { API_BASE_URL } from '../shared/config';
import { STATE_KEYS, type CaptureState, type TargetTab, type WorkerRequest } from '../shared/messages';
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
  const [text, setText] = useState('');
  const [upload, setUpload] = useState<UploadState>({ status: 'idle' });
  const [crop, setCrop] = useState<CropRange | null>(null);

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

  function startRecording() {
    setUpload({ status: 'idle' });
    setCrop(null);
    sendToWorker('start-capture');
  }

  return (
    <main>
      <h1>LComp capture</h1>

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

          <label htmlFor="text">Article text</label>
          <textarea
            id="text"
            rows={10}
            value={text}
            onChange={(e) => setText(e.target.value)}
            placeholder="Paste the article text for now. Automatic extraction (Step 0.1) comes next."
          />

          <div className="row">
            <button onClick={uploadRecording} disabled={upload.status === 'uploading'}>
              {upload.status === 'uploading' ? 'Uploading…' : 'Upload'}
            </button>
            <button className="secondary" onClick={() => sendToWorker('discard-recording')}>
              Discard
            </button>
          </div>
        </section>
      )}

      {upload.status === 'done' && (
        <p className="ok">
          Uploaded. Passage <code>{upload.passageId}</code>
        </p>
      )}
      {upload.status === 'error' && <p className="error">Upload failed: {upload.message}</p>}
    </main>
  );
}
