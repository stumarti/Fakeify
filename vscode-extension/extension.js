// Fakeify for VS Code — runs the bundled `fakeify` command-line binary on the selection or the whole file.
const vscode = require('vscode');
const { spawn } = require('child_process');
const fs = require('fs');
const path = require('path');
const https = require('https');

// VS Code language id → fakeify format name. Anything else is auto-detected.
const LANGUAGE_FORMATS = {
  json: 'json', jsonc: 'json', jsonl: 'jsonl', ndjson: 'jsonl',
  xml: 'xml', xsl: 'xml', svg: 'xml', html: 'html',
  csv: 'csv', tsv: 'tsv',
  yaml: 'yaml', 'github-actions-workflow': 'yaml', dockercompose: 'yaml',
  ini: 'ini', toml: 'toml', properties: 'properties', dotenv: 'env', env: 'env',
  sql: 'sql', mysql: 'sql', postgres: 'sql', tsql: 'sql',
  markdown: 'md', http: 'http', log: 'text', plaintext: 'auto',
  javascript: 'js', typescript: 'js', javascriptreact: 'js', typescriptreact: 'js', python: 'python',
};

const DOCUMENT_EXTENSIONS = ['.pdf', '.docx', '.docm', '.xlsx', '.xlsm', '.pptx', '.pptm'];

/** @param {vscode.ExtensionContext} context */
function activate(context) {
  vscode.commands.executeCommand('setContext', 'fakeify.documentExtensions', DOCUMENT_EXTENSIONS);
  const output = vscode.window.createOutputChannel('Fakeify');
  const status = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 100);
  context.subscriptions.push(output, status);

  const register = (id, fn) => context.subscriptions.push(vscode.commands.registerCommand(id, async (...args) => {
    try { await fn(...args); }
    catch (err) {
      output.appendLine(String(err && err.stack || err));
      vscode.window.showErrorMessage(`Fakeify: ${err.message || err}`);
    }
  }));

  // Open a fake copy of the selection / file in a new untitled tab (works on read-only files too).
  register('fakeify.openCopy', async (uri) => {
    if (uri instanceof vscode.Uri && DOCUMENT_EXTENSIONS.includes(path.extname(uri.fsPath).toLowerCase())) {
      return vscode.commands.executeCommand('fakeify.fakeDocument', uri);
    }
    let text, languageId;
    if (uri instanceof vscode.Uri && (!vscode.window.activeTextEditor || vscode.window.activeTextEditor.document.uri.toString() !== uri.toString())) {
      const doc = await vscode.workspace.openTextDocument(uri);
      text = doc.getText(); languageId = doc.languageId;
    } else {
      const { editor, ranges, whole } = target();
      text = ranges.map(r => editor.document.getText(r)).join('\n');
      languageId = whole ? editor.document.languageId : null;
    }
    const result = await run(context, text, languageId);
    const doc = await vscode.workspace.openTextDocument({ content: result.output, language: languageId || guessLanguage(result.format) });
    await vscode.window.showTextDocument(doc, { viewColumn: vscode.ViewColumn.Beside, preview: false });
    report(status, result);
  });

  // Replace the selection (or the whole file) in place.
  register('fakeify.replace', async () => {
    const { editor, ranges, whole } = target();
    const results = [];
    for (const r of ranges) results.push(await run(context, editor.document.getText(r), whole ? editor.document.languageId : null));
    await editor.edit(edit => ranges.forEach((r, i) => edit.replace(r, results[i].output)));
    report(status, merge(results));
  });

  // Put a fake version of the selection / file on the clipboard.
  register('fakeify.copy', async () => {
    const { editor, ranges, whole } = target();
    const text = ranges.map(r => editor.document.getText(r)).join('\n');
    const result = await run(context, text, whole ? editor.document.languageId : null);
    await vscode.env.clipboard.writeText(result.output);
    report(status, result, 'copied to clipboard');
  });

  // Write "name (fake).pdf" next to a PDF, Word, Excel or PowerPoint file.
  register('fakeify.fakeDocument', async (uri) => {
    if (!(uri instanceof vscode.Uri)) {
      const picked = await vscode.window.showOpenDialog({
        canSelectMany: false, openLabel: 'Make fake copy',
        filters: { Documents: DOCUMENT_EXTENSIONS.map(e => e.slice(1)) },
      });
      if (!picked || picked.length === 0) return;
      uri = picked[0];
    }
    const src = uri.fsPath;
    const ext = path.extname(src);
    const out = path.join(path.dirname(src), `${path.basename(src, ext)} (fake)${ext}`);
    const result = await vscode.window.withProgress(
      { location: vscode.ProgressLocation.Notification, title: `Fakeify: making a fake copy of ${path.basename(src)}…` },
      () => runDocument(context, src, out));
    status.text = `$(sparkle) ${result.replaced} faked`;
    status.tooltip = result.summary;
    status.show();
    setTimeout(() => status.hide(), 6000);
    const warnings = (result.warnings || '').split('\n').filter(Boolean);
    const show = warnings.length ? vscode.window.showWarningMessage : vscode.window.showInformationMessage;
    const choice = await show(`Fakeify: wrote ${path.basename(out)}. ${result.summary}${warnings.length ? ' ' + warnings.join(' ') : ''}`, 'Open', 'Reveal in Explorer');
    if (choice === 'Open') await vscode.env.openExternal(vscode.Uri.file(out));
    else if (choice === 'Reveal in Explorer') await vscode.commands.executeCommand('revealFileInOS', vscode.Uri.file(out));
  });

  // Paste whatever is on the clipboard, fakeified.
  checkForUpdate(context).catch(() => { /* offline or private repo: stay quiet */ });

  register('fakeify.pasteFake', async () => {
    const editor = vscode.window.activeTextEditor;
    if (!editor) throw new Error('Open an editor to paste into.');
    const clip = await vscode.env.clipboard.readText();
    if (!clip.trim()) throw new Error('The clipboard is empty.');
    const result = await run(context, clip, null);
    await editor.edit(edit => editor.selections.forEach(sel => edit.replace(sel, result.output)));
    report(status, result);
  });
}

