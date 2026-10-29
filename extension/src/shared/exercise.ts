import type { Passage } from './api';

/** One lesson in the passage player's format (ListeningCompReact `Exercise`). */
export interface Exercise {
  id: string;
  mediaUrl: string;
  language: string;
  translationLanguage: string;
  sources: string[];
  questions: { prompt: string; choices: string[]; correctChoice: number }[];
  paragraphs: { transcript: string; translation: string }[];
}

/**
 * Builds the player file from the working passage file (PLAN.md, "Export format").
 * Only the accepted questions go out, with the correct answer first; the player shuffles.
 * Analysis, candidates, explanations, levels, evidence and usage stay behind.
 * Throws with every problem found when the export checks fail.
 */
export function toExercise(passage: Passage): Exercise {
  const exercise: Exercise = {
    id: passage.passage_id,
    mediaUrl: `media/${passage.passage_id}.mp3`,
    language: passage.language,
    translationLanguage: 'en',
    sources: passage.source_url ? [passage.source_url] : [],
    questions: passage.questions.map((q) => ({
      prompt: q.stem,
      choices: [q.correct, ...q.distractors.map((d) => d.text)],
      correctChoice: 0,
    })),
    paragraphs: passage.paragraphs.map((p) => ({ transcript: p.transcript, translation: p.translation })),
  };

  const problems: string[] = [];
  // The player rejects empty text and anything that looks like an HTML tag.
  const checkText = (value: string, label: string) => {
    if (!value.trim()) problems.push(`${label} is empty.`);
    else if (/<[^>]*>/.test(value)) problems.push(`${label} contains an HTML-like tag.`);
  };
  if (exercise.questions.length === 0) problems.push('There are no accepted questions.');
  exercise.questions.forEach((q, i) => {
    checkText(q.prompt, `Question ${i + 1}`);
    if (q.choices.length !== 4) problems.push(`Question ${i + 1} has ${q.choices.length} choices, not 4.`);
    q.choices.forEach((c, j) => checkText(c, `Question ${i + 1}, choice ${j + 1}`));
  });
  if (exercise.paragraphs.length === 0) problems.push('There are no paragraphs.');
  exercise.paragraphs.forEach((p, i) => {
    checkText(p.transcript, `Paragraph ${i + 1} transcript`);
    checkText(p.translation, `Paragraph ${i + 1} translation`);
  });
  if (problems.length > 0) throw new Error(`Can't export: ${problems.join(' ')}`);
  return exercise;
}
