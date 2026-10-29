import { useEffect, useState } from 'react';
import { api, ApiError, type IssueCode, type NextCandidate, type Passage, type Track } from '../shared/api';
import { toExercise } from '../shared/exercise';
import { PointMaterialView } from './PointMaterialView';
import { QuestionCard } from './QuestionCard';
import { WaveformPlayer } from './WaveformPlayer';

const POLL_MS = 3000;

const TRACKS: { track: Track; label: string }[] = [
  { track: 'general', label: 'Big picture' },
  { track: 'sequence', label: 'Sequence and cause' },
  { track: 'specific', label: 'Specific' },
];

/** Step A, then Steps B and C one question at a time, for one passage. */
export function PassageReview({ id }: { id: string }) {
  const [passage, setPassage] = useState<Passage | null>(null);
  const [issueCodes, setIssueCodes] = useState<IssueCode[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [modality, setModality] = useState<'listening' | 'reading'>('listening');
  const [checked, setChecked] = useState<Set<string>>(new Set());
  const [current, setCurrent] = useState<NextCandidate | null>(null);
  const [showText, setShowText] = useState(false);
  const [showAnalysis, setShowAnalysis] = useState(false);
  const [exported, setExported] = useState<string | null>(null);

  // Load the passage, polling while it's still being translated.
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout>;
    const load = () =>
      api.getPassage(id).then(
        (p) => {
          if (!p) {
            timer = setTimeout(load, POLL_MS);
            return;
          }
          setPassage(p);
          setModality(p.target_modality);
          setChecked(new Set(p.analysis?.testable_points.map((t) => t.id)));
          // Pick up a question left on screen last time.
          const shown = p.candidates.filter((c) => c.status === 'shown').pop();
          if (shown) setCurrent({ candidate: shown, best_attempt: false, generation_rounds: 0 });
        },
        (e: ApiError) => setError(e.message),
      );
    void load();
    api.issueCodes().then(setIssueCodes, () => {});
    return () => clearTimeout(timer);
  }, [id]);

  async function run(label: string, action: () => Promise<void>) {
    setBusy(label);
    setError(null);
    try {
      await action();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(null);
    }
  }

  const refresh = async () => setPassage(await api.getPassage(id));

  const analyze = () => {
    if (
      passage?.analysis &&
      !window.confirm(
        'Analyze again? This replaces the testable points with a new set. Questions already written keep a copy ' +
          "of their own point, but questions waiting in the queue won't be shown for the new points.",
      )
    )
      return;
    return run('Analyzing the passage…', async () => {
      const analysis = await api.analyze(id, modality);
      setChecked(new Set(analysis.testable_points.map((t) => t.id)));
      await refresh();
    });
  };

  const nextQuestion = () =>
    run('Writing and checking questions… this can take up to a minute.', async () => {
      setCurrent(await api.next(id, [...checked]));
    });

  const accept = (notInAudio: boolean) =>
    run('Saving…', async () => {
      await api.accept(id, current!.candidate.id, notInAudio);
      setCurrent(null);
      await refresh();
    });

  const regenerate = (notInAudio: boolean) =>
    run('Writing and checking questions… this can take up to a minute.', async () => {
      await api.reject(id, current!.candidate.id, notInAudio);
      setCurrent(await api.next(id, [...checked]));
    });

  if (error && !passage) return <Page><p className="error">{error}</p></Page>;
  if (!passage) return <Page><p className="label">Waiting for the translation… this page updates by itself.</p></Page>;

  // The player pairs a lesson with its audio by filename, so both are saved as {id}.*,
  // replacing an earlier export rather than becoming "{id} (1).json".
  const exportExercise = () =>
    run('Exporting…', async () => {
      const latest = (await api.getPassage(id)) ?? passage;
      const json = JSON.stringify(toExercise(latest), null, 2);
      const url = URL.createObjectURL(new Blob([json], { type: 'application/json' }));
      try {
        await chrome.downloads.download({ url, filename: `${id}.json`, conflictAction: 'overwrite' });
      } finally {
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
      }
      setExported(`Saved ${id}.json to your Downloads folder.`);
    });

  const downloadMp3 = () =>
    run('Downloading the MP3…', async () => {
      await chrome.downloads.download({ url: api.mp3Url(id), filename: `${id}.mp3`, conflictAction: 'overwrite' });
      setExported(`Saved ${id}.mp3 to your Downloads folder.`);
    });

  const analysis = passage.analysis;
  const cost = passage.usage.reduce((n, u) => n + (u.cost_usd ?? 0), 0);
  const title = passage.paragraphs[0]?.transcript ?? '(no text)';
  const togglePoint = (pointId: string) =>
    setChecked((s) => {
      const next = new Set(s);
      if (next.has(pointId)) next.delete(pointId);
      else next.add(pointId);
      return next;
    });

  return (
    <Page>
      <header className="passage-head">
        <h1 lang="ru">{title.length > 120 ? title.slice(0, 120) + '…' : title}</h1>
        <div className="meta">
          {passage.source_url && (
            <a href={passage.source_url} target="_blank" rel="noreferrer">
              {new URL(passage.source_url).hostname}
            </a>
          )}{' '}
          · {passage.paragraphs.length} paragraphs · spent ${cost.toFixed(3)}
        </div>
      </header>

      <section>
        <h2>Analysis</h2>
        <div className="row">
          <span className="label">The learner will</span>
          <label className="check">
            <input type="radio" checked={modality === 'listening'} onChange={() => setModality('listening')} /> listen
          </label>
          <label className="check">
            <input type="radio" checked={modality === 'reading'} onChange={() => setModality('reading')} /> read
          </label>
          <button className={analysis ? 'secondary small' : undefined} onClick={analyze} disabled={!!busy}>
            {analysis ? 'Analyze again' : 'Analyze passage'}
          </button>
        </div>

        {analysis && (
          <div className="row">
            <span>
              <strong>Level {analysis.passage_level}</strong> · {checked.size} of {analysis.testable_points.length}{' '}
              testable points checked
            </span>
            <button className="link" onClick={() => setShowAnalysis((v) => !v)}>
              {showAnalysis ? 'Hide analysis' : 'Show analysis'}
            </button>
          </div>
        )}

        {/* Collapsed by default: the summary and points give the answers away. */}
        {analysis && showAnalysis && (
          <>
            <p>
              Supports items up to {analysis.max_supportable_level}. Recommended: {analysis.recommended_question_count}{' '}
              {analysis.recommended_question_count === 1 ? 'question' : 'questions'}.{' '}
              <span className="meta">{analysis.passage_level_reason}</span>
            </p>
            <p>{analysis.summary_en}</p>

            {!!(analysis.central_details?.length || analysis.side_details?.length) && (
              <details className="material">
                <summary>Details the big-picture pass sorted</summary>
                {analysis.central_details && analysis.central_details.length > 0 && (
                  <>
                    <div className="label">Central (support the main point)</div>
                    <ul>
                      {analysis.central_details.map((d, i) => (
                        <li key={i}>{d}</li>
                      ))}
                    </ul>
                  </>
                )}
                {analysis.side_details && analysis.side_details.length > 0 && (
                  <>
                    <div className="label">Side (examples, anecdotes, asides)</div>
                    <ul>
                      {analysis.side_details.map((d, i) => (
                        <li key={i}>{d}</li>
                      ))}
                    </ul>
                  </>
                )}
              </details>
            )}
            {analysis.testable_points.every((t) => !t.track) && (
              <p className="banner warn">
                This analysis was made before the three tracks. Click Analyze again to get big-picture and sequence
                points and the prepared material.
              </p>
            )}

            <div className="row">
              <span className="label">
                Testable points ({checked.size} of {analysis.testable_points.length} checked)
              </span>
              <button className="link" onClick={() => setChecked(new Set(analysis.testable_points.map((t) => t.id)))}>
                All
              </button>
              <button className="link" onClick={() => setChecked(new Set())}>
                None
              </button>
            </div>
            {TRACKS.map(({ track, label }) => {
              const points = analysis.testable_points.filter((t) => (t.track ?? 'specific') === track);
              // A track with no points produces no questions, so it isn't shown.
              if (points.length === 0) return null;
              return (
                <div key={track} className="track">
                  <h3>
                    {label} <span className="meta">({points.filter((t) => checked.has(t.id)).length} of {points.length} checked)</span>
                  </h3>
                  <ul className="points">
                    {points.map((t) => (
                      <li key={t.id}>
                        <label className="check">
                          <input type="checkbox" checked={checked.has(t.id)} onChange={() => togglePoint(t.id)} />
                          <span>
                            <span className="meta">
                              {t.id} · level {t.suggested_level} · {t.type.replace(/_/g, ' ')} · {t.explicitness}
                            </span>
                            <br />
                            {t.meaning}
                            <br />
                            <span className="span" lang="ru">
                              «{t.span}»
                            </span>
                            {t.translation_note && <span className="meta"> Translation note: {t.translation_note}</span>}
                          </span>
                        </label>
                        {t.material && <PointMaterialView material={t.material} />}
                      </li>
                    ))}
                  </ul>
                </div>
              );
            })}
          </>
        )}
      </section>

      <section>
        <h2>Listen</h2>
        <div className="player media-section">
          <WaveformPlayer src={api.mp3Url(id)} />
        </div>
        <button className="link" onClick={() => setShowText((v) => !v)}>
          {showText ? 'Hide' : 'Show'} transcript and translation
        </button>
        {showText && (
          <div className="paragraphs">
            {passage.paragraphs.map((p, i) => (
              <div key={i} className="pair">
                <p lang="ru">{p.transcript}</p>
                <p>{p.translation}</p>
              </div>
            ))}
          </div>
        )}
      </section>

      {analysis && (
        <section>
          <h2>Review</h2>
          {!current && (
            <button onClick={nextQuestion} disabled={!!busy || checked.size === 0}>
              Get a question
            </button>
          )}
          {current && (
            <QuestionCard
              key={current.candidate.id}
              next={current}
              pointType={
                (current.candidate.point ?? analysis.testable_points.find((t) => t.id === current.candidate.point_id))
                  ?.type
              }
              issueCodes={issueCodes}
              busy={!!busy}
              onAccept={accept}
              onRegenerate={regenerate}
            />
          )}
        </section>
      )}

      {busy && <p className="busy">{busy}</p>}
      {error && <p className="error">{error}</p>}

      {passage.questions.length > 0 && (
        <section>
          <h2>
            Accepted questions ({passage.questions.length}
            {analysis && ` of ${analysis.recommended_question_count} recommended`})
          </h2>
          <ol className="accepted">
            {passage.questions.map((q) => (
              <li key={q.id}>
                {q.stem}
                <div className="meta">
                  ✓ {q.correct} · level {q.item_level}
                  {q.accepted_warnings.length > 0 && ` · accepted with ${q.accepted_warnings.join(', ')}`}
                </div>
              </li>
            ))}
          </ol>
          <div className="row">
            <button onClick={exportExercise} disabled={!!busy}>
              Export to exercise JSON
            </button>
            <button className="secondary" onClick={downloadMp3} disabled={!!busy}>
              Download MP3
            </button>
          </div>
          {exported && <p className="ok">{exported}</p>}
        </section>
      )}
    </Page>
  );
}

function Page({ children }: { children: React.ReactNode }) {
  return (
    <main className="page">
      <a className="back" href="review.html">
        ← All passages
      </a>
      {children}
    </main>
  );
}
