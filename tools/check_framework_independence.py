#!/usr/bin/env python3
"""Guards the separation between the FrogFrame framework and the applications built on it (Apps.*).

Checks, for every project under src/Framework.* and tests/Framework.Standalone.Tests:
  1. no <ProjectReference> to an application project (Apps.*);
  2. no code reference to an application namespace (Apps.Xxx) in .cs/.razor files (comments are ignored);
  3. no string literal naming a DocType of an application (taken from src/Apps.*/Metadata/*.doctype.json) where code
     uses it as a DocType (metadata/store lookups, link targets, app/ hrefs, switches on a DocType name), except the few
     generic UI samples listed in ALLOWED_LITERALS below. Applications register their names through the framework's
     extension points instead (NavigationMenuDefaults, RoleDefaults, IPersonDirectory, DocTypePresentation, ...).

Exit code 1 with a list of findings when the framework depends on an application. See docs/guides/framework-standalone.md.
Usage: python3 tools/check_framework_independence.py
"""
import glob
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

FRAMEWORK_GLOBS = ["src/Framework.*", "tests/Framework.Standalone.Tests"]

# Literal checks (3) apply to framework sources only, not to the standalone tests (which play an application).
LITERAL_GLOBS = ["src/Framework.*"]

# Code right before a literal that marks it as a DocType name.
DOCTYPE_CONTEXT_RE = re.compile(
    r"(TryGet|GetAsync|\.Get|QueryAsync|QueryForReportAsync|ListAsync|InsertAsync|UpdateAsync|DeleteAsync|StoreQuery|SearchLinkAsync)"
    r"\([^()]*$"
    r"|(Target|LinkTo|DocType|docType|RequiresReadOf)\s*=\s*$"
    r"|(Name|DocType|docType|docTypeName|target)\s*(==|switch\s*\{[^}]*)\s*$")

# (relative path, literal): generic UI samples and guarded optional features that only light up when an application
# defines the DocType. Keep this list short; prefer an extension point.
ALLOWED_LITERALS = {
    ("src/Framework.Web/Printing/PrintDesigner.razor", "Customer"),          # sample field in the print preview
    ("src/Framework.Web/Pages/NotificationRulesAdmin.razor", "PurchaseRequest"),  # fallback when no DocType exists
    ("src/Framework.Web/Pages/AutoRepeatAdmin.razor", "PurchaseRequest"),    # fallback when no DocType exists
    ("src/Framework.Web/Dashboards/DashboardPage.razor", "Department"),     # optional filter, only when the DocType exists
}

COMMENT_RE = re.compile(r"@\*.*?\*@|/\*.*?\*/|//[^\n]*", re.S)
STRING_RE = re.compile(r'"((?:[^"\\\n]|\\.)*)"')


def strip_comments(text: str) -> str:
    # Keep string literals that contain "//" (URLs) intact: blank comments only outside strings, approximately, by
    # protecting strings first.
    strings = []

    def keep(m):
        strings.append(m.group(0))
        return f"\x00{len(strings) - 1}\x00"

    protected = STRING_RE.sub(keep, text)
    protected = COMMENT_RE.sub(" ", protected)
    return re.sub(r"\x00(\d+)\x00", lambda m: strings[int(m.group(1))], protected)


def framework_dirs():
    for pattern in FRAMEWORK_GLOBS:
        for d in sorted(glob.glob(os.path.join(ROOT, pattern))):
            if os.path.isdir(d):
                yield d


def source_files(directory):
    for path in glob.glob(os.path.join(directory, "**", "*"), recursive=True):
        rel = os.path.relpath(path, ROOT).replace(os.sep, "/")
        if "/obj/" in rel or "/bin/" in rel:
            continue
        if path.endswith((".cs", ".razor")):
            yield path, rel


def application_doctypes():
    names = set()
    for f in glob.glob(os.path.join(ROOT, "src", "Apps.*", "Metadata", "*.doctype.json")):
        try:
            with open(f, encoding="utf-8-sig") as fh:
                names.add(json.load(fh)["name"])
        except (ValueError, KeyError):
            pass
    return names


def main() -> int:
    findings = []
    doctypes = application_doctypes()

    for d in framework_dirs():
        for proj in glob.glob(os.path.join(d, "*.csproj")):
            with open(proj, encoding="utf-8-sig") as fh:
                for i, line in enumerate(fh, 1):
                    if "ProjectReference" in line and re.search(r"[\\/]Apps\.", line):
                        findings.append(f"{os.path.relpath(proj, ROOT)}:{i}: project reference to an application: {line.strip()}")

        check_literals = any(glob.fnmatch.fnmatch(os.path.relpath(d, ROOT).replace(os.sep, "/"), g) for g in LITERAL_GLOBS)
        for path, rel in source_files(d):
            with open(path, encoding="utf-8-sig") as fh:
                code = strip_comments(fh.read())
            for i, line in enumerate(code.split("\n"), 1):
                if re.search(r"\bApps\.[A-Z]", line) and not re.search(r'"[^"]*Apps\.[A-Z][^"]*"', line):
                    findings.append(f"{rel}:{i}: reference to an application namespace: {line.strip()[:140]}")
                if not check_literals:
                    continue
                for m in STRING_RE.finditer(line):
                    lit = m.group(1)
                    href = re.fullmatch(r"/?app/([A-Za-z0-9_]+)", lit)
                    name = href.group(1) if href else lit
                    if name not in doctypes or (rel, name) in ALLOWED_LITERALS:
                        continue
                    before = line[:m.start()]
                    if href or DOCTYPE_CONTEXT_RE.search(before):
                        findings.append(f'{rel}:{i}: application DocType "{name}" used in framework code: {line.strip()[:140]}')

    if findings:
        print("Framework/application separation violated:")
        for f in findings:
            print("  " + f)
        print(f"\n{len(findings)} finding(s). Use an extension point instead (docs/guides/framework-standalone.md).")
        return 1
    print(f"OK: framework projects are independent of the applications ({len(doctypes)} application DocTypes checked).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
