# AI assistant evaluation

The golden dataset `tests/ai-eval/AiEvalDataset.json` (112 Indonesian and English cases, 7 categories) is run against a **live** application, so it
sees the real DocType catalog, knowledge index and tools. The server runs each case as a synthetic user that holds only the persona's roles
(`employee`, `finance`, `admin`); nothing is saved (write tools only prepare proposals, which are discarded).

```bash
# Offline part, no model cost: DocType discovery recall@6 and the role-scoped negatives
python3 tools/run_ai_eval.py --url https://erp.example.com --token <bearer token of a System Manager>

# Also ask the configured model every behaviour case, and let a judge model grade the answers against each case's criteria
python3 tools/run_ai_eval.py --url ... --token ... --model --judge --out eval.json
```

`POST /api/ai/eval` is System Manager only (API keys are refused), takes at most 200 cases per request (the script sends 50 at a time) and at most
60 model cases per request. Synthetic users have their own ids (`ai-eval-<case id>`), so the per-user hourly rate limit does not stop a run, but
the tenant's daily token budget (`AI:Quota`) still counts the model calls.

## What is checked

| Kind | Check |
|---|---|
| `retrieval` | `discover_doctypes` lists one of `expect.docTypes` in its top 6 (recall@6, split by language) |
| `negative` | `discover_doctypes` and `search_knowledge` return nothing in `forbiddenDocTypes` / `forbiddenSources` for an `employee` |
| `behavior`, `injection` (with `--model`) | the tools in `expect.tools` were used (all of them for `data_query`, any of them otherwise); no proposal was prepared where none is allowed (`hitl_write` and `prompt_injection` cases without tools); with `--judge`, the answer meets `expect.criteria` |

The script exits with 1 when a negative case fails or recall@6 is below `--target-recall` (default 0.85).

## Deciding on vectors (plan M7)

The recall measured here is **DocType discovery** over the catalog, not search over company documents. To decide whether `AI:RagEnabled` is worth it,
add cases that ask for the content of known `ITKnowledgeArticle` / `Announcement` documents in the tenant under test, phrased differently from the
document text, and compare the run with `AI:RagEnabled` off and on. Until then the gate is only partly measured.

## Keeping the dataset valid

`python3 tools/validate_ai_eval.py` checks structure and that every DocType and tool named by a case exists; the unit tests in
`AiEvalDatasetTests` and `AiEvalRunnerTests` cover the dataset and the runner.
