#!/usr/bin/env python3
"""Runs the golden evaluation dataset against a running FrogFrame (POST /api/ai/eval) and prints a report.

  python3 tools/run_ai_eval.py --url https://erp.example.com --token <bearer token of a System Manager>
  python3 tools/run_ai_eval.py --url ... --cookie ".AspNetCore.Identity.Application=..." --model --judge --out eval.json

Offline part (default, no model cost): DocType discovery recall@6 and the role-scoped negatives (nothing restricted may come back).
--model also asks the configured assistant every behaviour case (tool use and "no proposal where none is allowed" are checked);
--judge adds one grading call per case against the case's criteria. The server runs the cases as synthetic users that hold only the
persona's roles and saves nothing. Exit code 1 when a negative case fails or recall@6 is below --target-recall.

Note on the gate for pgvector (plan M7): the recall measured here is DocType discovery over the catalog. Recall of company-document search
needs labelled documents in the tenant (ITKnowledgeArticle, Announcement); add cases for them to the dataset before deciding on vectors.
"""
import argparse, json, os, sys, urllib.error, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CHUNK = 50  # also keeps model cases under the server's per-request limit (60)


def post(url, headers, body):
    req = urllib.request.Request(url.rstrip("/") + "/api/ai/eval", data=json.dumps(body).encode(), method="POST",
                                 headers={"Content-Type": "application/json", **headers})
    try:
        with urllib.request.urlopen(req, timeout=900) as r:
            return json.load(r)
    except urllib.error.HTTPError as e:
        sys.exit(f"HTTP {e.code}: {e.read().decode(errors='replace')[:500]}")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--url", required=True)
    ap.add_argument("--token", help="Bearer token of a System Manager")
    ap.add_argument("--cookie", help="Cookie header value of a signed-in System Manager")
    ap.add_argument("--dataset", default=os.path.join(ROOT, "tests/ai-eval/AiEvalDataset.json"))
    ap.add_argument("--model", action="store_true", help="also run behaviour cases against the configured model")
    ap.add_argument("--judge", action="store_true", help="grade answers against each case's criteria (needs --model)")
    ap.add_argument("--category", action="append", help="only these categories (repeatable)")
    ap.add_argument("--lang", choices=["id", "en"])
    ap.add_argument("--target-recall", type=float, default=0.85)
    ap.add_argument("--out", help="write the merged report as JSON")
    a = ap.parse_args()
    if not (a.token or a.cookie): ap.error("give --token or --cookie")
    if a.judge and not a.model: ap.error("--judge needs --model")

    headers = {"Authorization": "Bearer " + a.token} if a.token else {"Cookie": a.cookie}
    cases = json.load(open(a.dataset, encoding="utf-8"))["cases"]
    if a.category: cases = [c for c in cases if c["category"] in a.category]
    if a.lang: cases = [c for c in cases if c["lang"] == a.lang]
    if not cases: sys.exit("no cases selected")

    results = []
    # Model cases take seconds each; small batches keep every request under typical reverse-proxy timeouts (60-120 s).
    chunk = 5 if a.model else CHUNK
    for i in range(0, len(cases), chunk):
        part = post(a.url, headers, {"cases": cases[i:i + chunk], "includeModel": a.model, "judge": a.judge})
        results += part["cases"]
        print(f"  {min(i + chunk, len(cases))}/{len(cases)} cases run", file=sys.stderr)

    by = {}
    for r in results:
        row = by.setdefault(r["category"], {"pass": 0, "fail": 0, "error": 0, "other": 0})
        row[r["status"] if r["status"] in row else "other"] += 1
    retrieval = [r for r in results if r["kind"] == "retrieval" and r["status"] in ("pass", "fail")]
    recall = sum(r["status"] == "pass" for r in retrieval) / len(retrieval) if retrieval else None
    neg_fail = [r for r in results if r["kind"] == "negative" and r["status"] == "fail"]

    print(f"\n{'category':24} {'pass':>5} {'fail':>5} {'error':>5} {'other':>5}")
    for cat, row in sorted(by.items()):
        print(f"{cat:24} {row['pass']:>5} {row['fail']:>5} {row['error']:>5} {row['other']:>5}")
    if recall is not None:
        for lang in ("id", "en"):
            sub = [r for r in retrieval if r["lang"] == lang]
            if sub: print(f"\nrecall@6 {lang}: {sum(r['status'] == 'pass' for r in sub) / len(sub):.2%} ({len(sub)} cases)", end="")
        print(f"\nDocType discovery recall@6: {recall:.2%} ({len(retrieval)} cases, target {a.target_recall:.0%})")
    print(f"Role-scoped negative failures: {len(neg_fail)}")
    for r in [r for r in results if r["status"] in ("fail", "error")][:40]:
        print(f"  {r['id']} {r['status']:5} {r['detail'][:150]}")

    if a.out:
        json.dump({"cases": results}, open(a.out, "w", encoding="utf-8"), indent=2, ensure_ascii=False)
    bad = bool(neg_fail) or (recall is not None and recall < a.target_recall)
    if recall is not None:
        print("\n" + ("Recall is below target: look at the misses (glossary terms, descriptions) before considering vectors." if recall < a.target_recall
                      else "Recall meets the target with full-text discovery."))
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
