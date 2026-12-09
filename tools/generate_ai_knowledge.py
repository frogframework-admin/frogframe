"""ACL manifest dan Business Logic Vault untuk AI Assistant (Rev. 3, M1).

Melengkapi tools/generate_ai_rules.py (yang tetap menghasilkan docs/rules/*.md dan error-catalog.json).
Skrip ini menghasilkan dua file di docs/rules/ (ikut dipaket ke KnowledgeBase/rules/ oleh Apps.Erp.csproj):

  knowledge-manifest.json  kebijakan akses SETIAP file pengetahuan (guides, rules, xml) agar search_knowledge
                           hanya mengembalikan potongan yang boleh dilihat peran/permission pemanggil.
  logic-vault.json         badan method C# bisnis (Apps.Erp: Hooks, Accounting, Ess, Reports, Processes) yang
                           di-allowlist saat build; dibaca alat inspect_business_logic. TIDAK ada kode Framework.*
                           dan tidak ada dekompilasi .dll saat runtime.

Kebijakan (policy):
  public_authenticated  panduan umum, boleh untuk semua user login
  doctype_any           perlu Read pada minimal satu DocType di daftar (restrictAdmin ikut ditegakkan oleh IPermissionService)
  doctype_all           perlu Read pada SEMUA DocType di daftar (dipakai untuk kelas yang DocType-nya hanya disimpulkan)
  roles_any             perlu salah satu peran di daftar (panduan operasional/keamanan)
  excluded              tidak pernah diindeks untuk user (internal keamanan/kripto Framework.*)

Pemakaian (dari root repo):
  python3 tools/generate_ai_knowledge.py           # tulis ulang manifest + vault
  python3 tools/generate_ai_knowledge.py --check   # exit 1 bila tidak sesuai kode (untuk CI)
Jalankan tools/generate_ai_rules.py lebih dulu (skrip ini membaca docs/rules/error-catalog.json).
"""
import glob, json, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "src", "Apps.Erp")
META = os.path.join(SRC, "Metadata")
DOCS = os.path.join(ROOT, "docs")
OUT = os.path.join(DOCS, "rules")
SCAN = ["Hooks", "Accounting", "Ess", "Reports", "Processes"]

ADMIN_ROLES = ["System Manager", "Administrator"]
# Panduan operasional/infrastruktur/keamanan: hanya untuk admin. Daftar ini boleh diedit.
ADMIN_ONLY_DOCS = {
    "database-roles.md", "secrets.md", "backup-disaster-recovery.md", "production-readiness.md",
    "two-factor-and-sso.md", "security-baseline.md", "production-deployment.md", "deployment-checks.md",
    "multi-node.md", "database-migrations.md", "release.md", "observability.md", "observability-alerting.md",
    "operational-troubleshooting.md", "rate-limiting.md", "service-level-objectives.md", "tenants.md",
}
# Internal keamanan/kripto Framework.*: tidak pernah masuk indeks user.
XML_EXCLUDED_TYPES = ["SecretProtector", "PasswordHasher", "WebhookSsrfValidator", "AppRoleProvisioner"]
XML_EXCLUDED_NAMESPACE_PARTS = [".Security", ".Auth", ".Crypto"]

MAX_METHOD_CHARS = 4000
MAX_CLASS_CHARS = 16000
MAX_METHODS = 40

EVENT = {
    "BeforeValidateAsync": "Saat simpan/submit (validasi)", "BeforeInsertAsync": "Saat dokumen baru disimpan",
    "BeforeUpdateAsync": "Saat perubahan disimpan", "AfterSaveAsync": "Setelah simpan/submit (posting, efek ke dokumen lain)",
    "OnCancelAsync": "Saat cancel", "BeforeDeleteAsync": "Saat hapus", "BeforeTransitionAsync": "Saat aksi workflow",
    "OnLoadAsync": "Saat dokumen dibuka", "ExecuteAsync": "Saat tombol aksi / proses dijalankan", "RunAsync": "Saat laporan dijalankan",
}


