namespace Fakeify.Proxy;

/// <summary>The upload page at /documents: pick a file, get a fake copy back.</summary>
internal static class DocumentsPage
{
    public static string Html(bool needsKey) => Template.Replace("__NEEDS_KEY__", needsKey ? "true" : "false");

    private const string Template = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Fakeify · Fake a document</title>
<style>
  :root { --ink:#1d2330; --muted:#5d6676; --line:#dde2ea; --bg:#f5f7fa; --card:#fff; --accent:#5b3fd6; --accent-ink:#fff; --warn:#8a5300; --warn-bg:#fff6e5; --ok:#176b3a; }
  * { box-sizing: border-box; }
  [hidden] { display: none !important; }
  body { margin:0; font:15px/1.5 "Segoe UI", system-ui, -apple-system, sans-serif; color:var(--ink); background:var(--bg); }
  main { max-width: 980px; margin: 0 auto; padding: 32px 20px 48px; }
  h1 { font-size: 24px; margin: 0 0 4px; }
  .lead { color: var(--muted); margin: 0 0 24px; }
  .card { background: var(--card); border: 1px solid var(--line); border-radius: 12px; padding: 20px; margin-bottom: 16px; }
  #drop { border: 2px dashed #b9c1ce; border-radius: 10px; padding: 34px 16px; text-align: center; cursor: pointer; transition: background .15s, border-color .15s; }
  #drop.over, #drop:hover { background: #f1eefc; border-color: var(--accent); }
  #drop strong { display:block; font-size: 17px; margin-bottom: 4px; }
  #drop span { color: var(--muted); }
  #file-name { margin-top: 10px; font-weight: 600; }
  .options { display:flex; flex-wrap: wrap; gap: 10px 28px; margin-top: 18px; align-items: center; }
  .options label { display:flex; gap: 8px; align-items: center; cursor: pointer; }
  select, input[type=password], input[type=text] { font: inherit; padding: 6px 8px; border: 1px solid var(--line); border-radius: 6px; background: #fff; }
  .row { display:flex; gap: 12px; align-items:center; margin-top: 18px; flex-wrap: wrap; }
  button { font: inherit; font-weight: 600; border: 0; border-radius: 8px; padding: 10px 18px; cursor: pointer; background: var(--accent); color: var(--accent-ink); }
  button.secondary { background: #e9e5fb; color: var(--accent); }
  button:disabled { opacity: .5; cursor: default; }
  #status { color: var(--muted); }
  #result { display:none; }
  .summary { font-weight: 600; color: var(--ok); margin: 0 0 8px; }
  .warn { background: var(--warn-bg); color: var(--warn); border-radius: 8px; padding: 8px 12px; margin: 6px 0; }
  .note { color: var(--muted); margin: 4px 0; }
  .cols { display:grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: 14px; }
  .cols h3 { font-size: 13px; text-transform: uppercase; letter-spacing: .04em; color: var(--muted); margin: 0 0 6px; }
  pre { margin:0; background:#fafbfc; border:1px solid var(--line); border-radius:8px; padding:12px; height: 420px; overflow:auto; font: 12.5px/1.45 Consolas, "Cascadia Mono", monospace; white-space: pre-wrap; word-break: break-word; }
  mark { background: #ffe7a3; color: inherit; border-radius: 2px; }
  .privacy { color: var(--muted); font-size: 13px; }
  @media (max-width: 720px) { .cols { grid-template-columns: 1fr; } }
</style>
</head>
<body>
<main>
  <h1>Fake a document</h1>
  <p class="lead">Upload a PDF, Word, Excel or PowerPoint file and download a copy with fake names, numbers, IBANs, card numbers, addresses and dates. Layout and formatting stay the same.</p>

  <div class="card">
    <div id="drop" tabindex="0" role="button" aria-label="Choose a file">
      <strong>Drop a file here, or click to choose one</strong>
      <span>.pdf · .docx · .xlsx · .pptx</span>
      <div id="file-name"></div>
    </div>
    <input id="file" type="file" accept=".pdf,.docx,.docm,.xlsx,.xlsm,.pptx,.pptm" hidden>

    <div class="options">
      <label><input type="checkbox" id="watermark" checked> Mark as FAKE DATA</label>
      <label><input type="checkbox" id="totals" checked> Keep totals adding up</label>
      <label><input type="checkbox" id="images"> Remove pictures</label>
      <label>Aggressiveness
        <select id="level">
          <option value="1">1 · Light</option><option value="2">2 · Gentle</option>
          <option value="3" selected>3 · Balanced</option><option value="4">4 · Aggressive</option><option value="5">5 · Maximum</option>
        </select>
      </label>
      <label id="key-row" hidden>API key <input type="password" id="key" autocomplete="off" size="16"></label>
      <label id="pw-row" hidden>PDF password <input type="password" id="pw" autocomplete="off" size="12"></label>
    </div>

    <div class="row">
      <button id="go" disabled>Make fake copy</button>
      <span id="status"></span>
    </div>
  </div>

  <div class="card" id="result">
    <p class="summary" id="summary"></p>
    <div id="warnings"></div>
    <div class="row" style="margin-top:8px">
      <button id="download">Download fake copy</button>
      <button class="secondary" id="again">Make another fake copy</button>
    </div>
    <div class="cols">
      <div><h3>Original text</h3><pre id="orig"></pre></div>
      <div><h3>Fake copy (read back from the file)</h3><pre id="fake"></pre></div>
    </div>
  </div>

  <p class="privacy">The file is processed by this Fakeify server in memory and is not stored. Check the copy before you share it: pictures, scans and unusual layouts can still hold real details.</p>
</main>
<script>
(() => {
  const needsKey = __NEEDS_KEY__;
  const $ = id => document.getElementById(id);
  const params = new URLSearchParams(location.search);
  if (needsKey) { $("key-row").hidden = false; $("key").value = params.get("key") || sessionStorageGet("fakeify-key"); }
  let file = null, blobUrl = null, outName = "";

  function sessionStorageGet(k) { try { return sessionStorage.getItem(k) || ""; } catch { return ""; } }
  function sessionStorageSet(k, v) { try { sessionStorage.setItem(k, v); } catch {} }

  function pick(f) {
    if (!f) return;
    file = f;
    $("file-name").textContent = f.name + " (" + Math.max(1, Math.round(f.size / 1024)) + " KB)";
    $("go").disabled = false;
    $("pw-row").hidden = !/\.pdf$/i.test(f.name);
    $("status").textContent = "";
  }
  const drop = $("drop");
  drop.addEventListener("click", () => $("file").click());
  drop.addEventListener("keydown", e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); $("file").click(); } });
  $("file").addEventListener("change", e => pick(e.target.files[0]));
  ["dragenter", "dragover"].forEach(t => drop.addEventListener(t, e => { e.preventDefault(); drop.classList.add("over"); }));
  ["dragleave", "drop"].forEach(t => drop.addEventListener(t, e => { e.preventDefault(); drop.classList.remove("over"); }));
  drop.addEventListener("drop", e => pick(e.dataTransfer.files[0]));

  function esc(s) { return s.replace(/[&<>]/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" }[c])); }

  // Highlight the words of the fake text that are not in the original (and the other way round).
  function highlight(a, b) {
    const words = s => s.split(/(\s+)/);
    const wa = words(a), wb = words(b);
    const n = wa.length, m = wb.length;
    if (n * m > 4e6) return [esc(a), esc(b)];
    const dp = Array.from({ length: n + 1 }, () => new Uint32Array(m + 1));
    for (let i = n - 1; i >= 0; i--) for (let j = m - 1; j >= 0; j--)
      dp[i][j] = wa[i] === wb[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
    let i = 0, j = 0, ra = "", rb = "";
    while (i < n || j < m) {
      if (i < n && j < m && wa[i] === wb[j]) { ra += esc(wa[i]); rb += esc(wb[j]); i++; j++; }
      else if (j < m && (i >= n || dp[i][j + 1] >= dp[i + 1][j])) { rb += /^\s+$/.test(wb[j]) ? esc(wb[j]) : "<mark>" + esc(wb[j]) + "</mark>"; j++; }
      else { ra += /^\s+$/.test(wa[i]) ? esc(wa[i]) : "<mark>" + esc(wa[i]) + "</mark>"; i++; }
    }
    return [ra, rb];
  }

  $("go").addEventListener("click", async () => {
    if (!file) return;
    $("go").disabled = true;
    $("status").textContent = "Working…";
    const q = new URLSearchParams({ name: file.name, envelope: "json", level: $("level").value,
      watermark: $("watermark").checked ? "1" : "0", amounts: $("totals").checked ? "scale" : "random", removeImages: $("images").checked ? "1" : "0" });
    const headers = { "Content-Type": "application/octet-stream" };
    if (needsKey) { headers["X-Fakeify-Key"] = $("key").value; sessionStorageSet("fakeify-key", $("key").value); }
    if ($("pw").value) headers["X-Fakeify-Password"] = $("pw").value;
    try {
      const resp = await fetch("fakeify/file?" + q, { method: "POST", headers, body: file });
      const text = await resp.text();
      let data; try { data = JSON.parse(text); } catch { throw new Error(text || resp.statusText); }
      if (!resp.ok || data.error) throw new Error(data.error || resp.statusText);
      const bytes = Uint8Array.from(atob(data.data), c => c.charCodeAt(0));
      if (blobUrl) URL.revokeObjectURL(blobUrl);
      blobUrl = URL.createObjectURL(new Blob([bytes], { type: data.contentType }));
      outName = data.fileName;
      $("summary").textContent = data.summary;
      $("warnings").innerHTML = (data.warnings || []).map(w => '<div class="warn">' + esc(w) + "</div>").join("")
        + (data.notes || []).map(w => '<div class="note">' + esc(w) + "</div>").join("");
      const [ho, hf] = highlight(data.originalText || "", data.text || "");
      $("orig").innerHTML = ho; $("fake").innerHTML = hf;
      $("result").style.display = "block";
      $("status").textContent = "";
      $("download").textContent = "Download " + outName;
      $("result").scrollIntoView({ behavior: "smooth", block: "start" });
    } catch (e) {
      $("status").textContent = "Could not fake the file: " + e.message;
    } finally {
      $("go").disabled = false;
    }
  });

  $("download").addEventListener("click", () => {
    if (!blobUrl) return;
    const a = document.createElement("a");
    a.href = blobUrl; a.download = outName; document.body.appendChild(a); a.click(); a.remove();
  });
  $("again").addEventListener("click", () => { $("result").style.display = "none"; file = null; $("file-name").textContent = ""; $("go").disabled = true; $("file").value = ""; window.scrollTo({ top: 0, behavior: "smooth" }); });
})();
</script>
</body>
</html>
""";
}
