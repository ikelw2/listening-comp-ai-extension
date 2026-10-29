"""Builds a feedback workbook from one passage file: one block of 4 rows per question.

Usage (from the repo root; needs openpyxl: python -m pip install openpyxl):
    python tools/feedback_workbook.py api/LComp.Api/App_Data/passages/<id>.json         api/LComp.Api/Content/issue_codes.json samples/<id>-feedback.xlsx

Yellow cells are for the reviewer: a rating and comment per answer, and per question.
The Summary sheet counts ratings and issue codes with formulas, so it updates as you fill in.
"""
import json
import math
import sys

from openpyxl import Workbook
from openpyxl.comments import Comment
from openpyxl.styles import Alignment, Border, Font, PatternFill, Side
from openpyxl.utils import get_column_letter
from openpyxl.worksheet.datavalidation import DataValidation

passage_path, registry_path, out_path = sys.argv[1], sys.argv[2], sys.argv[3]
p = json.load(open(passage_path, encoding="utf-8"))
registry = {c["code"]: c for c in json.load(open(registry_path, encoding="utf-8"))["codes"]}
points = {t["id"]: t for t in p["analysis"]["testable_points"]}

# Re-running Step A replaces the analysis, and point ids restart at tp1. A candidate written
# before the latest analysis refers to the old points, so its id can't be looked up here.
analysis_runs = [u["at"] for u in p.get("usage", []) if u["step"] == "analysis"]
latest_analysis = max(analysis_runs) if analysis_runs else ""


def point_of(c):
    """The candidate's testable point, or None when it came from an earlier, replaced analysis.
    Newer candidates carry their own copy of the point, which survives re-analysis."""
    if c.get("point"):
        return c["point"]
    return points.get(c["point_id"]) if c["created"] >= latest_analysis else None

FONT = "Arial"
base = Font(name=FONT, size=10)
bold = Font(name=FONT, size=10, bold=True)
header_font = Font(name=FONT, size=10, bold=True, color="FFFFFF")
muted = Font(name=FONT, size=9, color="666666")
correct_font = Font(name=FONT, size=10, bold=True, color="1A7F37")
header_fill = PatternFill("solid", fgColor="2F4F6F")
input_fill = PatternFill("solid", fgColor="FFF2CC")  # cells for the reviewer
band_fill = PatternFill("solid", fgColor="F3F6FA")
off_fill = PatternFill("solid", fgColor="EDEDED")  # question-level cells on rows 2-4 of a block
wrap = Alignment(wrap_text=True, vertical="top")
thin = Side(style="thin", color="D0D7DE")
thick = Side(style="medium", color="2F4F6F")

STATUS_TEXT = {
    "accepted": "Accepted",
    "rejected": "Regenerated (rejected)",
    "failed": "Failed validation (never shown)",
    "ready": "Ready (not shown yet)",
    "shown": "Shown (no decision)",
    "pending": "Not validated",
}
LETTERS = "ABCD"

wb = Workbook()

# ---------------------------------------------------------------- How to fill in
guide = wb.active
guide.title = "How to fill in"
guide.column_dimensions["A"].width = 26
guide.column_dimensions["B"].width = 100
title = p["paragraphs"][0]["transcript"][:110] if p["paragraphs"] else ""
rows = [
    ("Feedback workbook", None),
    ("Passage", f"{p['passage_id']}  ({p.get('source_url') or 'no source'})"),
    ("Starts with", title + "…"),
    ("Questions", f"{len(p['candidates'])} candidates (Step B), one block of 4 rows each: the correct answer first, then the 3 wrong answers."),
    (None, None),
    ("What to fill in", "Only the yellow cells on the Feedback sheet. Everything else comes from the passage file."),
    ("Answer rating", "On every row. Good = right as written. Weak = works but could be better (too easy to rule out, too long, vague). Wrong = factually wrong for its role (a 'wrong' answer that is actually defensible, or a 'correct' one the passage doesn't support). Unsure."),
    ("Answer comment", "On every row, optional. Why, in a few words, e.g. 'obviously silly', 'also true per the passage', 'too long, gives it away'."),
    ("Question rating", "On the first row of each block only (the grey cells below it are not used). Keep = you'd use it as is. Fix = good idea, needs edits. Reject = not worth keeping."),
    ("Question comment", "First row of each block, optional. E.g. 'answerable by common sense', 'tests a side detail', 'stem gives away the phrase', 'level too low'."),
    (None, None),
    ("Status column", "Accepted / Regenerated = you saw it in the review page. Failed validation = Step C threw it out, so you never saw it; rating those too tells us whether the validator was right."),
    ("Validator columns", "What Step C reported: issue codes with notes, and how the validators answered (without the passage, and with it)."),
    ("Summary sheet", "Counts update as you fill in ratings."),
    ("Passage sheet", "Analysis, testable points, transcript and translation, for reference."),
    (None, None),
    ("Example (one answer row)", None),
]
for r, (a, b) in enumerate(rows, start=1):
    guide.cell(r, 1, a).font = bold
    cell = guide.cell(r, 2, b)
    cell.font = base
    cell.alignment = wrap
