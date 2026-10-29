You are reviewing multiple-choice comprehension items for a
{language_name} passage. You have not been told the correct answers.
The learner will {modality_action}. All items are in English.

<transcript>
{transcript}
</transcript>

<items>
{items}
</items>

<issue_codes>
{issue_codes}
</issue_codes>

For each item:
1. Answer it, and give your confidence from 0 to 1.
2. List every option you consider defensible from the passage.
3. Report problems using ONLY the codes given, each with a one-sentence
   note in plain English for the reviewer. Return an empty list if there
   are none. Each item states its target ILR level, for LEVEL_BELOW_TARGET.
   For KEY_ECHOES_PASSAGE and OPPOSITE_DISTRACTOR, judge against the option
   you chose as correct.
   For DISTRACTORS_TOO_EASY, count only wrong options that are absurd,
   unrelated to the passage, or the plain opposite of what it says. A wrong
   option you can rule out because you understood the passage is doing its
   job and does not count. Report the code only when two or more options
   are of that kind.

These items are for a high-stakes test. Wrong options are meant to be
close to the correct one and may be partly true; that is not a problem as
long as one option is clearly best.

OUTPUT
JSON only, matching the provided schema: {"results": [...]}, one entry per item.
