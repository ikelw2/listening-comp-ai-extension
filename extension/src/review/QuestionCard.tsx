import { useMemo, useState } from 'react';
import type { IssueCode, NextCandidate } from '../shared/api';

const LETTERS = ['A', 'B', 'C', 'D'];

function shuffle<T>(items: T[]): T[] {
  const a = [...items];
  for (let i = a.length - 1; i > 0; i--) {
    const j = Math.floor(Math.random() * (i + 1));
    [a[i], a[j]] = [a[j], a[i]];
  }
  return a;
}

/** One candidate for review: options in a fresh random order, warnings, and Accept / Regenerate. */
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
  const [showExplanation, setShowExplanation] = useState(false);

  // PLAN.md: answers are stored unshuffled and shuffled each time a question is shown.
  const options = useMemo(
    () => shuffle([{ text: c.correct, type: null as string | null }, ...c.distractors]),
    [c.id, c.correct, c.distractors],
  );

  const describe = (code: string) => issueCodes.find((i) => i.code === code);
  const isHard = (code: string) => {
    const reg = describe(code);
    const softFor = reg?.soft_for_question_types ?? [];
    return reg?.tier === 'hard' && !softFor.includes(c.question_type) && !(pointType && softFor.includes(pointType));
  };

  return (
    <article className="card">
      {next.best_attempt && (
        <p className="banner warn">
          Nothing passed validation, so this is the best attempt. Check the warnings before accepting.
        </p>
      )}
      <div className="meta">
        {c.id} · point {c.point_id} · level {c.item_level} · {c.question_type.replace(/_/g, ' ')}
      </div>
      <h3 className="stem">{c.stem}</h3>
      <ol className="options">
        {options.map((o, i) => (
          <li key={o.text} className={o.type === null ? 'correct' : undefined}>
            <span className="letter">{LETTERS[i]}</span>
            <span className="text">{o.text}</span>
            <span className="tag">{o.type === null ? 'correct' : o.type.replace(/_/g, ' ')}</span>
          </li>
        ))}
      </ol>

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

      {showExplanation ? (
        <p className="explanation">{c.explanation_for_learner}</p>
      ) : (
        <button className="link" onClick={() => setShowExplanation(true)}>
          Show learner explanation
        </button>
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