guide["A1"].font = Font(name=FONT, size=14, bold=True)
ex_headers = ["Answer role", "Answer", "Answer rating", "Answer comment", "Question rating", "Question comment"]
ex_values = ["Wrong", "They elected him because he was from the royal family", "Weak", "Nothing in the passage hints at this; easy to rule out", "Fix", "Good point, but two wrong answers are invented"]
er = len(rows) + 1
for i, (h, v) in enumerate(zip(ex_headers, ex_values)):
    guide.cell(er + i, 1, h).font = bold
    c = guide.cell(er + i, 2, v)
    c.font = base
    if h.startswith(("Answer rating", "Answer comment", "Question rating", "Question comment")):
        c.fill = input_fill
for r in range(1, er + len(ex_headers)):
    text = str(guide.cell(r, 2).value or "")
    guide.row_dimensions[r].height = max(15, 13 * math.ceil(len(text) / 95))

# ---------------------------------------------------------------- Feedback
fb = wb.create_sheet("Feedback")
columns = [
    ("Q", 6), ("Status", 15), ("Point", 24), ("Level", 6), ("Question type", 12),
    ("Question", 40), ("Answer role", 9), ("Answer", 44), ("Distractor type", 14),
    ("Answer rating", 11), ("Answer comment", 30), ("Question rating", 11), ("Question comment", 34),
    ("Evidence (from transcript)", 40), ("Learner explanation", 40), ("Validator issues", 46), ("Validator answers", 34),
]
for i, (name, width) in enumerate(columns, start=1):
    c = fb.cell(1, i, name)
    c.font = header_font
    c.fill = header_fill
    c.alignment = Alignment(wrap_text=True, vertical="center")
    fb.column_dimensions[get_column_letter(i)].width = width
fb.row_dimensions[1].height = 30
fb.freeze_panes = "G2"
COL = {name: i for i, (name, _) in enumerate(columns, start=1)}
INPUT_COLS = ["Answer rating", "Answer comment", "Question rating", "Question comment"]


def issue_text(c):
    lines = []
    for i in c["issues"]:
        reg = registry.get(i["code"], {})
        soft_for = reg.get("soft_for_question_types") or []
        point_type = (point_of(c) or {}).get("type")
        hard = (reg.get("tier") == "hard" and c["question_type"] not in soft_for and point_type not in soft_for
                and c["item_level"] not in (reg.get("soft_at_levels") or []))
        lines.append(f"{'HARD' if hard else 'soft'} {i['code']}: {i['note']}")
    return "\n".join(lines) or "None"


def validator_text(c):
    v = c.get("validation")
    if not v:
        return "Not validated"
    opts = v["options"]

    def pick(letter):
        i = LETTERS.find(letter)
        return opts[i] if 0 <= i < len(opts) else letter

    blind = "the correct answer" if v["blind_answer"] == v["key"] else f"\"{pick(v['blind_answer'])}\""
    with_p = "the correct answer" if v["passage_answer"] == v["key"] else f"\"{pick(v['passage_answer'])}\""
    out = [
        f"Without passage: chose {blind} ({v['blind_confidence']:.0%} sure)",
        f"With passage: chose {with_p} ({v['passage_confidence']:.0%} sure)",
    ]
    if len(v["defensible"]) > 1:
        out.append("Defensible: " + "; ".join(f"\"{pick(x)}\"" for x in v["defensible"]))
    return "\n".join(out)


