import { useEffect, useState } from 'react';
import type { PanelEvent } from '../shared/messages';

const FLOOR_DB = -60;
/** Below this peak the input counts as silence (about -60 dBFS). */
const SILENCE_PEAK = 0.001;
const SILENCE_WARNING_MS = 3000;

function toPercent(amplitude: number): number {
  const db = amplitude > 0 ? 20 * Math.log10(amplitude) : FLOOR_DB;
  return Math.min(100, Math.max(0, ((db - FLOOR_DB) / -FLOOR_DB) * 100));
}

/** Live input level of the tab being recorded, fed by the offscreen document. */
export function SoundMeter() {
  const [level, setLevel] = useState({ rms: 0, peak: 0 });
  const [silentSince, setSilentSince] = useState<number | null>(Date.now());
  const [now, setNow] = useState(Date.now());

  useEffect(() => {
    const onMessage = (message: PanelEvent) => {
      if (message?.target !== 'panel' || message.type !== 'level') return;
      setLevel({ rms: message.rms, peak: message.peak });
      setNow(Date.now());
      setSilentSince((since) => (message.peak >= SILENCE_PEAK ? null : (since ?? Date.now())));
    };
    chrome.runtime.onMessage.addListener(onMessage);
    return () => chrome.runtime.onMessage.removeListener(onMessage);
  }, []);

  const silent = silentSince !== null && now - silentSince >= SILENCE_WARNING_MS;

  return (
    <div className="meter-wrap">
      <div className="meter" role="meter" aria-label="Input level" aria-valuemin={0} aria-valuemax={100} aria-valuenow={Math.round(toPercent(level.rms))}>
        <div className="meter-fill" style={{ width: `${toPercent(level.rms)}%` }} />
        <div className="meter-peak" style={{ left: `${toPercent(level.peak)}%` }} />
      </div>
      {silent && <p className="warning">No sound from the tab. Is the video playing and unmuted?</p>}
    </div>
  );
}
