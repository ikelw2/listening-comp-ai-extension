import { useMemo, useState } from 'react';
import type { IssueCode, NextCandidate } from '../shared/api';

function shuffle<T>(items: T[]): T[] {
  const a = [...items];
  for (let i = a.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [a[i], a[j]] = [a[j], a[i]];
  }
  return a;
}

/**
 * One candidate for review. It starts as a learner sees it, the stem and shuffled
 * answers, like the passage player. "Show answer and details" marks the correct answer
 * and shows everything else. The reviewer's choice is never saved.
 */
export function QuestionCard({
  next,
  pointType,
  issueCodes,
  busy,
  onAccept,
  onRegenerate,
}: {
  next: NextCandidate;
  /** The testable point's type; with the item's own type it decides which codes are soft here. */
  pointType?: string;
  issueCodes: IssueCode[];
  busy: boolean;
  onAccept: (notInAudio: boolean) => void;
  onRegenerate: (notInAudio: boolean) => void;
}) {
  const c = next.candidate;
  const [notInAudio, setNotInAudio] = useState(false);
  const [revealed, setRevealed] = useState(false);
  const [choice, setChoice] = useState<number | null>(null);

  // PLAN.md: answers are stored unshuffled and shuffled each time a question is shown.
  const options = useMemo(
    () => shuffle([{ text: c.correct, type: null as string | null }, ...c.distractors]),
    [c.id, c.correct, c.distractors],
  );

  const describe = (code: string) => issueCodes.find((i) => i.code === code);
  const isHard = (code: string) => {
    const reg = describe(code);
    const softFor = reg?.soft_for_question_types ?? [];
    return (
      reg?.tier === 'hard' &&
      !softFor.includes(c.question_type) &&
      !(pointType && softFor.includes(pointType)) &&
      !(reg.soft_at_levels ?? []).includes(c.item_level)
    );
  };

  return (
    <article className="card">
      <div className="player questions-section">
        {next.best_attempt && <span className="attempt-tag">best attempt</span>}
        <fieldset>
          <legend>{c.stem}</legend>
          {options.map((o, i) => {
            const id = `answer-${c.id}-${i}`;
            const correct = revealed && o.type === null;
            return (
              <div className="form-control" key={o.text}>
                <input
                  type="radio"
                  id={id}
                  name={`question-${c.id}`}
                  checked={choice === i}
                  disabled={revealed}
                  onChange={() => setChoice(i)}
                />
                <label htmlFor={id}>
                  <span className={correct ? 'correct-answer' : undefined}>{o.text}</span>
                  {revealed && (
                    <span className={correct ? 'tag correct' : 'tag'}>
                      {correct ? 'correct' : o.type!.replace(/_/g, ' ')}
                    </span>
                  )}
                </label>
              </div>
            );
          })}
        </fieldset>
        <div className="question-actions">
          <button type="button" className="answers-button" aria-pressed={revealed} onClick={() => setRevealed((v) => !v)}>
            {revealed ? 'Hide answer and details' : 'Show answer and details'}
          </button>
        </div>
      </div>

      {revealed && (
        <div className="details">
          {next.best_attempt && (
            <p className="banner warn">
              Nothing passed validation, so this is the best attempt. Check the warnings before accepting.
            </p>
          )}
          <div className="meta">
            {c.id} · point {c.point_id} · level {c.item_level} · {c.question_type.replace(/_/g, ' ')}
          </div>

          <div className="evidence">
            <span className="label">Evidence</span> <span lang="ru">{c.evidence_span}</span>
          </div>

          {c.issues.length > 0 && (
            <ul className="issues">
              {c.issues.map((i) => (
                <li key={i.code} className={isHard(i.code) ? 'hard' : 'soft'}>
                  <strong>{describe(i.code)?.user_text ?? i.code}</strong> {i.note}
                </li>
              ))}
            </ul>
          )}
          {c.issues.length === 0 && <p className="ok">No warnings.</p>}

          {c.distractors.some((d) => d.close_because) && (
            <ul className="reasons">
              {c.distractors.map((d) => (
                <li key={d.text}>
                  <strong>{d.text}</strong>
                  <span className="meta"> · {d.type.replace(/_/g, ' ')}</span>
                  <br />
                  <span className="meta">Close because:</span> {d.close_because}
                  <br />
                  <span className="meta">Wrong because:</span> {d.wrong_because}
                </li>
              ))}
            </ul>
          )}

          <p className="explanation">
            <span className="label">Learner explanation</span> {c.explanation_for_learner}
          </p>
        </div>
      )}

      <label className="check">
        <input type="checkbox" checked={notInAudio} onChange={(e) => setNotInAudio(e.target.checked)} />
        The answer relies on text that isn't in the audio
      </label>

      <div className="row">
        <button onClick={() => onAccept(notInAudio)} disabled={busy}>
          Accept
        </button>
        <button className="secondary" onClick={() => onRegenerate(notInAudio)} disabled={busy}>
          Regenerate
        </button>
      </div>
    </article>
  );
}