# ------------------------------------------------------------------------------------------------ lexer C# kecil
def skip_string(s, i):
    j = i
    interp = verbatim = False
    while s[j] in "$@":
        interp |= s[j] == "$"; verbatim |= s[j] == "@"; j += 1
    if s[j] == "'":
        j += 1
        while s[j] != "'":
            j += 2 if s[j] == "\\" else 1
        return j + 1
    if s.startswith('"""', j):
        return s.index('"""', j + 3) + 3
    j += 1
    while True:
        ch = s[j]
        if ch == "\\" and not verbatim: j += 2; continue
        if ch == '"':
            if verbatim and s[j + 1:j + 2] == '"': j += 2; continue
            return j + 1
        if interp and ch == "{":
            if s[j + 1] == "{": j += 2; continue
            j = skip_braces(s, j); continue
        j += 1


def skip_braces(s, i):
    depth = 0; j = i
    while j < len(s):
        ch = s[j]
        if ch in "\"'" or (ch in "$@" and s[j + 1:j + 2] in ('"', "@", "$")):
            j = skip_string(s, j); continue
        if s.startswith("//", j):
            nl = s.find("\n", j); j = len(s) if nl < 0 else nl; continue
        if s.startswith("/*", j): j = s.index("*/", j) + 2; continue
        if ch in "{([": depth += 1
        elif ch in "})]":
            depth -= 1
            if depth == 0: return j + 1
        j += 1
    return j


def clean(t):
    return re.sub(r"\s+", " ", t).strip()


def summary_before(s, pos):
    lines = s[:pos].rstrip().split("\n")
    doc = []
    for line in reversed(lines):
        t = line.strip()
        if t.startswith("///"): doc.append(t[3:].strip()); continue
        if t.startswith("[") or not t: continue
        break
    text = " ".join(reversed(doc))
    text = re.sub(r'<see cref="(?:[A-Z]:)?([^"]+)"\s*/>', lambda m: m.group(1).split(".")[-1], text)
    return clean(re.sub(r"<[^>]+>", "", text))


# ------------------------------------------------------------------------------------------------ metadata & katalog
doctypes = {}  # name -> dict(restrictAdmin, restricted_fields {field: permLevel})
for p in glob.glob(os.path.join(META, "*.doctype.json")):
    d = json.load(open(p, encoding="utf-8"))
    fields = {f["name"]: int(f.get("permLevel", 0) or 0) for f in d.get("fields", []) if f.get("name")}
    doctypes[d["name"]] = dict(
        restrictAdmin=bool((d.get("document") or {}).get("restrictAdmin")),
        restricted={n: lvl for n, lvl in fields.items() if lvl > 0},
    )

catalog_classes = {}  # className -> set(docTypes) dari error-catalog.json (helper bersama sudah dipetakan oleh generate_ai_rules.py)
cat_path = os.path.join(OUT, "error-catalog.json")
if os.path.exists(cat_path):
    for e in json.load(open(cat_path, encoding="utf-8")).get("entries", []):
        catalog_classes.setdefault(e["className"], set()).update(e.get("docTypes") or [])

# ------------------------------------------------------------------------------------------------ kelas & method
CLASS_RX = re.compile(r"\b(?:public|internal|private)?\s*(?:sealed\s+|static\s+|abstract\s+|partial\s+)*(?:class|record)\s+([A-Za-z0-9_]+)(?:<[^>]*>)?\s*(\([^)]*\))?\s*(?::\s*([^{]+))?\{")
IFACE_RX = re.compile(r"I(?:BeforeValidate|AfterSave|OnCancel|BeforeDelete|BeforeInsert|BeforeUpdate|BeforeTransition|OnLoad|FormAction)<([A-Za-z0-9_]+)>")
DECL_RX = re.compile(r"^[ \t]+(?:(?:public|private|internal|protected|static|async|override|sealed|virtual)\s+)+[\w<>\[\],.?() ]*?\b([A-Z][A-Za-z0-9_]*)\s*\(", re.M)
LITERAL_RX = re.compile(r'"([A-Za-z][A-Za-z0-9_]*)"')

