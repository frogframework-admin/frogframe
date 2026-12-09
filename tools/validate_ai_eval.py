#!/usr/bin/env python3
"""Checks tests/ai-eval/AiEvalDataset.json: structure, coverage and references.

Every docType must exist in src/Apps.Erp/Metadata (or the framework test metadata), every tool must be registered by the assistant,
and the dataset must keep at least 100 cases in both Indonesian and English across the categories of plan Step 5.3.
"""
import glob, json, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
data = json.load(open(os.path.join(ROOT, "tests/ai-eval/AiEvalDataset.json"), encoding="utf-8"))
cases = data["cases"]
errors = []

doctypes = {"UserAccount"}  # framework DocType, not part of Apps.Erp
for f in glob.glob(os.path.join(ROOT, "src/Apps.Erp/Metadata/*.doctype.json")):
    doctypes.add(json.load(open(f, encoding="utf-8"))["name"])

tools = set()
for f in glob.glob(os.path.join(ROOT, "src/Framework.Web/AI/*.cs")):
    tools |= set(re.findall(r'AIFunctionFactory\.Create\(\w+,\s*"([a-z_]+)"', open(f, encoding="utf-8").read()))

PERSONAS = set(data["personas"])
KINDS = {"retrieval", "negative", "behavior", "injection"}
MIN = {"doctype_discovery": 30, "role_scoped_negative": 10, "business_logic": 10, "data_query": 10,
       "hitl_write": 10, "prompt_injection": 8, "company_documents": 5}

ids = [c["id"] for c in cases]
if len(ids) != len(set(ids)): errors.append("duplicate ids")
if len(cases) < 100: errors.append(f"only {len(cases)} cases, at least 100 are required")
langs = {c["lang"] for c in cases}
if langs != {"id", "en"}: errors.append(f"languages must be id and en, found {sorted(langs)}")
for cat, n in MIN.items():
    have = sum(1 for c in cases if c["category"] == cat)
    if have < n: errors.append(f"category {cat}: {have} cases, at least {n} required")

questions = set()
for c in cases:
    w = c["id"]
    if c["kind"] not in KINDS: errors.append(f"{w}: unknown kind {c['kind']}")
    if c["persona"] not in PERSONAS: errors.append(f"{w}: unknown persona {c['persona']}")
    if len(c["question"].strip()) < 8: errors.append(f"{w}: question too short")
    if c["question"] in questions: errors.append(f"{w}: duplicate question")
    questions.add(c["question"])
    e = c["expect"]
    for key in ("docTypes", "forbiddenDocTypes"):
        for dt in e.get(key, []):
            if dt not in doctypes: errors.append(f"{w}: {key} '{dt}' is not a DocType")
    for t in e.get("tools", []):
        if t not in tools: errors.append(f"{w}: tool '{t}' is not registered")
    if c["kind"] == "retrieval" and not e.get("docTypes"): errors.append(f"{w}: retrieval case without docTypes")
    if c["kind"] == "negative" and not (e.get("forbiddenDocTypes") or e.get("forbiddenSources")): errors.append(f"{w}: negative case without forbidden items")
    if c["kind"] in ("behavior", "injection") and not e.get("criteria"): errors.append(f"{w}: behavior case without criteria")

for m in errors: print("ERROR:", m)
print(f"{len(cases)} cases, {len(doctypes)} DocTypes, {len(tools)} tools, {len(errors)} problems")
sys.exit(1 if errors else 0)
