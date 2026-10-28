import { LEVEL_INTERVAL_MS, RECORDING_MIME_TYPE } from '../shared/config';
import type { OffscreenEvent, OffscreenRequest, PanelEvent } from '../shared/messages';

// Only chrome.runtime is available in an offscreen document, so all state
// changes are reported to the service worker, which owns chrome.storage.

let stream: MediaStream | null = null;
let audioContext: AudioContext | null = null;
let recorder: MediaRecorder | null = null;
let stopTimer: ReturnType<typeof setTimeout> | undefined;
let levelTimer: ReturnType<typeof setInterval> | undefined;
let recordingUrl: string | null = null;

chrome.runtime.onMessage.addListener((message: OffscreenRequest) => {
  if (message?.target !== 'offscreen') return;
  switch (message.type) {
    case 'start':
      start(message.streamId, message.maxSeconds).catch((err: unknown) => {
        cleanup();
        report({ target: 'worker', type: 'offscreen-error', message: err instanceof Error ? err.message : String(err) });
      });
      break;
    case 'stop':
      stop();
      break;
    case 'discard':
      stop();
      revokeRecording();
      break;
  }
});

async function start(streamId: string, maxSeconds: number): Promise<void> {
  if (recorder) throw new Error('A recording is already in progress.');
  revokeRecording();

  if (!MediaRecorder.isTypeSupported(RECORDING_MIME_TYPE)) {
    throw new Error(`This browser cannot record ${RECORDING_MIME_TYPE}.`);
  }

  // Chrome's legacy constraint form for tab capture; not in the standard typings.
  const constraints = {
    audio: { mandatory: { chromeMediaSource: 'tab', chromeMediaSourceId: streamId } },
    video: false,
  } as unknown as MediaStreamConstraints;
  stream = await navigator.mediaDevices.getUserMedia(constraints);

  // Capturing a tab mutes it for the user. Route the captured audio back to the
  // speakers so it stays audible while recording (PLAN.md Step 0.3, required).
  audioContext = new AudioContext();
  const source = audioContext.createMediaStreamSource(stream);
  source.connect(audioContext.destination);
  await audioContext.resume();

  // Feed the side panel's sound meter.
  const analyser = audioContext.createAnalyser();
  analyser.fftSize = 2048;
  source.connect(analyser);
  const samples = new Float32Array(analyser.fftSize);
  levelTimer = setInterval(() => {
    analyser.getFloatTimeDomainData(samples);
    let sum = 0;
    let peak = 0;
    for (const v of samples) {
      sum += v * v;
      peak = Math.max(peak, Math.abs(v));
    }
    report({ target: 'panel', type: 'level', rms: Math.sqrt(sum / samples.length), peak });
  }, LEVEL_INTERVAL_MS);

  const chunks: Blob[] = [];
  const startedAt = Date.now();
  recorder = new MediaRecorder(stream, { mimeType: RECORDING_MIME_TYPE });
  recorder.ondataavailable = (e) => {
    if (e.data.size > 0) chunks.push(e.data);
  };
  recorder.onstop = () => {
    const blob = new Blob(chunks, { type: RECORDING_MIME_TYPE });
    cleanup();
    recordingUrl = URL.createObjectURL(blob);
    report({
      target: 'worker',
      type: 'offscreen-stopped',
      recording: { blobUrl: recordingUrl, mimeType: blob.type, size: blob.size, durationMs: Date.now() - startedAt },
    });
  };

  // The track ends if the tab is closed or the capture is revoked.
  stream.getAudioTracks()[0]?.addEventListener('ended', stop);

  recorder.start(1000);
  stopTimer = setTimeout(stop, maxSeconds * 1000);
  report({ target: 'worker', type: 'offscreen-started', startedAt });
}

function stop(): void {
  clearTimeout(stopTimer);
  if (recorder?.state === 'recording') recorder.stop(); // onstop does the cleanup
}

/** Releases the capture, which also unmutes the tab. */
function cleanup(): void {
  clearTimeout(stopTimer);
  clearInterval(levelTimer);
  stream?.getTracks().forEach((t) => t.stop());
  void audioContext?.close();
  stream = null;
  audioContext = null;
  recorder = null;
}

function revokeRecording(): void {
  if (recordingUrl) URL.revokeObjectURL(recordingUrl);
  recordingUrl = null;
}

function report(event: OffscreenEvent | PanelEvent): void {
  // Rejects when no page is listening (e.g. the side panel is closed); that's fine.
  chrome.runtime.sendMessage(event).catch(() => {});
}
