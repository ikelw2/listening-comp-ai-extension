# Language Comprehension Test Generator — Working Plan

Oct 27, 2026 · Michael

## Purpose and scope

The tool uses an LLM to write English multiple-choice questions that test comprehension of one foreign-language passage, in the style of SAT reading items and DLPT-style leveling.

- **Input:** one passage: an article, or audio of 30 seconds to about 4 minutes, with its transcript and an English reference translation.
- **Output:** 1 to 3 questions per passage, each with one stem and four options, exactly one correct, in plain English.
- **Target modality:** the user picks listening (the default) or reading before generation. Questions are written for that modality, but can still be reused when studying in the other.
- **Languages:** Russian first. Everything language-specific lives in a language profile, so new languages need no prompt rewrites.
- **Difficulty:** ILR levels (1 to 3+) by default; the level scale can be swapped later.
- **Imperfect by design:** "pretty good" questions are the goal. The validator names weaknesses, and the user decides what to keep.
- **Explanations:** each item carries a short learner explanation as a by-product of generation. It is shown only on request, so it never slows down generating or reviewing.
- **Storage:** JSON files, so passages and questions are easy to share.
- **Learner view:** the transcript and translation are hidden behind a button, and available before or after answering.
- **Scope:** personal study first, with a possible paid product later.

## Pipeline

Four steps turn one passage into reviewed items, and the LLM handles only A to C. Your code does the shuffling, storage, and retry logic.

```mermaid
flowchart LR
    IN["Inputs<br/>article text + tab audio<br/>English translation"] --> A["A · Analysis<br/>levels, question count<br/>testable points"]
    A --> B["B · Generation<br/>up to 3 candidates<br/>in one call"]
    B --> C["C · Validation<br/>blind check +<br/>passage critique"]
    C --> HF{"Hard failure?"}
    HF -- yes --> NC["Next candidate<br/>pool empty: B reruns<br/>at most 2 more times"]
    NC --> B
    HF -- no --> R["Your review<br/>soft warnings shown<br/>Accept or Regenerate"]
    R -- Regenerate --> NC
    R -- Accept --> BANK["Item bank<br/>stored, then exported"]
```

Hard failures loop back silently through the candidate pool. Only items with soft warnings, or none, reach you, and Regenerate pulls the next candidate.

### App shape

The extension is the entire user interface. The ASP.NET Core API runs separately, on `localhost` for personal use and on Azure App Service later, and holds the Foundry key.

| Part | Where it runs | Does |
| --- | --- | --- |
| Content script | the news tab | reads the article text |
| Offscreen document | hidden extension page | records tab audio and keeps it audible |
| Service worker | extension background | starts capture, relays messages, calls the API |
| Review page | extension page, in a tab or side panel | testable-point checkboxes, review screen, export |
| Web API | localhost, then Azure | translation, Steps A to C, MP3 conversion, file storage |

**Review page (as built, basic):** `review.html` opens in a tab, from the side panel's **Review questions** (after an upload) or **All passages**. It lists every passage (status, level, questions accepted of recommended, cost). For one passage it shows the modality choice and **Analyze**, the analysis (level line always; summary and testable-point checkboxes behind **Show analysis**, since they give answers away), the audio player copied from the ListeningCompReact passage player (seek slider or waveform, pitch-preserving speeds 0.5x–2x), the transcript and translation behind a button, then one question at a time. Each question starts as a learner sees it, in the player's style: the stem and radio-button answers, shuffled on every showing. **Show answer and details** marks the correct answer and reveals the distractor types, evidence, soft and hard warnings in the registry's words, the learner explanation, the item's id, point, level and type, and the best-attempt banner (a small "best attempt" tag shows up front). The reviewer's chosen answer is not saved. A "not in the audio" checkbox and **Accept** / **Regenerate** are always available. Under the accepted questions, **Export to exercise JSON** saves `{id}.json` in the player format (built in the extension, `src/shared/exercise.ts`, with the export checks below) and **Download MP3** saves `{id}.mp3`, both to the Downloads folder with `chrome.downloads`, replacing an earlier export of the same passage. Accepted questions are listed with the warnings they were accepted with. API additions: `GET /api/passages`, `GET /api/issue-codes`, and `POST /api/passages/{id}/candidates/{candidateId}/accept` and `/reject`. 

**Saving files:** the review page downloads `{id}.json` and `{id}.mp3` with the `chrome.downloads` API (`downloads` permission). Downloads can go into a subfolder of the user's Downloads folder, such as `Lessons/`, but not to an arbitrary path. Picking any folder needs the File System Access API from the review page, which asks the user for permission each session.

**React in the extension:** the review page can be React, bundled with a tool such as Vite. Manifest V3 forbids remotely loaded scripts and `eval`, so everything ships inside the extension.

**Installing:** load the extension unpacked for personal use. Publish to the Chrome Web Store and Edge Add-ons later.

## Build order

Three phases, built on what already works: an ASP.NET Web API backend that calls Microsoft Foundry, and the React and JSON front end. The API key stays on the server, which also matters if this becomes a paid product.

1. **Phase 1: Working pipeline**
   - Add one Web API endpoint per step: capture upload from the extension with translation, then A, B, and C. Each one fills a prompt file, calls Foundry, and returns JSON.
   - Keep prompts, the level guide, the issue codes, and the Russian language profile as separate files.
   - Have the code log token usage from each API response; see Cost estimate.
   - Use the few sample questions you have as examples, and add more over time.
   - Done when: 3 Russian passages each produce questions you would keep.
2. **Phase 2: In the app**
   - Add a modality selector and testable-point checkboxes before generation.
   - Add a review screen with soft warnings, Accept, Regenerate, and an "answer not in audio" check.
   - Shuffle answer positions every time a question is displayed.
   - Save each accepted passage as a JSON bundle.
   - Add a learner quiz view with transcript, translation, and explanation buttons.
   - Done when: you can study a full passage end to end.
3. **Phase 3: Later** (see Later ideas, in priority order)

## Step 0: Capture (browser extension)

A small Manifest V3 extension for Chrome and Edge collects both inputs from the tab: the article text and the tab's audio. The article text serves as the transcript, and automated transcription is on the Later list. The order is: capture, upload, split into paragraphs, translate, then Step A. MP3 conversion runs in the background at the same time.

1. **Article text (content script).** Inject a script that reads the page text. `document.body.innerText` also picks up menus, footers, and comments, so prefer the page's `<article>` element when one exists, or a readability-style extractor. Keep the page's paragraph breaks, and show the text so the user can trim it before upload.
2. **Tab audio (`chrome.tabCapture` and an offscreen document).**
   - The service worker calls `chrome.tabCapture.getMediaStreamId()` when the user clicks the extension, since it needs that user gesture.
   - It passes the stream ID to an offscreen document, which opens the stream with `getUserMedia` (`chromeMediaSource: 'tab'`).
   - The offscreen document records with `MediaRecorder` as `audio/webm;codecs=opus`, and stops after 5 minutes or when the user stops it. While recording, the side panel shows a live sound meter and warns after 3 seconds of silence.
