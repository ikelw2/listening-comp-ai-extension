import { useEffect, useState } from 'react';
import { api, type PassageSummary } from '../shared/api';

const STATUS_TEXT: Record<PassageSummary['status'], string> = {
  translating: 'Translating…',
  failed: 'Translation failed',
  ready: 'Ready',
};

/** Every uploaded passage, newest first. */
export function PassageList() {
  const [rows, setRows] = useState<PassageSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api.listPassages().then(setRows, (e: Error) => setError(e.message));
  }, []);

  return (
    <main className="page">
      <h1>Passages</h1>
      {error && <p className="error">{error}</p>}
      {!rows && !error && <p className="label">Loading…</p>}
      {rows?.length === 0 && <p>No passages yet. Upload one from the side panel.</p>}
      {rows && rows.length > 0 && (
        <table className="passages">
          <thead>
            <tr>
              <th>Passage</th>
              <th>Status</th>
              <th>Level</th>
              <th>Questions</th>
              <th className="num">Cost</th>
              <th>Uploaded</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.passage_id}>
                <td>
                  <a href={`?id=${r.passage_id}`}>{r.title || '(no text)'}</a>
                  {r.source_url && <div className="meta">{new URL(r.source_url).hostname}</div>}
                </td>
                <td className={r.status === 'failed' ? 'error' : undefined}>{STATUS_TEXT[r.status]}</td>
                <td>{r.passage_level ?? '–'}</td>
                <td>
                  {r.questions}
                  {r.recommended_question_count > 0 && ` of ${r.recommended_question_count}`}
                </td>
                <td className="num">${r.cost_usd.toFixed(3)}</td>
                <td className="meta">{new Date(r.created).toLocaleString()}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </main>
  );
}
