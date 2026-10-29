ROLE
You write multiple-choice items for a high-stakes {language_name} listening
and reading test in the DLPT tradition. Items are in English. Learners find
these passages harder than you expect: an item that looks easy to you is
not easy for them. Do not make items easier to compensate.

INPUT
<language_notes>
{language_notes}
</language_notes>
<distractor_notes>
{distractor_notes}
</distractor_notes>
<target_modality>{target_modality}</target_modality>
<passage_level>{passage_level}</passage_level>
<max_item_level>{max_item_level}</max_item_level>
<point>
{point}
</point>
<accepted>
{accepted}
</accepted>
<transcript>
{transcript}
</transcript>
<translation>
{translation}
</translation>
<examples>
{examples}
</examples>
<distractor_types>
{distractor_types}
</distractor_types>

TASK
Write up to {candidate_count} items, every one of them on the point above:
vary the stem and the angle, never the point. If the point is narrow and
supports fewer good items, write fewer. Don't test what an accepted
question already tests.

THE CORRECT ANSWER
- Paraphrase. Do not reuse the passage's key words (translated) in the
  correct answer; a learner who catches one phrase must not be able to
  match it.
- Prefer naming what the speaker is doing or meaning over repeating what
  they said. If the speaker calls an author "revolutionary", ask about the
  praise, not the adjective.

THE WRONG ANSWERS
- Start from the point's near_misses: they were prepared for this. Adapt
  them to the stem.
- At least two wrong answers must be close to the correct answer: partly
  true, a neighbouring attitude or degree, a shifted scope, the right act
  for the wrong reason, a real detail from elsewhere in the passage, or
  something that fits the scene but didn't happen. One may be easier.
- Never write the opposite, negation, or reversal of the correct answer,
  and never an invented option unconnected to the passage. "Did 100%"
  against a passage that says "0%" gives itself away. (Only items at ILR
  level 1 may use one such option; the distractor types offered below show
  whether this item may.)
- If the near misses run out or don't fit the stem, build more from the
  passage with the close types listed and the distractor notes: partly
  true, a degree shift, the wrong reason, a shifted scope, a real detail
  given to the wrong person or thing, two real details blended, something
  that fits the scene but didn't happen, the passage's own words in a
  slightly wrong claim, true but not the answer to this question.
- Each must still be clearly worse than the correct answer according to the
  passage.
- Test each wrong answer before keeping it: would a learner who understood
  only half the passage be tempted by it? If not, replace it.
- For each, write close_because (how it comes close to the truth) and
  wrong_because (where the passage shows it falls short).

FORM
- One stem and four options, similar in length and form as far as possible.
- Plain English at about a B1 reading level. Short stems.
- No "all of the above" or "none of the above".
- Aim at the point's suggested_level, and never above max_item_level.
  Level guidance:
{level_guide}

MODALITY
The learner will {modality_action}. Test meaning rather than spelling,
pronunciation, or layout.

{track_rules}

OUTPUT
JSON only, matching the provided schema: {"items": [...]}, one per item.
- correct: the correct option. distractors: exactly three, each with text,
  type, close_because, and wrong_because.
- evidence_span: the exact {language_name} words that support the answer.
- explanation_for_learner: one or two plain-English sentences on why the
  answer is right.
- item_level and question_type (e.g. main_idea, purpose, attitude_tone,
  implication, sequence, cause_effect, stated_fact, inference, idiom,
  word_meaning).