classes = []
for folder in SCAN:
    for path in sorted(glob.glob(os.path.join(SRC, folder, "*.cs"))):
        s = open(path, encoding="utf-8").read()
        rel = os.path.relpath(path, ROOT).replace("\\", "/")
        for m in CLASS_RX.finditer(s):
            body = m.end() - 1
            end = skip_braces(s, body)
            bases = m.group(3) or ""
            declared = set(IFACE_RX.findall(bases))
            if folder == "Reports":
                declared |= set(re.findall(r'\bDocType\s*=>\s*"([A-Za-z0-9_]+)"', s[body:end]))
            classes.append(dict(name=m.group(1), folder=folder, file=rel, src=s, start=m.start(), body=body, end=end,
                                declared=declared, bases=clean(bases), summary=summary_before(s, m.start())))


def methods_of(c):
    s = c["src"]; out = []; pos = c["body"] + 1
    while len(out) < MAX_METHODS:
        m = DECL_RX.search(s, pos, c["end"])
        if not m: break
        name = m.group(1)
        par = s.index("(", m.start(1))
        j = skip_braces(s, par)
        k = j
        while k < c["end"] and s[k] in " \t\r\n": k += 1
        # constraint/base call tidak diperhitungkan; hanya method dengan badan { } atau =>
        if s.startswith("=>", k):
            e = k
            while e < c["end"] and s[e] != ";":
                if s[e] in "\"'$@" and s[e:e + 2] != "@":
                    try: e = skip_string(s, e); continue
                    except (IndexError, ValueError): pass
                if s[e] in "({[": e = skip_braces(s, e); continue
                e += 1
            end = e + 1
        elif s.startswith("{", k):
            end = skip_braces(s, k)
        else:
            pos = m.end(); continue
        code = s[m.start():end].strip("\n")
        out.append(dict(name=name, event=EVENT.get(name), summary=summary_before(s, m.start()),
                        code=code if len(code) <= MAX_METHOD_CHARS else code[:MAX_METHOD_CHARS] + "\n// … dipotong"))
        pos = end
    # batas total per kelas
    total = 0; kept = []
    for me in out:
        total += len(me["code"])
        if total > MAX_CLASS_CHARS: break
        kept.append(me)
    return kept


def kind_of(c):
    if c["folder"] == "Reports": return "Report"
    if c["folder"] == "Processes": return "Process"
    if "IFormAction<" in c["bases"]: return "FormAction"
    if IFACE_RX.search(c["bases"]): return "Hook"
    return "Service"


vault = []
class_acl = {}
for c in classes:
    body = c["src"][c["body"]:c["end"]]
    if len(body) < 60: continue
    cat = sorted(catalog_classes.get(c["name"], set()) | c["declared"])
    match = "any"
    if cat:
        dts = cat
    else:
        # DocType hanya disimpulkan dari literal string di kode: wajib Read pada SEMUA yang disebut (konservatif).
        dts = sorted({lit for lit in LITERAL_RX.findall(body) if lit in doctypes})
        match = "all"
    dts = [d for d in dts if d in doctypes] or dts
    restricted = {}
    for d in dts:
        info = doctypes.get(d)
        if not info: continue
        used = [f for f in info["restricted"] if re.search(r'"' + re.escape(f) + r'"', body)]
        if used: restricted[d] = {f: info["restricted"][f] for f in used}
    methods = methods_of(c)
    if not methods: continue
    entry = dict(
        id=f"{c['name']}", className=c["name"], kind=kind_of(c), file=os.path.basename(c["file"]),
        docTypes=dts, match=match if dts else "none", summary=c["summary"],
        restrictAdmin=sorted(d for d in dts if doctypes.get(d, {}).get("restrictAdmin")),
        restrictedFields=restricted,
        minPermLevel=max([lvl for fs in restricted.values() for lvl in fs.values()] or [0]),
        methods=methods)
    vault.append(entry)
    class_acl[c["name"]] = dict(docTypes=dts, match=match if dts else "none")

