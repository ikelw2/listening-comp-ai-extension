import { API_BASE_URL } from './config';

// Shapes returned by the LComp API. Stored data uses the snake_case names of the passage file.

export interface PassageSummary {
  passage_id: string;
  created: string;
  source_url: string | null;
  title: string;
  status: 'translating' | 'failed' | 'ready';
  paragraphs: number;
  passage_level: string | null;
  questions: number;
  recommended_question_count: number;
  cost_usd: number;
}

export type Track = 'general' | 'sequence' | 'specific';

export interface NearMiss {
  text: string;
  close_because: string;
  wrong_because: string;
}

export interface PointMaterial {
  evidence: string[] | null;
  events: { event: string; span: string; marker: string | null }[] | null;
  ladder: { words: string | null; paraphrase: string | null; act: string | null; purpose: string | null; ask_at: string } | null;
  near_misses: NearMiss[];
}

export interface TestablePoint {
  id: string;
  span: string;
  meaning: string;
  type: string;
  explicitness: string;
  suggested_level: string;
  translation_note: string | null;
  /** Null for analyses made before the three tracks; those count as specific. */
  track: Track | null;
  material: PointMaterial | null;
}

export interface PassageAnalysis {
  schema_version: string;
  language: string;
  passage_level: string;
  passage_level_reason: string;
  max_supportable_level: string;
  recommended_question_count: number;
  summary_en: string;
  testable_points: TestablePoint[];
  /** From the big-picture pass; missing on older analyses. */
  central_details?: string[] | null;
  side_details?: string[] | null;
}

export interface Distractor {
  text: string;
  type: string;
  /** How it comes close to the truth, and where the passage shows it falls short (newer items only). */
  close_because?: string | null;
  wrong_because?: string | null;
}

export interface ItemIssue {
  code: string;
  note: string;
}

export interface QuestionCandidate {
  id: string;
  batch: number;
  status: string;
  point_id: string;
  /** The testable point as it was when the item was written; null for older items. */
  point: TestablePoint | null;
  stem: string;
  correct: string;
  distractors: Distractor[];
  evidence_span: string;
  explanation_for_learner: string;
  item_level: string;
  question_type: string;
  issues: ItemIssue[];
  model: string;
}

export interface AcceptedQuestion {
  id: string;
  candidate_id: string;
  point_id: string;
  stem: string;
  correct: string;
  distractors: Distractor[];
  evidence_span: string;
  explanation_for_learner: string;
  item_level: string;
  question_type: string;
  accepted_warnings: string[];
}

export interface Passage {
  passage_id: string;
  language: string;
  target_modality: 'listening' | 'reading';
  source_url: string | null;
  paragraphs: { transcript: string; translation: string }[];
  analysis: PassageAnalysis | null;
  questions: AcceptedQuestion[];
  candidates: QuestionCandidate[];
  usage: { step: string; cost_usd: number | null }[];
}

export interface NextCandidate {
  candidate: QuestionCandidate;
  best_attempt: boolean;
  generation_rounds: number;
}

export interface IssueCode {
  code: string;
  tier: 'hard' | 'soft';
  source: string;
  user_text: string;
  soft_for_question_types: string[] | null;
  /** Item levels at which a hard code is only a warning (e.g. OPPOSITE_DISTRACTOR at ILR 1). */
  soft_at_levels?: string[] | null;
}

export interface UsageRecord {
  step: string;
  model: string;
  input_tokens: number;
  output_tokens: number;
  reasoning_tokens: number;
  cost_usd: number | null;
  at: string;
}

/** Result of the side panel's text tools: the new text and what it cost. */
export interface TextToolResult {
  text: string;
  usage: UsageRecord;
  /** Further calls, e.g. splitting a long speaker turn into paragraphs. */
  extra_usage: UsageRecord[];
}

/** An error the API explained (ProblemDetails), or a network failure. */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<{ status: number; body: T }> {
  let res: Response;
  try {
    // no-store: the passage file is served with a one-second Last-Modified, so a re-read right
    // after a change could otherwise come back from the browser cache.
    res = await fetch(`${API_BASE_URL}${path}`, { cache: 'no-store', ...init });
  } catch {
    throw new ApiError(`Can't reach the API at ${API_BASE_URL}. Is it running?`, 0);
  }
  const text = await res.text();
  const body = text ? JSON.parse(text) : null;
  if (!res.ok) {
    const problem = body as { title?: string; detail?: string } | null;
    throw new ApiError([problem?.title, problem?.detail].filter(Boolean).join(' ') || `${res.status} ${res.statusText}`, res.status);
  }
  return { status: res.status, body: body as T };
}

function post<T>(path: string, body?: unknown) {
  return request<T>(path, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body ?? {}),
  }).then((r) => r.body);
}

export const api = {
  listPassages: () => request<PassageSummary[]>('/api/passages').then((r) => r.body),

  /** The passage, or null while it's still being translated (202). */
  getPassage: async (id: string) => {
    const r = await request<Passage>(`/api/passages/${id}`);
    return r.status === 202 ? null : r.body;
  },

  issueCodes: () => request<{ codes: IssueCode[] }>('/api/issue-codes').then((r) => r.body.codes),

  analyze: (id: string, targetModality: string) =>
    post<PassageAnalysis>(`/api/passages/${id}/analysis`, { targetModality }),

  next: (id: string, pointIds: string[]) => post<NextCandidate>(`/api/passages/${id}/candidates/next`, { pointIds }),

  accept: (id: string, candidateId: string, notInAudio: boolean) =>
    post<AcceptedQuestion>(`/api/passages/${id}/candidates/${candidateId}/accept`, { notInAudio }),

  reject: (id: string, candidateId: string, notInAudio: boolean) =>
    post<QuestionCandidate>(`/api/passages/${id}/candidates/${candidateId}/reject`, { notInAudio }),

  /** Speech to text of the recording; the form holds audio, language, durationMs and the optional crop. */
  transcribe: (form: FormData) =>
    request<TextToolResult>('/api/transcriptions', { method: 'POST', body: form }).then((r) => r.body),

  paragraphize: (text: string, language: string) => post<TextToolResult>('/api/paragraphs', { text, language }),

  mp3Url: (id: string) => `${API_BASE_URL}/api/passages/${id}/mp3`,
};