3. **Keep the audio audible (required).** Capturing a tab silences its audio for the user. The offscreen document must always connect the captured stream back to the speakers with an `AudioContext` (`createMediaStreamSource(stream).connect(ctx.destination)`), so the user keeps hearing it while recording.
4. **Crop (optional).** After stopping, the side panel shows a waveform with start and end handles and plays the selection. Only the range is chosen here; the recording itself is not cut in the browser.
   - **Nudge and video time.** −1s/+1s buttons beside the Start and End fields move each handle by a second. When recording starts, the service worker reads the page's `<video>` position (and the page URL, since YouTube changes videos without reloading). For YouTube links the uploaded source URL gets `t={video start + crop start}s`, so it opens where the kept audio begins; the panel shows the link. Pausing or seeking the video mid-recording makes the time approximate.
   - **Transcribe audio (optional).** A button at the right of the record row sends the recording, and the crop if any, to `POST /api/transcriptions`. The API cuts the crop with ffmpeg (mono 64 kbps MP3) and calls the speech-to-text deployment (`Foundry:TranscriptionModel`, `gpt-4o-transcribe`; `Foundry:TranscriptionEndpoint`/`TranscriptionApiKey` when it lives on another resource). The transcript, one block, replaces the text box. Azure serves speech-to-text only on the per-deployment path (`/openai/deployments/{name}/audio/transcriptions?api-version=…`), not `/openai/v1/`, so this call uses HttpClient instead of the SDK; the response reports audio tokens, priced like the chat calls (about $0.0064 per minute). Nothing is stored. If the crop changes afterwards, the panel warns that the text may no longer match.
   - **Speakers (optional).** With **Label speakers** ticked in the side panel (off by default), Transcribe audio and Transcribe file use the diarizing model (`Foundry:DiarizeModel`, `gpt-4o-transcribe-diarize`; same eastus2 resource and key), and the transcript starts a new paragraph at each change of speaker and labels every paragraph «[Спикер N, ж/м]», numbered by first appearance. Very short turns between two turns of the same speaker (usually background speech) are folded in, words kept. The voice is judged from each speaker's median pitch in code (under 150 Hz м, over 170 Hz ж, between: no letter), falling back to Russian first-person past-tense endings (я сказала / я сказал). Turns over 130 words are split with Paragraphize and keep their label. Translation renders the label as [Speaker N, f/m]. Unticked, they use `Foundry:TranscriptionModel` (`gpt-4o-transcribe`) for plain text. In tests the diarized output cost about 4–7¢ per minute against 0.6¢ for plain transcription, and mixed-language clips produced some garbled segments.
   - **Paragraphize (optional).** A button under the text box sends the text to `POST /api/paragraphs`. The mini model returns only the first words of each new paragraph; code finds them and inserts blank lines, so no word can change. Works on transcripts and on YouTube subtitles (no punctuation needed). About $0.002–0.004 for a 3-minute passage.
   - Both tools copy the text they replace to the clipboard first, and **Undo** swaps the old text back in, then reads **Redo**, so a paid transcript is never lost by one click. Their costs wait in the panel and go with the upload (`usage` form field), so the passage's `usage` list starts with them. The upload also sends `textSource`: `article` or `transcribed:{model}`, saved as the passage's `text_source`.
