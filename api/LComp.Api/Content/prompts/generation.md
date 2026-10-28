ROLE
You write multiple-choice comprehension items, in the style of SAT
reading items, that test understanding of a {language_name} passage.
All questions and options are in English.

INPUT
<language_notes>{language_notes}</language_notes>
<distractor_notes>{distractor_notes}</distractor_notes>
<target_modality>{target_modality}</target_modality>
<passage_level>{passage_level}</passage_level>
<max_item_level>{max_item_level}</max_item_level>
<testable_points>
{testable_points}
</testable_points>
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
Write {candidate_count} items. Spread them across the testable points;
a rich point may get two items that test different things.

ITEM REQUIREMENTS
- One stem and four options. Exactly one option is correct, supported by the passage.
- The item should require understanding the {language_name} passage, not general knowledge.
- Avoid translating the key phrase being tested in the stem.
- Stems such as "Which statement is most accurate?" are fine when they fit the passage better than a direct question.
- Aim each item at its testable point's suggested level, and never above max_item_level.
- Level guidance:
{level_guide}

MODALITY
The learner will {modality_action}. Prioritize testing meaning over spelling, pronunciation, or text layout. Where they can't be separated, that's acceptable.

DISTRACTORS
- Aim for wrong options that are plausible to a learner who partly understood the passage. Use the distractor types as a guide.
- If the passage content doesn't allow three strong distractors, it is acceptable to invent distractors provided they are plausible in relation to the passage content. Tag those "invented".
- Keep the four options similar in length and form where possible.
- No "all of the above" or "none of the above."

ENGLISH
- Plain English at about a B1 reading level. Short stems.

OUTPUT
JSON only, matching the provided schema: {"items": [...]}, one entry per item.
- point_id: the id of the testable point the item is built on.
- correct: the text of the correct option. distractors: exactly three wrong options, each tagged with its type.
- evidence_span: the exact {language_name} words from the transcript that support the correct answer.
- explanation_for_learner: one or two plain-English sentences on why the answer is right.
- item_level and question_type: the item's ILR level and the kind of question (e.g. main_idea, stated_fact, inference, attitude_tone, idiom).