# ------------------------------------------------------------------------------------------------ manifest
def kb_files():
    """Path relatif KnowledgeBase → path file di docs/ (sesuai Link di Apps.Erp.csproj)."""
    out = {}
    for p in sorted(glob.glob(os.path.join(DOCS, "*.md"))): out[os.path.basename(p)] = p
    for p in sorted(glob.glob(os.path.join(DOCS, "guides", "*.md"))): out["guides/" + os.path.basename(p)] = p
    for p in sorted(glob.glob(os.path.join(OUT, "*.md"))): out["rules/" + os.path.basename(p)] = p
    return out


def shared_doctypes(path):
    m = re.search(r"^Dipakai oleh: (.+?)\.\s*$", open(path, encoding="utf-8").read(), re.M)
    if not m: return []
    return [d.strip() for d in m.group(1).split(",") if d.strip() in doctypes]


files = {}
for rel, path in kb_files().items():
    base = os.path.basename(rel)
    if rel.startswith("rules/"):
        if base.startswith("_shared-"):
            dts = shared_doctypes(path)
            files[rel] = dict(policy="doctype_any", docTypes=dts) if dts else dict(policy="roles_any", roles=ADMIN_ROLES)
        else:
            dt = base[:-3]
            files[rel] = dict(policy="doctype_any", docTypes=[dt])
    elif base in ADMIN_ONLY_DOCS:
        files[rel] = dict(policy="roles_any", roles=ADMIN_ROLES)
    else:
        files[rel] = dict(policy="public_authenticated")

manifest = dict(
    generatedBy="tools/generate_ai_knowledge.py",
    adminRoles=ADMIN_ROLES,
    files=files,
    classes=dict(sorted(class_acl.items())),
    xml=dict(excludedTypes=XML_EXCLUDED_TYPES, excludedNamespaceParts=XML_EXCLUDED_NAMESPACE_PARTS,
             frameworkPolicy="roles_any", unmappedAppsClassPolicy="roles_any"),
)
vault_doc = dict(generatedBy="tools/generate_ai_knowledge.py", entries=sorted(vault, key=lambda e: e["className"]))

outputs = {
    "knowledge-manifest.json": json.dumps(manifest, ensure_ascii=False, indent=1) + "\n",
    "logic-vault.json": json.dumps(vault_doc, ensure_ascii=False, indent=1) + "\n",
}

if "--check" in sys.argv:
    stale = [n for n, t in outputs.items()
             if not os.path.exists(os.path.join(OUT, n)) or open(os.path.join(OUT, n), encoding="utf-8").read() != t]
    if stale:
        print("Knowledge manifest/vault tidak sesuai kode. Jalankan: python3 tools/generate_ai_knowledge.py")
        for n in stale: print("  berubah:", n)
        sys.exit(1)
    print("manifest + vault sesuai kode"); sys.exit(0)

os.makedirs(OUT, exist_ok=True)
for n, t in outputs.items():
    open(os.path.join(OUT, n), "w", encoding="utf-8", newline="\n").write(t)
pol = {}
for f in files.values(): pol[f["policy"]] = pol.get(f["policy"], 0) + 1
print(f"manifest: {len(files)} file {pol}; {len(class_acl)} kelas; vault: {len(vault)} entri, "
      f"{sum(len(e['methods']) for e in vault)} method, {sum(1 for e in vault if e['minPermLevel'] > 0)} berfield permLevel>0, "
      f"{sum(1 for e in vault if e['restrictAdmin'])} restrictAdmin")