5. **Upload.** Send the text, the WebM, and the crop range (`cropStartMs`, `cropEndMs`) to the ASP.NET Core API as `multipart/form-data`. The server creates the passage GUID and saves the uncut `{id}.webm` plus `{id}.upload.json` with the text, source URL, and crop range.
6. **Split into paragraphs** on the blank lines in the uploaded text (the page's own paragraph breaks, as trimmed in the side panel). This gives the paragraph pairs the player expects.
7. **Translate per paragraph,** so transcript and translation stay aligned. One call to the Foundry mini model sends all paragraphs and must return exactly one translation each (checked in code, retried once). The result is saved as `{id}.json` in the storage format below, readable at `GET /api/passages/{id}`.
8. **Convert to MP3 in the background.** A hosted `BackgroundService` runs ffmpeg to write `{id}.mp3` (128 kbps CBR), keeping only the crop range when one was given. `GET /api/passages/{id}/mp3` returns the file, or 202 while it's still converting, so export can wait for it. A failed conversion writes `{id}.mp3.error.txt`; restarting the API retries every recording that has no MP3.
9. **Continue to Step A** with the paragraphs joined into one text.

**Manifest permissions:**

- `tabCapture`, `offscreen`, `activeTab`, and `scripting`
- `sidePanel` for the capture panel, and `storage` to keep recording state across service worker restarts
- `host_permissions` for your API's URL
- No CORS setup is needed for calls from the service worker or extension pages, because `host_permissions` covers them

**The article and the audio may not match.** News articles often differ from what's actually spoken, and a passage can include content that isn't in the audio. The `NOT_IN_AUDIO` check on the review screen covers this for now.

## Step A: Passage analysis

Step A runs once per passage. It returns the testable points, which the user sees as checkboxes before generating. Transcript subtleties, such as omitted filler words, are deliberately ignored here.

```text
ROLE
You are an expert foreign-language test developer trained in the ILR
proficiency scale and DLPT item-writing practice.

INPUT
<language>{language_name}</language>
<language_notes>{from the language profile}</language_notes>
<target_modality>{listening | reading}</target_modality>
<transcript>{source-language transcript}</transcript>
<translation>{English reference translation}</translation>

TASK
1. Rate the passage's overall ILR level and explain why in one sentence.
2. State the highest item level the passage can honestly support.
3. Recommend how many questions (1 to 3) it can support.
4. Write a two-sentence English summary of the passage.
5. List the testable points, sorted from lowest to highest level.
   A rich point may support more than one question.

RULES
- Work from the source-language text. Use the translation to verify.
- Do not invent content that is not in the passage.
- If the passage is simple, say so. Do not inflate levels.

OUTPUT
JSON only, matching schema_A below.
```

**schema_A (draft):**

```json
{
  "schema_version": "1.0",
  "language": "ru",
  "passage_level": "2+",
  "passage_level_reason": "",
  "max_supportable_level": "3",
  "recommended_question_count": 2,
  "summary_en": "",
  "testable_points": [
    {
      "id": "tp1",
      "span": "exact Russian text",
      "meaning": "what it conveys, in English",
      "type": "stated_fact | main_idea | inference | attitude_tone | idiom | cultural_reference | speaker_purpose",
      "explicitness": "stated | implied | idiomatic",
      "suggested_level": "2",
      "translation_note": null
    }
  ]
}
```

The user sees `passage_level`, `max_supportable_level`, and one checkbox per testable point, all checked by default. Unchecked points are not sent to Step B.

**As built:** `POST /api/passages/{id}/analysis` (optional body `{"targetModality": "reading"}`) fills `Content/prompts/analysis.md`, gets JSON back under a strict schema (schema_A without `schema_version` and `language`, which the code adds), saves it as the passage's `analysis`, and returns it. The code also renumbers points `tp1`… in level order, keeps the question count within 1 to 3, and logs any span not found word for word in the transcript. Running it again replaces the analysis. On a 4,000-character real capture it took 8 seconds and cost $0.008.

## Step B: Question generation

Step B writes up to 3 candidates in one call from the checked testable points. A rich point may get more than one candidate, here or on a later run. Regenerate shows the next candidate without a new call. The wording favors "pretty good" items over strict rules that cause hard failures.

```text
ROLE
You write multiple-choice comprehension items, in the style of SAT
reading items, that test understanding of a {language_name} passage.
All questions and options are in English.

INPUT
<language_notes>{from the language profile}</language_notes>
<target_modality>{listening | reading}</target_modality>
<passage_level>{level}</passage_level>
<target_item_level>{level}</target_item_level>
<testable_points>{checked points from Step A}</testable_points>
<transcript>{full transcript}</transcript>
<translation>{reference translation}</translation>
<examples>{2 or 3 approved items, if available}</examples>
<distractor_types>{list from the distractor guide}</distractor_types>

TASK
Write {candidate_count} items. Spread them across the testable points;
a rich point may get two items that test different things.

ITEM REQUIREMENTS
- One stem and four options. Exactly one option is correct, supported by the passage.
- The item should require understanding the {language_name} passage, not general knowledge.
- Avoid translating the key phrase being tested in the stem.
- Stems such as "Which statement is most accurate?" are fine when they fit the passage better than a direct question.
- Level guidance: {row from the level guide}

MODALITY
The learner will {listen to the audio | read the text}. Prioritize testing meaning over spelling, pronunciation, or text layout. Where they can't be separated, that's acceptable.

DISTRACTORS
- Aim for wrong options that are plausible to a learner who partly understood the passage. Use the distractor types as a guide.
- If the passage content doesn't allow three strong distractors, it is acceptable to invent distractors provided they are plausible in relation to the passage content.
- Keep the four options similar in length and form where possible.
- No "all of the above" or "none of the above."

ENGLISH
- Plain English at about a B1 reading level. Short stems.

OUTPUT
A JSON array of items, each:
{
  "point_id": "",
  "stem": "",
  "correct": "",
  "distractors": [{"text": "", "type": ""}, ...3],
  "evidence_span": "",
  "explanation_for_learner": "",
  "item_level": "",
  "question_type": ""
}
```

`explanation_for_learner` costs only a few dozen output tokens per item. It is stored with the item and shown only when someone asks for it.

**As built:** `POST /api/passages/{id}/candidates` (optional body `{"pointIds": ["tp1", "tp5"], "count": 3}`; default all points, 3 items) fills `Content/prompts/generation.md` with the checked points, the level-guide rows for their levels, `Content/distractor_types.json`, the language's distractor notes, and the first 3 items of `Content/examples/ru.json` (taken from your approved sample lessons). Each item aims at its point's suggested level, capped at the passage's `max_supportable_level`, instead of one target level per call. The model answers under a strict schema (distractor types and levels are enums). Code then checks for `MALFORMED` (exactly 3 distractors, no empty or duplicate options, no "all/none of the above", a known `point_id`); failures are kept with status `failed`. New items join the passage's `candidates` list as batch N, ids `c1`, `c2`, …. On the test passages a call took 5 to 6 seconds and cost under $0.007.

## Step C: Validation

Step C makes two calls per batch of candidates, and never shows the validator the answer key. Your code compares the validator's choices with the keys.

**C1: Blind check.** Send each candidate with no passage, using a cheap model, one call per item (in parallel). Any item the model answers correctly with high confidence (0.8 or more, `Foundry:BlindFailConfidence`) fails as `ANSWERABLE_WITHOUT_PASSAGE`. Batched, the items leaked the passage to each other: all 8 test items failed batched, 2 of 8 one by one.

**C2: Passage check and critique.** Send all candidates in one call, with the transcript but no translation. The model answers each item, then reports issues using only the codes from the registry.

```text
You are reviewing multiple-choice comprehension items for a
{language_name} passage. You have not been told the correct answers.

<transcript>{transcript}</transcript>
<items>{each item's id, stem, and options A to D}</items>
<issue_codes>{validator codes from issue_codes.json, with descriptions}</issue_codes>

For each item:
1. Answer it, and give your confidence from 0 to 1.
2. List every option you consider defensible.
3. Report problems using ONLY the codes given, each with a one-sentence note in plain English for the reviewer. Return an empty list if there are none.

OUTPUT
JSON array: [{"item_id": "", "answer": "", "confidence": 0,
  "defensible": [], "issues": [{"code": "", "note": ""}]}]
```

### Issue code registry

The codes live in one file, `issue_codes.json`, which the validator prompt and the review screen both read. Adding a code is a file edit. Every logged issue keeps its code, so you can later count which problems occur most and tune the prompts.

```json
{
  "registry_version": "1.0",
  "codes": [
    {
      "code": "WEAK_DISTRACTOR",
      "tier": "soft",
      "source": "validator",
      "description_for_ai": "A wrong option can be ruled out without understanding the passage.",
      "user_text": "A wrong answer is too easy to rule out.",
      "checkbox_label": "Make the wrong answers more convincing",
      "regen_hint": "Replace weak distractors with plausible misreadings of the passage.",
      "active": true
    }
  ]
}
```

`checkbox_label` and `regen_hint` wait for the later checkbox-feedback feature. `source: user` marks checks that only a person can make.

| Code | Tier | Source | What the user sees |
| --- | --- | --- | --- |
| `MULTIPLE_CORRECT` | Hard | Validator | More than one answer can be defended. |
| `ANSWERABLE_WITHOUT_PASSAGE` | Hard (soft for idiom items) | Validator (C1) | The question can be answered without the passage. |
| `UNSUPPORTED_ANSWER` | Hard | Code | The validator chose a different answer than the key. |
| `MALFORMED` | Hard | Code | The item is incomplete or broken. |
| `STEM_GIVES_AWAY_ANSWER` | Soft | Validator | The question translates the phrase being tested. |
| `OPTION_LENGTH_MISMATCH` | Soft | Validator | One option is much longer or shorter than the others. |
| `WEAK_DISTRACTOR` | Soft | Validator | A wrong answer is too easy to rule out. |
| `LEVEL_BELOW_TARGET` | Soft | Validator | The item is easier than the requested level. |
| `MINOR_DETAIL` | Soft | Validator | The item tests a side detail. |
| `COMPLEX_ENGLISH` | Soft | Validator | The English is harder than it needs to be. |
| `NOT_IN_AUDIO` | Soft | User | The answer relies on transcript text that isn't in the audio. |

**Handling:**

- **Hard failure:** your code drops the candidate and moves to the next one. When candidates run out, Step B runs again, at most 2 more times. After that, the best attempt is shown with its warnings.
- **Soft warnings:** the item goes to review with its notes. The user can tick `NOT_IN_AUDIO` after listening, then choose Accept or Regenerate.

**As built:**

- `POST /api/passages/{id}/candidates/validate` runs C1 and C2 on every `pending` candidate. Prompts are `Content/prompts/blind_check.md` and `critique.md`; codes come from `Content/issue_codes.json`. Options are shuffled into A to D, and the code turns the validators' letters into `UNSUPPORTED_ANSWER` (C2 chose another option) and `MULTIPLE_CORRECT` (more than one defensible). Each candidate becomes `ready` (no hard failure) or `failed`, with its `issues` and the validators' answers in `validation`.
- `POST /api/passages/{id}/candidates/next` is the retry logic: it validates what's pending, returns the oldest `ready` item and marks it `shown` (calling again is Regenerate), and when none is ready runs Step B and C again, at most 3 Step B calls per request. If still nothing passes, it returns the failed item with the fewest hard issues, flagged `best_attempt`.
- Step C costs about $0.004 for a batch of 3.

## Three-track redesign (draft for review, 2026-10-29)

**Status: built 2026-10-29.** As built, differing from the draft below:

- A1 (big picture) and A3 (Step A) run side by side, then A2 (sequence) and A3b (specific material) side by side; A2 still sees A1's points and A3b sees A3's.
- Word-meaning points from A3b are their own points (`w1`, `w2`…) in the Specific track. Point ids: `g` big picture, `s` sequence, `p` specific, `w` word meaning.
- A3b writes its near misses in English, as answer options; the first test run wrote them as Russian rewrites.
- The writer writes *up to* 3 items per point (fewer for a narrow point) and keeps every item on its point; the first test run drifted to other points.
- `DISTRACTORS_TOO_EASY` is reported by the critique as a code, counting only options that are absurd, unrelated, or the plain opposite. A first wording fired on every item.
- On the bbbd1845 test passage: analysis 5.3¢ and 42–154 s; one round of up to 3 items (write + check) about 1.4¢. Most failures were `ANSWERABLE_WITHOUT_PASSAGE`: the blind validator knows a lot about Montaigne. It replaces the single Step A → Step B path with three tracks, each with its own analysis and its own question writer, so that questions abstract away from the passage's words and wrong answers sit close to the right one.

### Why

Step A's testable points were good. The questions built on them were too easy:

- Correct answers echoed the passage, so a learner who caught one phrase could match it.
- Wrong answers were mostly opposites of the truth or "invented" ideas unconnected to the passage, so they gave themselves away.
- Step B had to invent the answer wording and all three wrong answers in one go, with no prepared material.

### Item-writing principles (the reviewer's rules)

These apply to every track. They are written for a high-stakes test in the DLPT tradition, not a practice app.

1. **Abstract, don't quote.** The correct answer paraphrases. Better still, it names what the speaker is *doing*: the speaker calls an author "revolutionary", so the item asks about his *praise*, not his adjective. A question about what was meant is harder and fairer than one about what was said.
2. **Close, not opposite.** Wrong answers sit near the right one: partly true, a neighbouring attitude, a shifted scope, the right act for the wrong reason, a real detail from elsewhere in the passage. At least two of the three must be close; one may be easier or a little out of place. A black-and-white opposite of the key ("did 100%" when the passage says "0%") is never used.
3. **Built from the passage.** Wrong answers reuse the passage's own content and situation. Invented ideas are a last resort, only when the passage has nothing to draw on.
4. **One clearly best answer.** Wrong answers may be partly true, but each must fall short of the key in a way the passage shows.
5. **Explain the closeness.** For each wrong answer the writer states how it comes close to the truth and where it parts from it.
6. **Parallel options.** Similar length and form, as far as possible.
7. **Expect learners to find it hard.** Models consistently underrate how hard a passage is for learners. Don't simplify options to compensate.

### What the reviewer's own items show

The 2022–2023 lessons in `samples/approved_sample_questions` (written by the reviewer) show the house style these rules describe. Patterns worth teaching the writer:

| Pattern | Example (passage → options, key marked *) |
|---|---|
| **Abstract label of what happened** | Woman drowning, rescued by a passer-by → "*An individual couldn't get to safety on their own*" instead of "a woman fell in the river". |
| **Scene-plausible alternatives** (all things that could happen in that situation, only one did) | Tigress wanders into a village → "It entered a home / People ran away / Shots were fired / *Property was damaged*". She broke into a *yard*, not a home: a near-miss. |
| **Near-identical wording** that tests precision | "Ukrainians *must take* standardized tests" vs. "Ukrainians *must pass* standardized tests". |
| **Neighbouring attitudes** | "How does the man feel? Proud / Humiliated / *Angry* / Hopeful". |
| **Purpose of a part within the whole** | "Why does the report mention both Austria and Bulgaria? … *To paint a similar picture of discontent*". |
| **Implication and prediction** | "What is most likely to happen afterwards?" with four sensible follow-ups; the passage points to one. |
| **Stance inference** | "Which statement would the man most likely agree with?" |
| **Word meaning** | "What is meant by the phrase ради забавы?" |
| **Scale** | "How many beavers' 'days are numbered'? Thousands / *About a hundred* / One family / None". |

Key issues found while reviewing (to fix before using these lessons as examples):

- `20241030.json` and `20241103.json`: every key is choice 0, and in 6 of the 8 questions that is wrong (e.g. Biden "bit children during a Halloween party", not "endorsed the wrong candidate"; guards must "assess the threat and call law enforcement", not "detain suspects"). These look like defaulted keys. Their style also differs from the reviewer's: long, literal options.
- `20230113.json` Q1: the key says "the prosecution does not plan to appeal", but the passage says the *lawyer of the victim's brother* won't appeal; the prosecution had asked for six months in prison.
- `20230113.json` Q2: "encourages responsible hunting" and "discourages irresponsible hunting" both have support (a drunk-hunting offence is being introduced), so it may have two defensible answers.
- `20230120.json` Q1: the passage names the pension reform as the cause of the strikes; the key "labor unions supported the activity" is a consequence-side detail. Worth a second look.
- `20230206.json` Q2: the passage says central exams could reduce *school entrance exams*; the key "decrease reliance upon standardized testing" is a stretch, since the central exams are themselves standardized.

Only the 2022–2023 lessons not listed above would be used as examples.

### Pipeline

Analysis runs in three passes, in this order, then the questions are written one at a time.

```
transcript + translation
   │
   ├─ A1  Big-picture analysis      → big-picture points (or none) + close wrong-answer material
   ├─ A2  Sequence analysis         → sequence points (or none) + material      (sees A1's points)
   └─ A3  Specific analysis         → specific points (Step A's prompt)         (sees A1 + A2's points)
        └─ A3b Specific material    → per point: abstraction ladder, close wrong-answer material,
                                      low-frequency words
   │
   checklist on the review page, grouped by track (a track with no points doesn't appear)
   │
   "Get a question":
     1. pick a track at random among tracks with checked points
        (equal odds, leaning toward tracks with no accepted question yet)
     2. pick a random checked point in that track
     3. B   the track's writer drafts candidates for that point, using its material
     4. C   blind check + critique (with the new checks below)
```

**Order (big picture → sequence → specific).** Mapping the whole passage first sets its boundaries: once the main point is known, details can be sorted into those that support it and side anecdotes. Later passes see earlier passes' points as context only.

**Overlap is allowed.** Tracks may find points that touch the same part of the passage; each still gets its own questions. The only thing skipped is what an **accepted** question already tests: the writer receives the passage's accepted questions and must not test the same thing again.

**No forced points.** A track that finds nothing returns an empty list, and that track simply produces no questions. Asking a model for a main-point question when the passage has no main point only invites invention.

**Step A stays as it is.** Its prompt is unchanged, and it lists all its points even where they overlap the other tracks. Its new companion, A3b, adds the abstraction and wrong-answer material that the Specific writer needs.

### Track A1: big picture

**Kinds of point:** main point; speaker's purpose; speaker's attitude or stance toward something; the function of a part within the whole ("why does the report mention…"); implication or likely next step; which view the speaker would agree with.

**Draft prompt (`analysis_general.md`):**

```
ROLE
You are an expert item developer for high-stakes foreign-language listening
and reading tests (DLPT tradition). You prepare material; you do not write
questions.

INPUT
<language>{language_name}</language>
<transcript>{transcript}</transcript>
<translation>{translation}</translation>

TASK
Find the passage's big-picture testable points, if it has any:
- main_point: the overall point or argument of the whole passage
- purpose: why the speaker says this (inform, warn, persuade, mock, defend...)
- attitude: the speaker's attitude or stance toward a person, idea, or event
- function: why a particular part is included (an example, a comparison, a quote)
- implication: what the passage implies or what is likely to happen next
- agreement: a view the speaker would clearly agree with
A short factual report may have only an implication, or nothing at all.
Return an empty list rather than stretch.

For each point:
1. statement: the point in plain English, at the level of what the speaker
   is doing or meaning, not what words they used.
2. evidence: 1 to 3 exact spans from the transcript that support it.
3. near_misses: 3 to 5 statements that are close to the point but not right.
   Build them from the passage: a neighbouring attitude (skeptical vs.
   cynical, concerned vs. alarmed), a side story mistaken for the whole, the
   purpose of one paragraph mistaken for the whole, a literal reading of irony
   or understatement, a claim pushed slightly too far. For each, say how it is
   close and how the passage shows it falls short.
Also list central_details (support the main point) and side_details
(examples, anecdotes), with spans, for the later passes.

RULES
- Work from the source-language text; use the translation to check.
- Never use the opposite of the point as a near miss.
- Do not invent content. If the passage doesn't support a kind, skip it.

OUTPUT
JSON only, matching the schema.
```

### Track A2: sequence and cause

**Kinds of point:** order of events; cause; effect; a chain (A led to B led to C); a condition (B happens only if A).

**Draft prompt (`analysis_sequence.md`):**

```
ROLE
(as A1)

INPUT
(as A1) plus
<already_covered>{general_points}</already_covered>  (context only)

TASK
Decide whether the passage contains a sequence of events or a cause-and-effect
link that a learner must follow: at least two events whose order or connection
the passage makes clear (time words, tense, "because", "after", "so",
"which led to"). If it doesn't, return an empty list.

For each sequence point:
1. events: the linked events in order, each with its exact span and any time
   or cause marker.
2. statement: what a learner must understand (what came first, what caused
   what, what followed from what), in plain English.
3. near_misses: 3 to 5 close misreadings built from the same events: two
   steps swapped, a real earlier event given as the cause, a correlation read
   as a cause, the effect attached to the wrong event, a step skipped. Say how
   each is close and where the passage contradicts it.

RULES
- Only links the passage states or clearly implies. Don't build a timeline
  out of unrelated facts.
- <already_covered> is context; overlapping it is fine.
- Never use a plain reversal of the whole chain as the only near miss.

OUTPUT
JSON only, matching the schema.
```

### Track A3: specific (Step A, plus material)

A3 is today's Step A prompt (`analysis.md`), unchanged.

**Draft prompt for A3b (`analysis_specific_material.md`):**

```
ROLE
(as A1)

INPUT
(as A1) plus
<points>{specific_points}</points>
<side_details>{side_details}</side_details>

TASK
For each point, prepare material for a question writer:
1. ladder: think about the point at up to four heights. Many points fit only
   two or three; leave a height null when it doesn't apply.
   - words: what was literally said (the span, translated)
   - paraphrase: the same content in other words, avoiding the span's
     key words
   - act: what the speaker is doing with those words (praising, blaming,
     warning, conceding, comparing, predicting...)
   - purpose: why, in the passage as a whole
   ask_at: the height a question should ask at. Prefer act or paraphrase;
   use words only for word-meaning questions.
2. near_misses: 3 to 5 close wrong statements built from the passage:
   partly true (right act, wrong reason or object), a degree shift (most vs.
   all, worried vs. alarmed), a real detail from elsewhere attached to the
   wrong thing, a blend of two real details, something that fits the scene
   but didn't happen, the passage's own keywords in a slightly wrong claim.
   For each: how it is close, and where the passage shows it is wrong.
Also list notable_words: low-frequency, informal, or unusual wording worth a
word-meaning question (for example «собрание пёстрых глав»), each with its
exact span, its meaning in context, and 3 near-miss meanings that are similar
but clearly different.

RULES
- Never an opposite of the point as a near miss.
- Prefer near misses that reuse the passage's people, places, numbers, and
  situation.

OUTPUT
JSON only, matching the schema.
```

### Step B: one writer per track

One shared prompt (`generation.md`, rewritten) with a track section inserted. The writer receives the transcript, the translation, the chosen point **with its material** (statement or ladder, evidence, near misses), and the examples for that track.

**Shared core (draft):**

```
ROLE
You write multiple-choice items for a high-stakes {language_name} listening
and reading test in the DLPT tradition. Items are in English. Learners find
these passages harder than you expect; do not make items easier to
compensate.

TASK
Write {candidate_count} items for the point below.

DON'T REPEAT
<accepted>{accepted_questions}</accepted>
Don't test what an accepted question already tests.

THE CORRECT ANSWER
- Paraphrase. Do not reuse the passage's key words (translated) in the
  correct answer.
- Prefer naming what the speaker is doing or meaning over repeating what they
  said: if the speaker calls someone "revolutionary", ask about the praise.

THE WRONG ANSWERS
- Start from the prepared near misses. Adapt them; don't invent new ideas
  unless the passage truly has nothing to draw on (tag those "invented").
- At least two wrong answers must be close: partly true, a neighbouring
  attitude or degree, a shifted scope, the right act for the wrong reason, or
  a real detail from elsewhere in the passage. One may be easier.
- Never write the opposite of the correct answer.
- Each must be clearly worse than the correct answer according to the
  passage. For each, state how it is close and where the passage shows it is
  wrong.

FORM
- One stem, four options, similar in length and form.
- Plain English, short stems. No "all/none of the above".

{track_rules}

OUTPUT
JSON matching the schema: for each distractor, text, type, close_because,
wrong_because.
```

**Track rules (inserted as `{track_rules}`):**

- **Big picture:** stems such as "What is the speaker's main point?", "Why does the report mention X?", "How does the speaker regard X?", "What is most likely to happen next?", "Which view would the speaker most likely share?". Options use abstract wording (to underline…, expresses cautious approval of…).
- **Sequence:** stems ask what came first, what led to what, or what followed. Wrong answers use the same events in a slightly wrong order or link, never a full reversal.
- **Specific:** ask at the ladder's `ask_at` height. For word-meaning questions, quote the {language_name} word or phrase in the stem; wrong meanings are similar but clearly different.

### Step C: new checks

| Code | Tier | Check |
|---|---|---|
| `KEY_ECHOES_PASSAGE` | soft | The critique judges whether the correct answer is a near word-for-word translation of the evidence span. |
| `DISTRACTORS_TOO_EASY` | soft | The critique rates each wrong answer *tempting*, *plausible*, or *obviously wrong*; two or more *obviously wrong* raises the warning on the review card. |
| `OPPOSITE_DISTRACTOR` | soft | The critique flags a wrong answer that simply negates or reverses the key. |
| `TOO_MANY_FAR` | soft | In code: two or more wrong answers tagged as far types (`opposite_stance`, `negation_flip`, `invented`). |

`MULTIPLE_CORRECT` stays hard; with closer wrong answers it matters more, and the critique already explains its verdict for the reviewer.

### Wrong-answer types

`distractor_types.json` gains a `proximity` field and new close types:

- **close:** `partial_truth`, `degree_shift`, `wrong_reason`, `scope_shift` (replacing `narrowing`/`overgeneralization`), `misattribution` (was `wrong_attribution`), `blended_detail`, `scene_alternative`, `anecdote_as_whole`, `true_but_irrelevant`, `topic_word_overlap`, `reported_vs_own_view`, `hypothetical_as_fact`, `literal_reading` (covering `literal_idiom`/`tone_misread`), `sequence_error`, `cause_effect_reversal`, `wrong_number_time`, `outside_knowledge`.
- **far:** `opposite_stance`, `negation_flip`, `invented`.

### Storage and review page

- The passage's `analysis` gains `tracks`: for each track, its points with their material. `TestablePoint` gains `track`.
- Point ids get a track prefix (`g1`, `s1`, `p1`) so they stay distinct across tracks.
- The review page groups the checklist by track; a track with no points is not shown.
- Candidates keep a copy of their point **and its material** (as today).
- The card's details show each wrong answer's "close because / wrong because".

### Cost

Estimated for a 3-minute passage (about 470 Russian words), using today's rates: gpt-5.4-mini at $0.75 / $4.50 per million tokens in / out, gpt-4o-transcribe at about $0.0064 per minute.

| Step | Calls | Today | New |
|---|---|---|---|
| Transcribe audio (optional) | 1 | 1.9¢ | 1.9¢ |
| Paragraphize (optional) | 1 | 0.3¢ | 0.3¢ |
| Translation | 1 | 0.1–0.3¢ | 0.1–0.3¢ |
| Analysis | 1 → 4 | 0.3–0.8¢ | **3–6¢** (A1 ≈ 1¢, A2 ≈ 0.5–1¢, A3 0.3–0.8¢, A3b ≈ 2¢) |
| One round of 3 candidates (Step B + C) | 1 + 4 | ≈ 1¢ | **1.5–2¢** (longer input with material; reasons per wrong answer) |
| One accepted question (1–3 rounds) | | 1–3¢ | **1.5–6¢** |

**Per passage with 3 accepted questions:** about 8–25¢ with transcription, typically around 12¢. Regenerating many times costs more; the bbbd1845 test passage, with 36 candidates, came to 14¢ on today's pipeline.

### Open points

- Re-key or drop the sample lessons listed under "Key issues" before rebuilding `examples/ru.json` by track.
- Prompt wording above is a first draft for the reviewer to edit.


## Level guide

Each row of this table is inserted into Step B's prompt as `{row from the level guide}`. Keep it in a separate file, so a CEFR or ACTFL version can replace it later. An item should rarely be rated above its passage.

| Level | What the item tests | Typical question types |
| --- | --- | --- |
| 1 / 1+ | Isolated, explicitly stated facts | Numbers, names, places, simple sequence |
| 2 | Explicit facts and the main idea of factual reporting | Main idea; who, what, when, where; stated cause and effect |
| 2+ | Inference from several stated details | Speaker's purpose; main point versus support; implied conclusion |
| 3 | Meaning that is implied rather than stated | Attitude, tone, irony, idioms, hedging, hypotheticals, cultural references |
| 3+ / 4 | Subtle intent and rhetorical strategy | Shifts in register; deliberately obscured intent; persuasive technique |

## Language profiles

All three prompts are written in English and stay the same for every language. Anything language-specific comes from one profile file per language, such as `languages/ru.json`. Adding a language means writing one profile and a few example items.

```json
{
  "code": "ru",
  "name": "Russian",
  "script": "Cyrillic",
  "chars_per_token": 3,
  "language_notes": ["Aspect: perfective = a completed result; imperfective = a process, attempt...", "..."],
  "listening_notes": ["Numerals are the classic listening trap: -надцать vs -десят...", "..."],
  "distractor_notes": ["Completed vs attempted (aspect): the key says he persuaded them; a near miss says he tried to.", "..."],
  "examples_file": "examples/ru.json"
}
```

As built (2026-10-29): each notes field is a list, sent as bullets.
- `language_notes` (19 notes on where meaning hides: aspect, case roles, hidden agents, negation, counterfactuals, свой/его, evidential and modal particles, connectors, irony and register, approximation, time words, metonymy) go to every analysis pass and the writer.
- `listening_notes` (reductions, merged prepositions, numerals, devoicing, intonation, voice-over) are added to them when the learner will listen.
- `distractor_notes` (16 Russian-specific near-miss patterns, including false friends) go to the writer and to the passes that build near misses (big picture, sequence, specific material).

- `language_notes` goes into Steps A and B, so the model knows where level-3 meaning tends to hide in that language.
- `chars_per_token` feeds the cost estimate shown before generation.
- The level guide and the issue codes stay language-neutral.

## Distractor guide

This starter list of 15 types is stored as `distractor_types.json` and sent to Step B as a menu, not a rulebook. Each distractor Step B writes is tagged with its type, so you can see which types produce good items. Language-specific traps go in the language profile.

| Type | The wrong option… | Suits levels |
| --- | --- | --- |
| `wrong_number_time` | changes a number, date, time, or quantity | 1 to 2 |
| `wrong_attribution` | gives a detail to the wrong person, place, or group | 1 to 2+ |
| `sequence_error` | puts events in the wrong order | 1+ to 2 |
| `true_but_irrelevant` | is true per the passage but doesn't answer the question | 2 to 3 |
| `narrowing` | covers only part of the main idea | 2 to 2+ |
| `overgeneralization` | turns a limited claim into an absolute one | 2 to 3 |
| `negation_flip` | misses or adds a negation | 2 to 3 |
| `cause_effect_reversal` | swaps cause and effect | 2 to 2+ |
| `outside_knowledge` | sounds right from general knowledge but isn't stated | 2 to 3 |
| `topic_word_overlap` | mentions words the learner will recognize, in a wrong claim | 1+ to 2+ |
| `hypothetical_as_fact` | treats a possibility or condition as something that happened | 2+ to 3 |
| `reported_vs_own_view` | confuses a view the speaker reports with the speaker's own | 2+ to 3 |
| `opposite_stance` | reverses the speaker's attitude or opinion | 2+ to 3+ |
| `literal_idiom` | takes an idiom or figure of speech literally | 3 to 3+ |
| `tone_misread` | takes irony, sarcasm, or politeness at face value | 3 to 3+ |

To grow the list, compare it against published item-writing guides, such as DLPT and AP language test specifications, and note which types your own accepted items use most.

## Storage format

Each passage is exactly one JSON file containing all of its questions, which matches what the passage player loads. That one file is also what people share.

```json
{
  "schema_version": "1.0",
  "passage_id": "3f2b8c1e-7a4d-4e9b-9c61-2d5f0a8e4b17",
  "language": "ru",
  "target_modality": "listening",
  "source_url": "",
  "audio_file": "3f2b8c1e-7a4d-4e9b-9c61-2d5f0a8e4b17.mp3",
  "paragraphs": [{ "transcript": "", "translation": "" }],
  "analysis": { "...": "schema_A output" },
  "candidates": [{ "id": "c1", "batch": 1, "status": "pending | failed", "point_id": "tp1", "point": { "...": "copy of the testable point" }, "...": "Step B item fields", "issues": [{ "code": "", "note": "" }], "model": "", "created": "" }],
  "usage": [{ "step": "translate", "model": "", "input_tokens": 0, "output_tokens": 0, "reasoning_tokens": 0, "cost_usd": 0, "at": "" }],
  "questions": [
    {
      "id": "q1",
      "stem": "",
      "correct": "",
      "distractors": [{"text": "", "type": ""}],
      "evidence_span": "",
      "explanation_for_learner": "",
      "item_level": "",
      "question_type": "",
      "accepted_warnings": [],
      "model": "",
      "created": ""
    }
  ]
}
```

- **Audio:** the file is referenced by name and kept next to the JSON. For a truly single-file share, the audio could be embedded as base64 inside the JSON, at about a third more in size.
- **Accepting questions:** accepting a question appends it to `questions`. Regenerating replaces only that entry.
- **Candidates:** Step B items not yet accepted live in `candidates`, with their status and issue codes. Export leaves them out.
- **Hand-edited files:** if someone edits and breaks a file, the app checks it against the schema on load. It names the broken field rather than crashing.
- **Answer order:** answers are stored unshuffled, and the player shuffles them each time a question is shown.

Store the transcript and translation as aligned paragraph pairs rather than two long strings. The prompts join the paragraphs into one text, and the player export copies them over unchanged.

## Export format (passage player)

The shareable output is a separate, slimmer JSON file in the passage player's format. The internal storage file is the working copy, and an Export step writes the player file from it.

```json
{
  "id": "3f2b8c1e-7a4d-4e9b-9c61-2d5f0a8e4b17",
  "mediaUrl": "media/3f2b8c1e-7a4d-4e9b-9c61-2d5f0a8e4b17.mp3",
  "language": "ru",
  "translationLanguage": "en",
  "sources": ["https://..."],
  "questions": [
    {
      "prompt": "Select the most accurate statement.",
      "choices": ["...", "...", "...", "..."],
      "correctChoice": 0
    }
  ],
  "paragraphs": [
    { "transcript": "...", "translation": "..." }
  ]
}
```

The files are named `{id}.json` and `{id}.mp3`. Matching filenames are what let the player pair a lesson with its audio.

| Player field | Taken from |
| --- | --- |
| `id` | `passage_id`, a GUID created when the passage is first saved |
| `mediaUrl` | `media/{id}.mp3` |
| `language` | `language` |
| `translationLanguage` | always `en` for now |
| `sources` | `source_url`, as a list |
| `questions` | one entry per accepted question, in the order accepted (one or more) |
| `questions[].prompt` | `stem` |
| `questions[].choices` | `correct`, then the 3 distractor texts, in a fixed order |
| `questions[].correctChoice` | 0-based index of the correct answer in `choices` |
| `paragraphs` | `paragraphs`, copied as is |

**No shuffling here.** The export writes choices in a fixed order, and the player shuffles them only when rendering a question, so the file and `correctChoice` never change.

**What export leaves out:** explanations, levels, distractor types, evidence spans, and accepted warnings stay only in the internal file. If the player should show explanations later, add an optional `explanation` field to its questions; older player files without it still load.

**Export checks:**

- at least one question
- each question has exactly 4 choices
- `correctChoice` is between 0 and 3
- at least one paragraph has both a transcript and a translation
- the JSON file, the mp3 file, and `id` all use the same GUID

## Cost estimate

A full A-to-C run costs roughly 3 to 16 cents per passage, so $150 covers somewhere between about 900 and 4,000 passages. Output tokens, including the model's hidden reasoning, are most of the cost, so set reasoning effort to low.

| Model setup | 1-minute passage | 4-minute passage | 4-minute passages per $150 |
| --- | --- | --- | --- |
| All steps on GPT-5 mini | $0.03 | $0.04 | about 4,000 |
| All steps on GPT-5.4 mini | $0.06 | $0.09 | about 1,700 |
| GPT-5.4 for Step B; 5.4 mini for A and C2; 5.4 nano for C1 | $0.12 | $0.16 | about 900 |

**Assumptions:**

- **Text size:** Russian at about 3 characters per token, and English at about 4.
- **Translation length:** about as long as the transcript in characters. Your English figures (500 to 4,000 characters) look low next to 2,000 to 20,000 Russian characters, so this estimate errs high.
- **Instructions and examples:** about 3,000 tokens per call.
- **Batching:** 3 candidates per Step B call, with C1 and C2 each batched into one call.
- **Regeneration:** adds about 50% when used.
- **Prices:** per 1M tokens, input / output: GPT-5.4 at $2.50 / $15, GPT-5.4 mini at $0.75 / $4.50, GPT-5 mini at $0.25 / $2.00, and GPT-5.4 nano at $0.20 / $1.25 ([Sim model list](https://www.sim.ai/models/azure-openai), [Maxim](https://www.getmaxim.ai/bifrost/llm-cost-calculator/provider/azure/model/gpt-5-mini)). Confirm these on the [Azure OpenAI pricing page](https://azure.microsoft.com/pricing/details/azure-openai/) for your region.

**Logging tokens in code:** every Foundry response includes a usage object with input and output token counts; for reasoning models, the output count includes the reasoning tokens. With the .NET OpenAI SDK, read `completion.Usage.InputTokenCount` and `completion.Usage.OutputTokenCount` after each call. Multiply them by rates kept in a config file, and save the cost with the passage. The Foundry portal and Azure Cost Management show totals only, a few hours late, so also set a budget alert there, for example at $50 and $100.

## Decisions log

Newest first. Add a row whenever a choice is made or reversed.

| Date | Decision | Reason |
| --- | --- | --- |
| 2026-10-29 | Proposed (not built): three question tracks (big picture, sequence, specific), each with its own analysis in that order and its own writer; close wrong answers built from prepared material; new Step C checks. See "Three-track redesign". | Generated items were too easy: keys echoed the passage and wrong answers were opposites or unrelated inventions. |
| 2026-10-29 | No opposite, negated, or invented wrong answers above ILR 1: the writer isn't offered those types for higher items, is told to build from the passage instead, and `OPPOSITE_DISTRACTOR` is now hard (soft at level 1 via `soft_at_levels`). | The reviewer's rule: such options give themselves away; close, passage-based ones are always possible. |
| 2026-10-29 | Optional speaker labels (Label speakers checkbox) use gpt-4o-transcribe-diarize: paragraphs by speaker, labelled «[Спикер N, ж/м]», with the voice judged from pitch (grammar as fallback). | The reviewer wants speakers separated, numbered, and identified as female or male; no transcription model reports voice gender, so it's measured. Optional because it costs several times more and garbles some mixed-language clips. |
| 2026-10-29 | YouTube source URLs carry the start time (`&t=83s`) of the kept audio, read from the page's video when recording starts. | The source link should open at the clip, and the player shows sources as given. |
| 2026-10-29 | Side panel gains **Transcribe audio** (gpt-4o-transcribe, crop only, one block of text) and a separate **Paragraphize** (mini model names paragraph starts; code splits). Replaced text goes to the clipboard; Undo/Redo swaps. Pre-upload costs and `text_source` go with the upload. | The user's choices: transcripts match the audio, and Paragraphize also serves YouTube subtitles. Naming starts instead of rewriting keeps every word as spoken. |
| 2026-10-29 | Each candidate keeps a copy of its testable point (`point`) from when it was written; **Analyze again** asks for confirmation first. The next-question queue skips items whose copy differs from the current point under that id. | Re-running Step A renumbers the points, which left earlier items naming the wrong point. Chosen over keeping old analyses: simplest fix. Items written before this have no copy. |
| 2026-10-29 | Export runs in the extension, not the API, and saves to the Downloads folder root with `conflictAction: overwrite` (adds the `downloads` permission). The checks also reject empty text and HTML-like tags, as the player does. | The player file is a pure reshaping of the passage the page already has; overwriting keeps the `{id}.json`/`{id}.mp3` names paired instead of "(1)" copies. |
| 2026-10-29 | The review card starts as a test-taker view (stem and answers only) with one **Show answer and details** button; the testable points are collapsed by default. | The reviewer should meet each item as a learner would before seeing the key and the evidence. |
| 2026-10-29 | The review page reuses the ListeningCompReact player's audio component and look (adds `wavesurfer.js` and `@wavesurfer/react`, not `framer-motion`). | Review matches what learners get; the waveform view is kept. |
| 2026-10-29 | One question is reviewed at a time; the reviewer's selected answer is not stored. | The user's choice: review answers are throwaway. |
| 2026-10-28 | The review page opens in a browser tab, not the side panel. | It needs the room: transcript, points, and the question card. The plan allowed either. |
| 2026-10-28 | Regenerate marks the shown item `rejected` and asks for the next one; Accept copies it to `questions` (status `accepted`) with its warning codes, plus `NOT_IN_AUDIO` if ticked. | Rejected items stay in the file, so issue counts can be tuned later. |
| 2026-10-28 | `ANSWERABLE_WITHOUT_PASSAGE` is a soft warning for idiom items (the item's question type or its point's type is `idiom`), set by `soft_for_question_types` in `issue_codes.json`. | The blind validator knows Russian, so items on what a word or idiom means always "pass" without the passage; for a learner, that is the point. English idiom-type stems that are guessable also become soft, so the warning stays visible in review. |
| 2026-10-28 | C1 runs one call per item, not one batched call (`Foundry:BlindCheckSeparately`). | Batched, the other items' stems and options leaked the passage; every test item failed. Costs about $0.0006 per item. |
| 2026-10-28 | The next-question endpoint holds the retry rules: skip hard failures, at most 3 Step B calls per request, then the best attempt. | Puts PLAN.md's handling rules in code, ready for the review screen. |
| 2026-10-28 | Step B candidates are stored in the passage file under `candidates`; export strips them. | One file per passage; chosen over a separate candidates file. |
| 2026-10-28 | Each Step B item aims at its testable point's suggested level, capped at `max_supportable_level`. | The user picks points, not a level; replaces the single `target_item_level`. |
| 2026-10-28 | Step B examples come from the approved sample lessons (`Content/examples/ru.json`, best first; the prompt uses 3). | Real accepted items in the house style. |
| 2026-10-28 | Distractor list gains an `invented` type. | The prompt allows invented distractors, and every distractor is tagged. |
| 2026-10-28 | Step A runs on request (`POST /api/passages/{id}/analysis`), not automatically after translation. | One endpoint per step, as in Phase 1; the modality can be chosen before it runs. |
| 2026-10-28 | API responses for stored data use the same snake_case names as the files. | One format for the extension to read. |
| 2026-10-28 | Translation uses the Foundry mini model (`gpt-5.4-mini-1232`), all paragraphs in one call. | One call per passage; about $0.001 for a short passage. Answers the open question on translation service. |
| 2026-10-28 | Foundry is called through the OpenAI .NET SDK at the resource's `/openai/v1/` endpoint; the key lives in .NET user secrets locally. | The stable Azure wrapper package is out of date; the key never enters the repo. |
| 2026-10-28 | The passage file gains a `usage` list: tokens and cost of every model call. | "Save the cost with the passage" (Cost estimate). |
| 2026-10-28 | ffmpeg is called directly as a process (path in `Audio:FfmpegPath`), not through FFMpegCore. | One command line, no extra package; errors come straight from ffmpeg. |
| 2026-10-28 | Article text is read by a small built-in extractor (`extension/src/content/extractArticle.ts`) run with `chrome.scripting`, not a readability library. | It must be one self-contained function to inject; it gave clean text on RIA, Lenta, and Meduza. Swap in a library if pages start failing. |
| 2026-10-27 | Crop is picked in the side panel and applied by ffmpeg during MP3 conversion; the WebM stays uncut. | No browser re-encoding or new dependency, and the original is kept for re-cropping. |
| 2026-10-27 | Recordings can run up to 5 minutes, with a live sound meter. | Passages run up to about 4 minutes; the meter shows right away when nothing is being captured. |
| 2026-10-27 | The side panel uploads the recording, not the service worker. | Extension messages can't carry the recording, and the panel already holds the article text. |
| 2026-10-27 | Capture controls live in a side panel opened by the toolbar icon. | It stays open while recording, and can later hold the trim and review screens. |
| 2026-10-27 | Repo layout: `extension/` (MV3, React, Vite, TypeScript) and `api/LComp.Api` (.NET 10, controllers), with `LComp.slnx` at the root. | Keeps the two parts separate and simple to build. |
| 2026-10-27 | Russian first; language-specific content lives in profile files. | Keeps the prompts and pipeline unchanged for future languages. |
| 2026-10-27 | Build on ASP.NET Web API with Foundry, and the React and JSON front end. | Both already work, and the API key stays on the server. |
| 2026-10-27 | Storage: one JSON file per passage, holding all of its questions. | Matches the passage player's input and is easy to share. Files are checked against the schema on load. |
| 2026-10-27 | The user picks the target modality (listening by default). | Replaces "one set serves both." The questions are still usable for review when reading. |
| 2026-10-27 | The user picks testable points with checkboxes; a point may yield several questions. | User control, without extra AI logic. |
| 2026-10-27 | Transcript subtleties are ignored; the user flags `NOT_IN_AUDIO` during review. | Keeps the pipeline short; the user chooses the sources. |
| 2026-10-27 | Overlap between questions is left to user review; the "already used" feature moves to Later. | Simpler for now. |
| 2026-10-27 | Prompt wording prefers and prioritizes rather than requires. | Pretty-good items beat strict rules that cause hard failures. |
| 2026-10-27 | Issue codes and distractor types are kept as JSON registries. | Reusable, countable, and ready to become checkboxes. |
| 2026-10-27 | Learner explanations are generated with each item and shown on request. | They cost little and never block review. |
| 2026-10-27 | Step B returns up to 3 candidates per call; C1 and C2 are each one batched call. | Cuts repeated input tokens; Regenerate is instant. |
| 2026-10-27 | v1 Regenerate sends no feedback. | Simpler to build; checkbox feedback comes later. |
| 2026-10-27 | Hard failures retry automatically (at most 2 rounds); soft warnings go to the user. | The user decides what's good enough. |
| 2026-10-27 | Source rights are not handled. | Personal study use. Revisit before any paid release. |
| 2026-10-26 | Steps A to C use LLM API calls; no vector database in v1. | Passages fit in the prompt. |
| 2026-10-26 | Answer positions are shuffled in code, every time a question is shown. | LLMs tend to put the correct answer in B or C. |

## Open questions

- [x] **Translation service:** Foundry mini model (`gpt-5.4-mini-1232`), decided 2026-10-28. Compare with Azure Translator later if quality is a problem.
- [ ] **Paragraphs:** should the user be able to merge or split the page's paragraphs before generation?
- [ ] **Step B model:** run the same 3 Russian passages on GPT-5.4 mini and GPT-5.4, then compare quality against cost.
- [x] **C1 and language items:** decided 2026-10-28: `ANSWERABLE_WITHOUT_PASSAGE` is soft for idiom items (see the decisions log).
- [ ] **Before any paid release:** source rights, user accounts, and per-user cost limits.

## Later ideas

1. Automated transcription (Fast Transcription API, which accepts WebM directly) for pages with no matching article text, or to check the article against the audio.
2. Speaker labels (diarization) for multi-speaker clips.
3. "Already used" overlap prevention between questions on one passage.
4. Checkbox feedback for regeneration, built from the issue-code registry.
5. A vector store, for picking matching examples and catching duplicate questions.
6. Level calibration from real quiz results.
7. CEFR and ACTFL level guides.
8. Score tracking per modality.
