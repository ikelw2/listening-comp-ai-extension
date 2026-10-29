import type { PointMaterial } from '../shared/api';

const HEIGHTS = [
  ['words', 'Words'],
  ['paraphrase', 'Paraphrase'],
  ['act', 'What the speaker is doing'],
  ['purpose', 'Purpose'],
] as const;

/**
 * What the analysis prepared for one testable point: its evidence, the sequence of events, the
 * abstraction ladder, and the close wrong answers the question writer starts from.
 */
export function PointMaterialView({ material }: { material: PointMaterial }) {
  const { evidence, events, ladder, near_misses } = material;
  return (
    <details className="material">
      <summary>
        Analysis
        <span className="meta">
          {' '}
          · {near_misses.length} near {near_misses.length === 1 ? 'miss' : 'misses'}
          {ladder && ` · ask at ${ladder.ask_at}`}
        </span>
      </summary>

      {events && events.length > 0 && (
        <>
          <div className="label">Events, in order</div>
          <ol>
            {events.map((e, i) => (
              <li key={i}>
                {e.event}
                {e.marker && <span className="meta"> · marker «{e.marker}»</span>}
                <br />
                <span className="span" lang="ru">
                  «{e.span}»
                </span>
              </li>
            ))}
          </ol>
        </>
      )}

      {!events && evidence && evidence.length > 1 && (
        <>
          <div className="label">Evidence</div>
          <ul>
            {evidence.map((span, i) => (
              <li key={i} className="span" lang="ru">
                «{span}»
              </li>
            ))}
          </ul>
        </>
      )}

      {ladder && (
        <>
          <div className="label">From the words to their purpose</div>
          <dl className="ladder">
            {HEIGHTS.filter(([key]) => ladder[key]).map(([key, label]) => (
              <div key={key} className={ladder.ask_at === key ? 'ask' : undefined}>
                <dt>
                  {label}
                  {ladder.ask_at === key && ' (ask here)'}
                </dt>
                <dd lang={key === 'words' ? 'ru' : undefined}>{ladder[key]}</dd>
              </div>
            ))}
          </dl>
        </>
      )}

      {near_misses.length > 0 && (
        <>
          <div className="label">Near misses (material for wrong answers)</div>
          <ul className="near-misses">
            {near_misses.map((n, i) => (
              <li key={i}>
                {n.text}
                <br />
                <span className="meta">Close because:</span> {n.close_because}
                <br />
                <span className="meta">Wrong because:</span> {n.wrong_because}
              </li>
            ))}
          </ul>
        </>
      )}
    </details>
  );
}