def height(texts_widths):
    """Row height that fits the tallest wrapped cell, estimating characters per line from column width."""
    lines = 1
    for text, width in texts_widths:
        n = sum(max(1, math.ceil(len(part) / (width * 1.1))) for part in str(text or "").split("\n"))
        lines = max(lines, n)
    return min(400, 13.5 * lines + 4)


rating_answer = DataValidation(type="list", formula1='"Good,Weak,Wrong,Unsure"', allow_blank=True)
rating_question = DataValidation(type="list", formula1='"Keep,Fix,Reject"', allow_blank=True)
fb.add_data_validation(rating_answer)
fb.add_data_validation(rating_question)

row = 2
for qi, c in enumerate(p["candidates"]):
    point = point_of(c)
    answers = [("Correct", c["correct"], "")] + [("Wrong", d["text"], d["type"].replace("_", " ")) for d in c["distractors"]]
    first = row
    fill = band_fill if qi % 2 else None
    for ai, (role, text, dtype) in enumerate(answers):
        r = row + ai
        values = {
            "Q": c["id"],
            "Status": STATUS_TEXT.get(c["status"], c["status"]),
            "Point": f"{c['point_id']}: {point['meaning']}" if point
            else f"{c['point_id']} from an earlier analysis (replaced; see Evidence)",
            "Level": c["item_level"],
            "Question type": c["question_type"].replace("_", " "),
            "Question": c["stem"],
            "Answer role": role,
            "Answer": text,
            "Distractor type": dtype,
        }
        if ai == 0:
            values.update({
                "Evidence (from transcript)": c["evidence_span"],
                "Learner explanation": c["explanation_for_learner"],
                "Validator issues": issue_text(c),
                "Validator answers": validator_text(c),
            })
        for name, value in values.items():
            cell = fb.cell(r, COL[name], value)
            cell.font = base
            cell.alignment = wrap
            # Repeat question-level text in grey on rows 2-4, so filters and sorting keep context.
            if ai > 0 and name in ("Q", "Status", "Point", "Level", "Question type", "Question"):
                cell.font = muted
        fb.cell(r, COL["Answer role"]).font = correct_font if role == "Correct" else base
        fb.cell(r, COL["Answer"]).font = correct_font if role == "Correct" else base
        for name in INPUT_COLS:
            cell = fb.cell(r, COL[name])
            cell.alignment = wrap
            cell.font = base
            question_level = name.startswith("Question")
            cell.fill = off_fill if (question_level and ai > 0) else input_fill
        rating_answer.add(fb.cell(r, COL["Answer rating"]))
        if ai == 0:
            rating_question.add(fb.cell(r, COL["Question rating"]))
        for col in range(1, len(columns) + 1):
            cell = fb.cell(r, col)
            if cell.font.name != FONT:
                cell.font = base
            if fill is not None and cell.fill.fgColor.rgb in (None, "00000000"):
                cell.fill = fill
            cell.border = Border(left=thin, right=thin, bottom=thin, top=thick if ai == 0 else thin)
        if ai == 0:
            fb.row_dimensions[r].height = height([
                (c["stem"], 40), (text, 44), (c["evidence_span"], 40), (c["explanation_for_learner"], 40),
                (issue_text(c), 46), (validator_text(c), 34), (values["Point"], 24),
            ])
        else:
            fb.row_dimensions[r].height = height([(text, 44), (values["Question"], 40), (values["Point"], 24)])
    row += len(answers)

last = row - 1
fb.auto_filter.ref = f"A1:{get_column_letter(len(columns))}{last}"

# ---------------------------------------------------------------- Summary (formulas)
sm = wb.create_sheet("Summary")
sm.column_dimensions["A"].width = 38
sm.column_dimensions["B"].width = 12
sm.column_dimensions["C"].width = 60
F = "Feedback"
rng = lambda name: f"{F}!${get_column_letter(COL[name])}$2:${get_column_letter(COL[name])}${last}"
lines = [("Questions", None, None)]
lines.append(("All questions", f'=COUNTIF({rng("Answer role")},"Correct")', None))
for s in ["accepted", "rejected", "failed"]:
    lines.append((STATUS_TEXT[s], f'=COUNTIFS({rng("Answer role")},"Correct",{rng("Status")},"{STATUS_TEXT[s]}")', None))
lines += [(None, None, None), ("Your question ratings", None, None)]
for v in ["Keep", "Fix", "Reject"]:
    lines.append((v, f'=COUNTIF({rng("Question rating")},"{v}")', None))
