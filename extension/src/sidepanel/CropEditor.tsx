import { useEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';

export interface CropRange {
  startMs: number;
  endMs: number;
  /** Length of the whole recording, decoded from the audio itself. */
  durationMs: number;
}

const BUCKETS = 600;
const MIN_SELECTION_S = 0.5;
// Decode at a reduced rate: plenty for previewing speech, and a 5-minute
// recording takes about a quarter of the memory it would at 48 kHz.
const DECODE_SAMPLE_RATE = 24000;

interface Decoded {
  buffer: AudioBuffer;
  context: AudioContext;
  peaks: Float32Array;
}

function computePeaks(buffer: AudioBuffer): Float32Array {
  const peaks = new Float32Array(BUCKETS);
  const perBucket = Math.max(1, Math.floor(buffer.length / BUCKETS));
  for (let c = 0; c < buffer.numberOfChannels; c++) {
    const data = buffer.getChannelData(c);
    for (let b = 0; b < BUCKETS; b++) {
      let max = 0;
      const end = Math.min(data.length, (b + 1) * perBucket);
      for (let i = b * perBucket; i < end; i++) max = Math.max(max, Math.abs(data[i]));
      peaks[b] = Math.max(peaks[b], max);
    }
  }
  return peaks;
}

function formatTime(s: number): string {
  const m = Math.floor(s / 60);
  return `${m}:${(s - m * 60).toFixed(1).padStart(4, '0')}`;
}

/**
 * Waveform with draggable start/end handles. It only picks the range; the cut
 * itself happens on the server when the MP3 is written (PLAN.md Step 0.8).
 */
export function CropEditor({ blobUrl, onChange }: { blobUrl: string; onChange: (range: CropRange) => void }) {
  const [decoded, setDecoded] = useState<Decoded | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [start, setStart] = useState(0);
  const [end, setEnd] = useState(0);
  const [playhead, setPlayhead] = useState<number | null>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const dragging = useRef<'start' | 'end' | null>(null);
  const player = useRef<{ node: AudioBufferSourceNode; startedAt: number; from: number } | null>(null);

  const duration = decoded?.buffer.duration ?? 0;

  // Decode the recording once per blob.
  useEffect(() => {
    let cancelled = false;
    const context = new AudioContext({ sampleRate: DECODE_SAMPLE_RATE });
    setDecoded(null);
    setError(null);
    (async () => {
      const bytes = await (await fetch(blobUrl)).arrayBuffer();
      const buffer = await context.decodeAudioData(bytes);
      if (cancelled) return;
      setDecoded({ buffer, context, peaks: computePeaks(buffer) });
      setStart(0);
      setEnd(buffer.duration);
    })().catch((err: unknown) => {
      if (!cancelled) setError(err instanceof Error ? err.message : String(err));
    });
    return () => {
      cancelled = true;
      player.current?.node.stop();
      player.current = null;
      void context.close();
    };
  }, [blobUrl]);

  useEffect(() => {
    if (decoded) onChange({ startMs: Math.round(start * 1000), endMs: Math.round(end * 1000), durationMs: Math.round(duration * 1000) });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [decoded, start, end]);

  // Draw the waveform, the dimmed areas outside the selection, the handles, and the playhead.
  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas || !decoded) return;
    const dpr = window.devicePixelRatio || 1;
    const width = canvas.clientWidth;
    const height = canvas.clientHeight;
    canvas.width = width * dpr;
    canvas.height = height * dpr;
    const g = canvas.getContext('2d')!;
    g.scale(dpr, dpr);

    const style = getComputedStyle(canvas);
    const wave = style.getPropertyValue('--wave').trim() || '#0b6bcb';
    const dim = style.getPropertyValue('--wave-dim').trim() || 'rgba(128,128,128,0.35)';
    const handle = style.getPropertyValue('--handle').trim() || '#c62828';

    const x = (t: number) => (t / duration) * width;
    const mid = height / 2;
    const barWidth = width / BUCKETS;
    decoded.peaks.forEach((p, i) => {
      const t = ((i + 0.5) / BUCKETS) * duration;
      g.fillStyle = t >= start && t <= end ? wave : dim;
      const h = Math.max(1, p * (height - 4));
      g.fillRect(i * barWidth, mid - h / 2, Math.max(1, barWidth - 0.5), h);
    });

    g.fillStyle = 'rgba(128,128,128,0.18)';
    g.fillRect(0, 0, x(start), height);
    g.fillRect(x(end), 0, width - x(end), height);

    g.fillStyle = handle;
    for (const t of [start, end]) {
      g.fillRect(x(t) - 1, 0, 2, height);
      g.fillRect(x(t) - 5, 0, 10, 8);
    }

    if (playhead !== null) {
      g.fillStyle = style.getPropertyValue('--fg').trim() || '#000';
      g.fillRect(x(playhead) - 0.5, 0, 1, height);
    }
  }, [decoded, duration, start, end, playhead]);

  // Animate the playhead while previewing.
  useEffect(() => {
    if (playhead === null || !decoded) return;
    const id = requestAnimationFrame(() => {
      const p = player.current;
      if (p) setPlayhead(p.from + (decoded.context.currentTime - p.startedAt));
    });
    return () => cancelAnimationFrame(id);
  }, [playhead, decoded]);

  function timeAt(e: PointerEvent<HTMLCanvasElement>): number {
    const rect = e.currentTarget.getBoundingClientRect();
    return Math.min(duration, Math.max(0, ((e.clientX - rect.left) / rect.width) * duration));
  }

  function moveHandle(which: 'start' | 'end', t: number) {
    if (which === 'start') setStart(Math.min(t, end - MIN_SELECTION_S));
    else setEnd(Math.max(t, start + MIN_SELECTION_S));
  }

  function onPointerDown(e: PointerEvent<HTMLCanvasElement>) {
    const t = timeAt(e);
    dragging.current = Math.abs(t - start) <= Math.abs(t - end) ? 'start' : 'end';
    e.currentTarget.setPointerCapture(e.pointerId);
    moveHandle(dragging.current, t);
  }

  function onPointerMove(e: PointerEvent<HTMLCanvasElement>) {
    if (dragging.current) moveHandle(dragging.current, timeAt(e));
  }

  function stopPreview() {
    player.current?.node.stop();
  }

  function playPreview(from: number, to: number) {
    if (!decoded) return;
    stopPreview();
    const { context, buffer } = decoded;
    void context.resume();
    const node = context.createBufferSource();
    node.buffer = buffer;
    node.connect(context.destination);
    node.onended = () => {
      if (player.current?.node === node) {
        player.current = null;
        setPlayhead(null);
      }
    };
    node.start(0, from, Math.max(0, to - from));
    player.current = { node, startedAt: context.currentTime, from };
    setPlayhead(from);
  }

  if (error) return <p className="error">Couldn't read the recording for cropping: {error}</p>;
  if (!decoded) return <p className="label">Loading waveform…</p>;

  const playing = playhead !== null;
  const cropped = start > 0.05 || end < duration - 0.05;

  return (
    <div className="crop">
      <canvas
        ref={canvasRef}
        className="waveform"
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={() => (dragging.current = null)}
        onPointerCancel={() => (dragging.current = null)}
      />
      <div className="row wrap crop-times">
        <span className="nudge">
          <button className="secondary small" title="Move the start 1 second earlier" onClick={() => moveHandle('start', Math.max(0, start - 1))}>
            −1s
          </button>
          <TimeInput label="Start" value={start} onCommit={(t) => moveHandle('start', Math.max(0, t))} />
          <button className="secondary small" title="Move the start 1 second later" onClick={() => moveHandle('start', start + 1)}>
            +1s
          </button>
        </span>
        <span className="nudge">
          <button className="secondary small" title="Move the end 1 second earlier" onClick={() => moveHandle('end', end - 1)}>
            −1s
          </button>
          <TimeInput label="End" value={end} onCommit={(t) => moveHandle('end', Math.min(duration, t))} />
          <button className="secondary small" title="Move the end 1 second later" onClick={() => moveHandle('end', Math.min(duration, end + 1))}>
            +1s
          </button>
        </span>
        <span className="meta">
          {formatTime(end - start)} of {formatTime(duration)}
        </span>
      </div>
      <div className="row">
        {playing ? (
          <button className="secondary" onClick={stopPreview}>
            Stop preview
          </button>
        ) : (
          <>
            <button className="secondary" onClick={() => playPreview(start, end)}>
              Play selection
            </button>
            <button className="secondary" onClick={() => playPreview(Math.max(start, end - 3), end)}>
              Play last 3s
            </button>
          </>
        )}
        {cropped && !playing && (
          <button
            className="link"
            onClick={() => {
              setStart(0);
              setEnd(duration);
            }}
          >
            Reset
          </button>
        )}
      </div>
    </div>
  );
}

/** Seconds field that applies on Enter or blur, so typing isn't reformatted mid-edit. */
function TimeInput({ label, value, onCommit }: { label: string; value: number; onCommit: (seconds: number) => void }) {
  const [draft, setDraft] = useState<string | null>(null);

  function commit() {
    const t = Number(draft);
    if (draft !== null && draft.trim() !== '' && Number.isFinite(t)) onCommit(t);
    setDraft(null);
  }

  return (
    <label>
      {label}
      <input
        type="number"
        min={0}
        step={0.1}
        value={draft ?? value.toFixed(1)}
        onChange={(e) => setDraft(e.target.value)}
        onBlur={commit}
        onKeyDown={(e: KeyboardEvent<HTMLInputElement>) => {
          if (e.key === 'Enter') commit();
        }}
      />
    </label>
  );
}
