namespace Framework.Web.OpenApi;

/// <summary>
/// The /api-docs page: a self-contained API explorer (no CDN, works offline and under the app's CSP) that reads
/// the OpenAPI document and sends requests with a bearer token or, for reads, the browser session.
/// </summary>
public static class ApiExplorerPage
{
    public static string Html(string documentPath) => Template.Replace("__SPEC_URL__", documentPath, StringComparison.Ordinal);

    private const string Template = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>FrogFrame API explorer</title>
<style>
  :root { --bg:#f7f7f5; --panel:#fff; --line:#e3e3df; --text:#1d1d1b; --muted:#6b6b66; --accent:#2f6f4e;
          --get:#2b6cb0; --post:#2f855a; --patch:#b7791f; --put:#6b46c1; --delete:#c53030; }
  * { box-sizing:border-box; }
  body { margin:0; font:14px/1.45 system-ui,-apple-system,"Segoe UI",sans-serif; color:var(--text); background:var(--bg); }
  header { display:flex; flex-wrap:wrap; gap:12px; align-items:center; padding:10px 16px; background:var(--panel); border-bottom:1px solid var(--line); }
  header h1 { font-size:16px; margin:0 12px 0 0; }
  header .grow { flex:1; }
  input, select, textarea, button { font:inherit; }
  input, select, textarea { border:1px solid var(--line); border-radius:6px; padding:5px 8px; background:#fff; }
  button { border:1px solid var(--accent); background:var(--accent); color:#fff; border-radius:6px; padding:5px 12px; cursor:pointer; }
  button.secondary { background:#fff; color:var(--accent); }
  a { color:var(--accent); }
  main { display:grid; grid-template-columns:minmax(260px, 340px) 1fr; align-items:start; }
  nav { border-right:1px solid var(--line); background:var(--panel); overflow:auto; max-height:100vh; position:sticky; top:0; }
  nav .filter { padding:10px; border-bottom:1px solid var(--line); }
  nav .filter input { width:100%; }
  nav h3 { font-size:12px; text-transform:uppercase; letter-spacing:.04em; color:var(--muted); margin:14px 12px 4px; }
  nav .op { display:flex; gap:8px; align-items:baseline; padding:4px 12px; cursor:pointer; border-left:3px solid transparent; }
  nav .op:hover, nav .op.active { background:#f0f4f1; border-left-color:var(--accent); }
  nav .op .path { font-family:ui-monospace,Menlo,Consolas,monospace; font-size:12px; word-break:break-all; }
  .m { font:600 11px ui-monospace,Menlo,Consolas,monospace; min-width:52px; text-transform:uppercase; }
  .m.get{color:var(--get)} .m.post{color:var(--post)} .m.patch{color:var(--patch)} .m.put{color:var(--put)} .m.delete{color:var(--delete)}
  section#detail { padding:18px 24px; overflow:auto; }
  .card { background:var(--panel); border:1px solid var(--line); border-radius:8px; padding:14px 16px; margin-bottom:14px; }
  .card h2 { margin:0 0 6px; font-size:18px; }
  .route { font:13px ui-monospace,Menlo,Consolas,monospace; }
  .desc { white-space:pre-wrap; color:#33332f; }
  .muted { color:var(--muted); }
  table.params { width:100%; border-collapse:collapse; }
  table.params td { padding:6px 4px; border-top:1px solid var(--line); vertical-align:top; }
  table.params td:first-child { width:30%; }
  table.params input, table.params select { width:100%; }
  textarea { width:100%; min-height:160px; font:12px ui-monospace,Menlo,Consolas,monospace; }
  pre { background:#1e1e1c; color:#eaeae4; padding:12px; border-radius:6px; overflow:auto; max-height:480px; font-size:12px; margin:0; }
  .status { font-weight:600; }
  .status.ok { color:var(--post); } .status.err { color:var(--delete); }
  .badge { display:inline-block; font-size:11px; padding:1px 6px; border-radius:10px; background:#eef2ee; color:var(--accent); margin-left:6px; }
  .req { color:var(--delete); }
  @media (max-width: 800px) { main { grid-template-columns:1fr; } nav { position:static; max-height:40vh; } }
</style>
</head>
<body>
<header>
  <h1>FrogFrame API</h1>
  <label>DocTypes <select id="doctypes" title="Add typed paths and schemas for a DocType"><option value="">(generic)</option><option value="*">all</option></select></label>
  <span class="grow"></span>
  <span id="authState" class="muted">Browser session (reads only)</span>
  <input id="user" placeholder="user" size="10" autocomplete="username">
  <input id="password" placeholder="password" type="password" size="10" autocomplete="current-password">
  <button id="signin" class="secondary" type="button">Get token</button>
  <input id="token" placeholder="Bearer token or ApiKey …" size="18">
  <a id="specLink" href="__SPEC_URL__" target="_blank" rel="noopener">openapi.json</a>
</header>
<main>
  <nav><div class="filter"><input id="filter" placeholder="Filter operations…"></div><div id="ops"></div></nav>
  <section id="detail"><div class="card"><h2>API explorer</h2><p class="muted" id="intro">Loading the API description…</p></div></section>
</main>
<script>
(() => {
  "use strict";
  const specBase = "__SPEC_URL__";
  let spec = null, current = null;
  const $ = id => document.getElementById(id);
  const el = (tag, attrs = {}, ...children) => {
    const e = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs)) {
      if (k === "class") e.className = v; else if (k === "text") e.textContent = v; else if (v !== undefined && v !== null) e.setAttribute(k, v);
    }
    for (const c of children) if (c !== null && c !== undefined) e.append(c instanceof Node ? c : document.createTextNode(String(c)));
    return e;
  };

  function resolve(schema, depth = 0) {
    if (!schema || depth > 8) return schema || {};
    if (schema.$ref) {
      const name = schema.$ref.split("/").pop();
      return resolve((spec.components.schemas || {})[name] || {}, depth + 1);
    }
    if (schema.allOf) {
      const merged = { type: "object", properties: {} };
      for (const part of schema.allOf) Object.assign(merged.properties, resolve(part, depth + 1).properties || {});
      return merged;
    }
    return schema;
  }

  function example(schema, depth = 0) {
    const s = resolve(schema);
    if (depth > 4) return null;
    if (s.example !== undefined) return s.example;
    if (s.enum && s.enum.length) return s.enum[0];
    switch (s.type) {
      case "object": {
        const out = {};
        for (const [k, v] of Object.entries(s.properties || {})) {
          const r = resolve(v);
          if (r.readOnly) continue;
          out[k] = example(v, depth + 1);
        }
        return out;
      }
      case "array": return [example(s.items || {}, depth + 1)].filter(x => x !== null);
      case "integer": case "number": return 0;
      case "boolean": return false;
      case "string": return s.format === "date" ? new Date().toISOString().slice(0, 10) : s.format === "date-time" ? new Date().toISOString() : "";
      default: return null;
    }
  }

  async function loadSpec(doctypes) {
    const url = doctypes ? `${specBase}?doctypes=${encodeURIComponent(doctypes)}` : specBase;
    $("specLink").href = url;
    const res = await fetch(url, { credentials: "same-origin", headers: authHeaders() });
    if (!res.ok) { $("intro").textContent = `Could not load the API description (HTTP ${res.status}). Sign in first.`; return; }
    spec = await res.json();
    if ($("doctypes").options.length <= 2) {
      const list = spec.paths["/api/data/{doctype}"]?.get?.parameters?.find(p => p.name === "doctype")?.schema?.enum || [];
      for (const name of list) $("doctypes").append(el("option", { value: name, text: name }));
    }
    renderNav();
    if (!current) showIntro();
  }

  function operations() {
    const ops = [];
    for (const [path, item] of Object.entries(spec.paths || {}))
      for (const [method, op] of Object.entries(item))
        if (["get", "post", "put", "patch", "delete"].includes(method)) ops.push({ path, method, op, tag: (op.tags || ["Other"])[0] });
    return ops;
  }

  function renderNav() {
    const q = $("filter").value.trim().toLowerCase();
    const box = $("ops"); box.replaceChildren();
    const groups = new Map();
    const order = (spec.tags || []).map(t => t.name);
    for (const o of operations()) {
      if (q && !(`${o.method} ${o.path} ${o.op.summary || ""}`.toLowerCase().includes(q))) continue;
      if (!groups.has(o.tag)) groups.set(o.tag, []);
      groups.get(o.tag).push(o);
    }
    const tags = [...groups.keys()].sort((a, b) => ((order.indexOf(a) + 1) || 999) - ((order.indexOf(b) + 1) || 999) || a.localeCompare(b));
    for (const tag of tags) {
      box.append(el("h3", { text: tag }));
      for (const o of groups.get(tag)) {
        const row = el("div", { class: "op", title: o.op.summary || "" }, el("span", { class: `m ${o.method}`, text: o.method }), el("span", { class: "path", text: o.path }));
        if (current && current.path === o.path && current.method === o.method) row.classList.add("active");
        row.addEventListener("click", () => { current = o; renderNav(); renderDetail(o); });
        box.append(row);
      }
    }
  }

  function showIntro() {
    const info = spec.info || {};
    $("detail").replaceChildren(el("div", { class: "card" },
      el("h2", { text: `${info.title || "API"} ${info.version || ""}` }),
      el("p", { class: "desc", text: info.description || "" }),
      el("p", { class: "muted", text: "Pick an operation on the left. Reads work with your browser session; changes need a bearer token (Get token) or an API key." })));
  }

  function renderDetail(o) {
    const op = o.op;
    const card = el("div", { class: "card" },
      el("h2", {}, el("span", { class: `m ${o.method}`, text: o.method }), " ", el("span", { class: "route", text: o.path })),
      el("div", { text: op.summary || "" }));
    if (op.description) card.append(el("p", { class: "desc", text: op.description }));
    if (op.security && op.security.length === 0) card.append(el("span", { class: "badge", text: "no sign-in" }));

    const inputs = [];
    const params = op.parameters || [];
    if (params.length) {
      const table = el("table", { class: "params" });
      for (const p of params) {
        const schema = resolve(p.schema || {});
        let input;
        if (schema.enum) {
          input = el("select");
          if (!p.required) input.append(el("option", { value: "", text: "" }));
          for (const v of schema.enum) input.append(el("option", { value: v, text: v }));
        } else input = el("input", { placeholder: schema.type || "" });
        inputs.push({ p, input });
        table.append(el("tr", {},
          el("td", {}, el("strong", { text: p.name }), p.required ? el("span", { class: "req", text: " *" }) : null, el("div", { class: "muted", text: p.in })),
          el("td", {}, input, p.description ? el("div", { class: "muted", text: p.description }) : null)));
      }
      card.append(el("h3", { text: "Parameters" }), table);
    }

    let body = null;
    const content = op.requestBody?.content || {};
    if (content["application/json"]) {
      body = el("textarea", { spellcheck: "false" });
      body.value = JSON.stringify(example(content["application/json"].schema || {}), null, 2);
      card.append(el("h3", { text: "Body (JSON)" }), body);
    } else if (content["multipart/form-data"]) {
      body = el("input", { type: "file" });
      card.append(el("h3", { text: "File" }), body);
    }

    const result = el("div");
    const send = el("button", { type: "button", text: "Send request" });
    send.addEventListener("click", () => execute(o, inputs, body, result));
    card.append(el("p", {}, send), result);
    $("detail").replaceChildren(card);
  }

  function authHeaders() {
    const t = $("token").value.trim();
    if (!t) return {};
    return { Authorization: /^(Bearer|ApiKey)\s/i.test(t) ? t : `Bearer ${t}` };
  }

  async function execute(o, inputs, body, result) {
    let path = o.path;
    const query = new URLSearchParams();
    const headers = { ...authHeaders(), Accept: "application/json, application/problem+json, */*" };
    for (const { p, input } of inputs) {
      const v = input.value;
      if (!v) { if (p.required) { result.replaceChildren(el("p", { class: "status err", text: `${p.name} is required` })); return; } continue; }
      if (p.in === "path") path = path.replace(`{${p.name}}`, encodeURIComponent(v));
      else if (p.in === "query") query.append(p.name, v);
      else if (p.in === "header") headers[p.name] = p.name.toLowerCase() === "if-match" && !v.startsWith('"') ? `"${v}"` : v;
    }
    const init = { method: o.method.toUpperCase(), headers, credentials: "same-origin" };
    if (body && body.tagName === "TEXTAREA" && body.value.trim()) {
      try { JSON.parse(body.value); } catch (e) { result.replaceChildren(el("p", { class: "status err", text: `Body is not valid JSON: ${e.message}` })); return; }
      headers["Content-Type"] = "application/json"; init.body = body.value;
    } else if (body && body.type === "file" && body.files.length) {
      const form = new FormData(); form.append("file", body.files[0]); init.body = form;
    }
    const url = path + (query.toString() ? `?${query}` : "");
    const started = performance.now();
    result.replaceChildren(el("p", { class: "muted", text: `${init.method} ${url} …` }));
    try {
      const res = await fetch(url, init);
      const ms = Math.round(performance.now() - started);
      const type = res.headers.get("content-type") || "";
      let text;
      if (type.includes("json")) { const raw = await res.text(); try { text = JSON.stringify(JSON.parse(raw), null, 2); } catch { text = raw; } }
      else if (type.startsWith("text/")) text = await res.text();
      else { const blob = await res.blob(); text = `(${type || "binary"}, ${blob.size} bytes)`; }
      const shown = ["etag", "location", "retry-after", "x-cache"].map(h => res.headers.get(h) ? `${h}: ${res.headers.get(h)}` : null).filter(Boolean);
      result.replaceChildren(
        el("p", {}, el("span", { class: `status ${res.ok ? "ok" : "err"}`, text: `${res.status} ${res.statusText}` }), el("span", { class: "muted", text: `  ${ms} ms  ${init.method} ${url}` })),
        shown.length ? el("p", { class: "muted", text: shown.join("   ") }) : "",
        el("pre", { text: text || "(empty)" }));
      if (o.path === "/api/auth/login" && res.ok) { try { const t = JSON.parse(text).accessToken; if (t) setToken(t); } catch { } }
    } catch (e) {
      result.replaceChildren(el("p", { class: "status err", text: `Request failed: ${e.message}` }));
    }
  }

  function setToken(t) {
    $("token").value = t;
    $("authState").textContent = "Bearer token set (expires after 1 hour)";
  }

  $("signin").addEventListener("click", async () => {
    const res = await fetch("/api/auth/login", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ userName: $("user").value, password: $("password").value }) });
    const data = await res.json().catch(() => ({}));
    $("password").value = "";
    if (res.ok && data.accessToken) setToken(data.accessToken);
    else $("authState").textContent = `Sign-in failed (${res.status}${data.title ? ": " + data.title : ""})`;
  });
  $("token").addEventListener("change", () => { $("authState").textContent = $("token").value ? "Token set" : "Browser session (reads only)"; });
  $("filter").addEventListener("input", () => spec && renderNav());
  $("doctypes").addEventListener("change", () => loadSpec($("doctypes").value));
  loadSpec("");
})();
</script>
</body>
</html>
""";
}
