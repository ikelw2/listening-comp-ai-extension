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

OUTPUT
JSON only, matching the provided schema: {"results": [...]}, one entry per item.