function target() {
  const editor = vscode.window.activeTextEditor;
  if (!editor) throw new Error('Open a file or select some text first.');
  const selected = editor.selections.filter(s => !s.isEmpty);
  if (selected.length > 0) return { editor, ranges: selected, whole: false };
  const doc = editor.document;
  const all = new vscode.Range(doc.positionAt(0), doc.positionAt(doc.getText().length));
  return { editor, ranges: [all], whole: true };
}

function cliPath(context) {
  const custom = vscode.workspace.getConfiguration('fakeify').get('cliPath');
  if (custom) return custom;
  const exe = path.join(context.extensionPath, 'bin', process.platform === 'win32' ? 'fakeify.exe' : 'fakeify');
  if (!fs.existsSync(exe)) {
    throw new Error(`The bundled fakeify binary is missing for ${process.platform}-${process.arch}. ` +
      'Install the .vsix built for your platform, or set "fakeify.cliPath".');
  }
  if (process.platform !== 'win32') {
    try { fs.chmodSync(exe, 0o755); } catch { /* read-only install; assume it is already executable */ }
  }
  return exe;
}

function run(context, text, languageId) {
  if (!text || !text.trim()) return Promise.reject(new Error('Nothing to fakeify — the selection is empty.'));
  const cfg = vscode.workspace.getConfiguration('fakeify');
  const args = ['--json'];
  const format = languageId ? LANGUAGE_FORMATS[languageId] : null;
  if (format && format !== 'auto') args.push('--format', format);
  const seed = cfg.get('seed');
  if (typeof seed === 'number') args.push('--seed', String(seed));
  if (cfg.get('consistentValues') === false) args.push('--no-consistent');
  if (cfg.get('preserveKeys') === false) args.push('--fake-keys');
  const level = cfg.get('level');
  if (typeof level === 'number' && level !== 3) args.push('--level', String(level));

  return new Promise((resolve, reject) => {
    const child = spawn(cliPath(context), args, { windowsHide: true });
    const out = [], err = [];
    child.stdout.on('data', d => out.push(d));
    child.stderr.on('data', d => err.push(d));
    child.on('error', reject);
    child.on('close', code => {
      const stdout = Buffer.concat(out).toString('utf8');
      let parsed = null;
      try { parsed = JSON.parse(stdout); } catch { /* handled below */ }
      if (parsed && parsed.error) return reject(new Error(parsed.error));
      if (code !== 0 || !parsed) return reject(new Error(Buffer.concat(err).toString('utf8').trim() || `fakeify exited with code ${code}`));
      // Keep the document's line endings.
      if (text.includes('\r\n') && !parsed.output.includes('\r\n')) parsed.output = parsed.output.replace(/\n/g, '\r\n');
      resolve(parsed);
    });
    child.stdin.end(text, 'utf8');
  });
}