lines.append(("Not rated yet", "=B2-SUM(B8:B10)", "All questions minus the three ratings above."))
lines += [(None, None, None), ("Your answer ratings", None, None)]
for v in ["Good", "Weak", "Wrong", "Unsure"]:
    lines.append((v, f'=COUNTIF({rng("Answer rating")},"{v}")', None))
lines += [(None, None, None), ("Wrong answers rated Weak or Wrong, by distractor type", None, None)]
types = sorted({d["type"].replace("_", " ") for c in p["candidates"] for d in c["distractors"]})
for t in types:
    lines.append((t, f'=COUNTIFS({rng("Distractor type")},"{t}",{rng("Answer rating")},"Weak")+COUNTIFS({rng("Distractor type")},"{t}",{rng("Answer rating")},"Wrong")',
                  None))
lines += [(None, None, None), ("Validator issues (questions with the code)", None, None)]
codes = sorted({i["code"] for c in p["candidates"] for i in c["issues"]})
for code in codes:
    lines.append((code, f'=COUNTIF({rng("Validator issues")},"*{code}*")', registry.get(code, {}).get("user_text")))
for r, (a, b, note) in enumerate(lines, start=1):
    ca = sm.cell(r, 1, a)
    ca.font = bold if b is None and a else base
    if b is not None:
        sm.cell(r, 2, b).font = base
    if note:
        sm.cell(r, 3, note).font = muted
sm["A1"].font = Font(name=FONT, size=12, bold=True)
# Check the hard-coded row references used above.
assert sm["A2"].value == "All questions" and sm["A8"].value == "Keep" and sm["A10"].value == "Reject", "Summary layout moved"

# ---------------------------------------------------------------- Passage
ps = wb.create_sheet("Passage")
ps.column_dimensions["A"].width = 10
ps.column_dimensions["B"].width = 70
ps.column_dimensions["C"].width = 70
a = p["analysis"]
info = [
    ("Analysis run", f"{latest_analysis[:16].replace('T', ' ')} UTC. Questions written before this used an earlier analysis whose points were replaced; their Point column says so."),
    ("Level", f"{a['passage_level']} (supports items up to {a['max_supportable_level']}); recommended {a['recommended_question_count']} questions"),
    ("Why", a["passage_level_reason"]),
    ("Summary", a["summary_en"]),
]
r = 1
for k, v in info:
    ps.cell(r, 1, k).font = bold
    c = ps.cell(r, 2, v)
    c.font = base
    c.alignment = wrap
    ps.merge_cells(start_row=r, start_column=2, end_row=r, end_column=3)
    ps.row_dimensions[r].height = height([(v, 140)])
    r += 1
r += 1
for i, h in enumerate(["Point", "Meaning (level, type)", "Span in the transcript"], start=1):
    c = ps.cell(r, i, h)
    c.font = header_font
    c.fill = header_fill
r += 1
for t in a["testable_points"]:
    meaning = f"{t['meaning']}  (level {t['suggested_level']}, {t['type'].replace('_', ' ')}, {t['explicitness']})"
    for i, v in enumerate([t["id"], meaning, t["span"]], start=1):
        c = ps.cell(r, i, v)
        c.font = base
        c.alignment = wrap
    ps.row_dimensions[r].height = height([(meaning, 70), (t["span"], 70)])
    r += 1
r += 1
for i, h in enumerate(["#", "Transcript", "Translation"], start=1):
    c = ps.cell(r, i, h)
    c.font = header_font
    c.fill = header_fill
r += 1
for n, par in enumerate(p["paragraphs"], start=1):
    for i, v in enumerate([n, par["transcript"], par["translation"]], start=1):
        c = ps.cell(r, i, v)
        c.font = base
        c.alignment = wrap
    ps.row_dimensions[r].height = height([(par["transcript"], 70), (par["translation"], 70)])
    r += 1

wb.active = wb.sheetnames.index("Feedback")
for ws in wb.worksheets:
    ws.sheet_view.tabSelected = ws.title == "Feedback"
# No cached values from openpyxl; have Excel compute the Summary formulas when it opens the file.
wb.calculation.fullCalcOnLoad = True
wb.save(out_path)
print(f"wrote {out_path}: {len(p['candidates'])} questions, {last - 1} answer rows")