function runDocument(context, src, out) {
  const cfg = vscode.workspace.getConfiguration('fakeify');
  const args = [src, '-o', out, '--json'];
  const seed = cfg.get('seed');
  if (typeof seed === 'number') args.push('--seed', String(seed));
  if (cfg.get('consistentValues') === false) args.push('--no-consistent');
  const level = cfg.get('level');
  if (typeof level === 'number' && level !== 3) args.push('--level', String(level));
  if (cfg.get('documents.watermark') === false) args.push('--no-watermark');
  if (cfg.get('documents.keepTotals') === false) args.push('--random-amounts');
  if (cfg.get('documents.removeImages') === true) args.push('--remove-images');
  return new Promise((resolve, reject) => {
    const child = spawn(cliPath(context), args, { windowsHide: true });
    const outBuf = [], err = [];
    child.stdout.on('data', d => outBuf.push(d));
    child.stderr.on('data', d => err.push(d));
    child.on('error', reject);
    child.on('close', code => {
      let parsed = null;
      try { parsed = JSON.parse(Buffer.concat(outBuf).toString('utf8')); } catch { /* handled below */ }
      if (parsed && parsed.error) return reject(new Error(parsed.error));
      if (code !== 0 || !parsed) return reject(new Error(Buffer.concat(err).toString('utf8').trim() || `fakeify exited with code ${code}`));
      resolve(parsed);
    });
  });
}

function merge(results) {
  return {
    formatName: [...new Set(results.map(r => r.formatName))].join(', '),
    replaced: results.reduce((n, r) => n + r.replaced, 0),
    warning: results.map(r => r.warning).filter(Boolean).join(' ') || null,
  };
}

function report(status, result, extra) {
  const msg = `Fakeify: ${result.formatName}, replaced ${result.replaced} value${result.replaced === 1 ? '' : 's'}${extra ? ' — ' + extra : ''}`;
  if (result.warning) vscode.window.showWarningMessage(`${msg}. ${result.warning}`);
  status.text = `$(sparkle) ${result.replaced} faked`;
  status.tooltip = msg;
  status.show();
  setTimeout(() => status.hide(), 6000);
}

function guessLanguage(format) {
  return ({ Json: 'json', JsonLines: 'json', Xml: 'xml', Html: 'html', Csv: 'csv', Tsv: 'tsv', Yaml: 'yaml',
    KeyValue: 'ini', Sql: 'sql', MarkdownTable: 'markdown', Http: 'http' })[format] || 'plaintext';
}

// Once a day: is there a newer published release? Only shows a notice; installing is up to the user.
async function checkForUpdate(context) {
  if (!vscode.workspace.getConfiguration('fakeify').get('checkForUpdates')) return;
  const last = context.globalState.get('fakeify.lastUpdateCheck', 0);
  if (Date.now() - last < 20 * 60 * 60 * 1000) return;
  await context.globalState.update('fakeify.lastUpdateCheck', Date.now());

  const release = await new Promise((resolve, reject) => {
    https.get('https://api.github.com/repos/stumarti/Fakeify/releases/latest',
      { headers: { 'User-Agent': 'fakeify-vscode', Accept: 'application/vnd.github+json' }, timeout: 10000 }, res => {
        if (res.statusCode !== 200) { res.resume(); return reject(new Error(String(res.statusCode))); }
        let data = '';
        res.on('data', d => { data += d; });
        res.on('end', () => { try { resolve(JSON.parse(data)); } catch (e) { reject(e); } });
      }).on('error', reject).on('timeout', function () { this.destroy(new Error('timeout')); });
  });
  if (!release || release.draft || release.prerelease) return;
  const latest = String(release.tag_name || '').replace(/^v/i, '');
  const current = context.extension.packageJSON.version;
  if (!newer(latest, current) || context.globalState.get('fakeify.skippedVersion') === latest) return;

  const pick = await vscode.window.showInformationMessage(
    `Fakeify ${latest} is available (you have ${current}).`, 'Download', 'Skip this version');
  if (pick === 'Download') vscode.env.openExternal(vscode.Uri.parse(release.html_url));
  else if (pick === 'Skip this version') await context.globalState.update('fakeify.skippedVersion', latest);
}

function newer(a, b) {
  const pa = a.split('.').map(Number), pb = b.split('.').map(Number);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const x = pa[i] || 0, y = pb[i] || 0;
    if (Number.isNaN(x) || Number.isNaN(y)) return false;
    if (x !== y) return x > y;
  }
  return false;
}

function deactivate() {}

module.exports = { activate, deactivate };
