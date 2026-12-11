import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { applyAll, applySelected, collectPreview, describeChange, mergeUnknown, performerName, shortPath, splitList } from "./pathparser.js";
import "./style.css";

const { useEffect, useRef, useState } = React;
const base = "/api/extensions/io.github.crookedduck.path-parser";

async function call(path, method = "GET", data, signal) {
  const response = await extensionFetch(base + path, {
    method, signal, timeoutMs: 120_000,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    const message = (await response.text()).trim();
    throw new Error(`${method} ${path} returned ${response.status}${message ? ` (${message.slice(0, 250)})` : ""}`);
  }
  return response.status === 204 ? null : response.json();
}

const post = (path, body) => call(path, "POST", body);

function Check({ label, hint, checked, onChange, disabled }) {
  return <label className="pp-check">
    <input type="checkbox" checked={!!checked} disabled={disabled} onChange={event => onChange(event.target.checked)} />
    <span>{label}{hint && <small>{hint}</small>}</span>
  </label>;
}


const scopes = [["both", "Folders and file names"], ["folders", "Folders"], ["files", "File names"]];

function RulesEditor({ rules, setRules, splitCase, setSplitCase, splitDashes, setSplitDashes, busy }) {
  const update = (index, patch) => setRules(rules.map((rule, at) => at === index ? { ...rule, ...patch } : rule));
  const move = (index, by) => {
    const next = [...rules];
    const [rule] = next.splice(index, 1);
    next.splice(index + by, 0, rule);
    setRules(next);
  };
  // A new rule goes just above the built-in detection, which would otherwise read every name first.
  const addRule = () => {
    const at = rules.findIndex(rule => rule.builtIn);
    const next = [...rules];
    next.splice(at < 0 ? next.length : at, 0, { pattern: "", appliesTo: "both", enabled: true, builtIn: false });
    setRules(next);
  };
  return <>
    <h3>Parsing rules</h3>
    <p>Each folder name and file name is checked against these rules from top to bottom. The first one that matches the whole name decides what is read from it.
      <b> Built-in detection</b> reads any name: it finds dates, known studios and performers anywhere and keeps the rest as the title, so rules below it are only reached for names it is not set to read.
      Tokens: <code>{"{title}"}</code> <code>{"{date}"}</code> <code>{"{studio}"}</code> <code>{"{performer}"}</code> (as often as needed) and <code>{"{ignore}"}</code>.
      Spaces, <code>_</code>, <code>.</code> and <code>-</code> in a rule match any of them. A rule only counts when its <code>{"{studio}"}</code> and <code>{"{performer}"}</code> are names Cove knows; otherwise the next rule is tried. Start a rule with <code>re:</code> to write a regular expression with named groups instead.</p>
    {rules.length > 0 && <ol className="pp-rules">{rules.map((rule, index) => <li key={index}>
      <input type="checkbox" aria-label="Use this rule" checked={rule.enabled} disabled={busy} onChange={event => update(index, { enabled: event.target.checked })} />
      {rule.builtIn
        ? <span className="pp-pattern pp-builtin">Built-in detection</span>
        : <input className="pp-pattern" value={rule.pattern} disabled={busy} placeholder="{date} {studio} - {title}"
          onChange={event => update(index, { pattern: event.target.value })} />}
      <select value={rule.appliesTo} disabled={busy} onChange={event => update(index, { appliesTo: event.target.value })}>
        {scopes.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
      </select>
      <button type="button" aria-label="Move up" disabled={busy || index === 0} onClick={() => move(index, -1)}>↑</button>
      <button type="button" aria-label="Move down" disabled={busy || index === rules.length - 1} onClick={() => move(index, 1)}>↓</button>
      <button type="button" aria-label="Remove rule" disabled={busy || rule.builtIn} title={rule.builtIn ? "Switch it off instead" : undefined}
        onClick={() => setRules(rules.filter((_, at) => at !== index))}>✕</button>
    </li>)}</ol>}
    <div className="pp-tools">
      <button type="button" disabled={busy} onClick={addRule}>Add rule</button>
    </div>
    <div className="pp-checks">
      <Check label="Split words at capital letters" hint="PascalCase → Pascal Case, camelCase → camel Case" checked={splitCase} disabled={busy} onChange={setSplitCase} />
      <Check label="Split dashed words and capitalise them" hint="dashed-name-string → Dashed Name String" checked={splitDashes} disabled={busy} onChange={setSplitDashes} />
    </div>
    <p><small>Names are always matched to Cove's performers and studios without spaces, case or dashes, so “AnnaMaria”, “anna-maria” and “Anna Maria” all find Anna Maria. The two options above change how titles are written.</small></p>
  </>;
}

function TestBox({ draft, rules, busy }) {
  const [path, setPath] = useState("");
  const [kind, setKind] = useState("image");
  const [result, setResult] = useState(null);
  const [error, setError] = useState("");

  async function test() {
    setError("");
    setResult(null);
    try {
      setResult(await call("/test", "POST", { path, kind, options: draft() }));
    } catch (failure) {
      setError(failure.message);
    }
  }

  const ruleName = index => index == null ? "no rule" : rules[index]?.builtIn ? `built-in (${index + 1})` : `rule ${index + 1}`;
  return <>
    <h3>Try a path</h3>
    <p>Paste a full path to see what the rules above read from it, before you save.</p>
    <div className="pp-tools">
      <input className="pp-pattern" value={path} disabled={busy} placeholder="/pics/performers/anna-maria/2021-05-03 Sunset Studios - Beach Day/IMG_0001.jpg"
        onChange={event => setPath(event.target.value)} onKeyDown={event => { if (event.key === "Enter") test(); }} />
      <select value={kind} disabled={busy} onChange={event => setKind(event.target.value)}>
        <option value="image">Image</option>
        <option value="gallery">Gallery folder</option>
      </select>
      <button type="button" disabled={busy || !path.trim()} onClick={test}>Test</button>
    </div>
    {error && <p role="alert">{error}</p>}
    {result && !result.located && <p role="status">This path is not below a performers folder, so it would be left alone.</p>}
    {result?.located && <div className="pp-test">
      <dl>
        <dt>Title</dt><dd>{result.title ?? "—"}</dd>
        <dt>Date</dt><dd>{result.date ?? "—"}</dd>
        <dt>Studio</dt><dd>{result.studio ?? "—"}</dd>
        <dt>Performers</dt><dd>{result.performers.length ? result.performers.join(", ") : "—"}
          {result.unknownPerformer && <small> (Cove has no performer for the folder “{result.unknownPerformer}”)</small>}</dd>
      </dl>
      <table>
        <thead><tr><th>Name</th><th>Read by</th><th>Title</th><th>Date</th><th>Studio</th><th>Performers</th></tr></thead>
        <tbody>{result.segments.map((segment, index) => <tr key={index}>
          <td>{segment.text}</td><td>{ruleName(segment.rule)}</td><td>{segment.title ?? ""}</td>
          <td>{segment.date ?? ""}</td><td>{segment.studio ?? ""}</td><td>{segment.performers.join(", ")}</td>
        </tr>)}</tbody>
      </table>
      <small>Nearest first. The date and studio come from the first name that has one.</small>
    </div>}
  </>;
}

function Settings({ options, setOptions, busy, onSaved }) {
  const [roots, setRoots] = useState(options.performerRoots.join(", "));
  const [ignored, setIgnored] = useState(options.ignoredWords.join(", "));
  const [state, setState] = useState("");
  const set = (key, value) => setOptions({ ...options, [key]: value });
  const draft = () => ({ ...options, performerRoots: splitList(roots), ignoredWords: splitList(ignored) });

  async function save() {
    setState("Saving…");
    try {
      const saved = await call("/options", "PUT", draft());
      setOptions(saved);
      setRoots(saved.performerRoots.join(", "));
      setIgnored(saved.ignoredWords.join(", "));
      setState("Saved.");
      onSaved?.();
    } catch (failure) {
      setState(failure.message);
    }
  }

  return <section className="pp-card">
    <h3>Where to look</h3>
    <p>Images and galleries in <code>…/{splitList(roots)[0] ?? "performers"}/PERFORMER/…</code> are read. The performer folder names the performer.
      Any folder below it, and the file name, may hold a date, a studio, other performers and the gallery name, in any order.</p>
    <div className="pp-grid">
      <label>Performer folders <input value={roots} disabled={busy} onChange={event => setRoots(event.target.value)} placeholder="performers" /></label>
      <label>Skip folders holding <input value={options.noScanFile} disabled={busy} onChange={event => set("noScanFile", event.target.value)} placeholder=".noscan" /></label>
      <label className="pp-wide">Words to drop from titles <input value={ignored} disabled={busy} onChange={event => setIgnored(event.target.value)} placeholder="imageset, web-dl" /></label>
    </div>
    <RulesEditor rules={options.rules} setRules={rules => set("rules", rules)}
      splitCase={options.splitCase} setSplitCase={value => set("splitCase", value)}
      splitDashes={options.splitDashes} setSplitDashes={value => set("splitDashes", value)} busy={busy} />
    <TestBox draft={draft} rules={options.rules} busy={busy} />
    <h3>What to fill in</h3>
    <div className="pp-checks">
      <Check label="Images" checked={options.images} disabled={busy} onChange={value => set("images", value)} />
      <Check label="Galleries" checked={options.galleries} disabled={busy} onChange={value => set("galleries", value)} />
      <Check label="Title" hint="Galleries from their folder name" checked={options.setTitle} disabled={busy} onChange={value => set("setTitle", value)} />
      <Check label="Date" checked={options.setDate} disabled={busy} onChange={value => set("setDate", value)} />
      <Check label="Studio" hint="Only studios already in Cove" checked={options.setStudio} disabled={busy} onChange={value => set("setStudio", value)} />
      <Check label="Performers" hint="Added, never removed" checked={options.setPerformers} disabled={busy} onChange={value => set("setPerformers", value)} />
      <Check label="Image titles from file names" hint="Camera names like IMG_1234 are skipped" checked={options.imageTitles} disabled={busy} onChange={value => set("imageTitles", value)} />
      <Check label="Replace values already set" hint="Otherwise only empty fields are filled" checked={options.overwrite} disabled={busy} onChange={value => set("overwrite", value)} />
      <Check label="Skip items marked organized" checked={options.skipOrganized} disabled={busy} onChange={value => set("skipOrganized", value)} />
      <Check label="Fill in new items after each scan" checked={options.autoOnScan} disabled={busy} onChange={value => set("autoOnScan", value)} />
    </div>
    <div className="pp-tools">
      <button type="button" disabled={busy} onClick={save}>Save settings</button>
      {state && <span role="status">{state}</span>}
    </div>
  </section>;
}

function UnknownPerformers({ entries, busy, onCreated }) {
  const [created, setCreated] = useState(new Set());
  const [error, setError] = useState("");
  if (!entries.length) return null;

  async function create(folder) {
    const name = performerName(folder);
    setError("");
    try {
      const response = await extensionFetch("/api/performers", {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ name }),
      });
      if (!response.ok) throw new Error(`Creating ${name} returned ${response.status}`);
      setCreated(new Set([...created, folder]));
      onCreated?.();
    } catch (failure) {
      setError(failure.message);
    }
  }

  return <section className="pp-card">
    <h3>Performer folders Cove does not know</h3>
    <p>Add these performers (or an alias on an existing one) and preview again to link their images.</p>
    <ul className="pp-unknown">{entries.map(entry => <li key={entry.name}>
      <span>{entry.name} <small>{entry.count} items</small></span>
      {created.has(entry.name) ? <small>Created {performerName(entry.name)}</small>
        : <button type="button" disabled={busy} onClick={() => create(entry.name)}>Create “{performerName(entry.name)}”</button>}
    </li>)}</ul>
    {error && <p role="alert">{error}</p>}
  </section>;
}

export function PathParserPage() {
  const [options, setOptions] = useState(null);
  const [kind, setKind] = useState("gallery");
  const [preview, setPreview] = useState(null);
  const [selected, setSelected] = useState(new Set());
  const [busy, setBusy] = useState("");
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const active = useRef(null);

  useEffect(() => {
    call("/options").then(setOptions, failure => setError(failure.message));
  }, []);

  async function runPreview(more) {
    const controller = new AbortController();
    active.current = controller;
    setBusy("preview");
    setError("");
    const start = more ? preview.nextCursor : 0;
    const previous = more ? preview : null;
    if (!more) { setPreview(null); setSelected(new Set()); }
    try {
      const page = await collectPreview(post, kind, start, 200,
        progress => setStatus(`Read ${(previous?.scanned ?? 0) + progress.scanned} items, ${(previous?.rows.length ?? 0) + progress.rows.length} would change…`),
        controller.signal);
      const merged = previous ? {
        ...page,
        rows: [...previous.rows, ...page.rows],
        scanned: previous.scanned + page.scanned,
        skippedNoScan: previous.skippedNoScan + page.skippedNoScan,
        skippedOrganized: previous.skippedOrganized + page.skippedOrganized,
        unchanged: previous.unchanged + page.unchanged,
        unknownPerformers: mergeUnknown(previous.unknownPerformers, page.unknownPerformers),
      } : page;
      setPreview(merged);
      setSelected(new Set(merged.rows.map(row => row.id)));
      setStatus(`Read ${merged.scanned} ${kind === "image" ? "images" : "galleries"}${merged.nextCursor != null ? " so far" : ""}. ` +
        `${merged.rows.length} would change, ${merged.unchanged} already match, ` +
        `${merged.skippedNoScan} skipped for ${options.noScanFile || ".noscan"}, ${merged.skippedOrganized} skipped as organized.`);
    } catch (failure) {
      setStatus(controller.signal.aborted ? "Preview cancelled." : "");
      if (!controller.signal.aborted) setError(failure.message);
    } finally {
      active.current = null;
      setBusy("");
    }
  }

  async function applyChosen() {
    const ids = [...selected];
    if (!ids.length) return;
    setBusy("apply");
    setError("");
    try {
      const updated = await applySelected(post, kind, ids, count => setStatus(`Updated ${count} of ${ids.length}…`));
      setStatus(`Updated ${updated} ${kind === "image" ? "images" : "galleries"}.`);
      setPreview(null);
      setSelected(new Set());
    } catch (failure) {
      setError(failure.message);
    } finally {
      setBusy("");
    }
  }

  async function applyEverything() {
    const noun = kind === "image" ? "images" : "galleries";
    if (!window.confirm(`Fill in every ${kind === "image" ? "image" : "gallery"} below a performers folder with what its path says?\n\n` +
      `This uses the saved settings. ${options.overwrite ? "Values already set WILL be replaced." : "Only empty fields are filled."}`)) return;
    const controller = new AbortController();
    active.current = controller;
    setBusy("apply-all");
    setError("");
    try {
      const result = await applyAll(post, kind, progress => setStatus(`Read ${progress.scanned} ${noun}, updated ${progress.updated}…`), controller.signal);
      setStatus(`Done. Read ${result.scanned} ${noun} and updated ${result.updated}.`);
      setPreview(null);
    } catch (failure) {
      setStatus(controller.signal.aborted ? "Stopped. Items updated so far keep their changes." : "");
      if (!controller.signal.aborted) setError(failure.message);
    } finally {
      active.current = null;
      setBusy("");
    }
  }

  if (!options) return <section className="pp-page">{error ? <p role="alert">{error}</p> : <p>Loading…</p>}</section>;

  const rows = preview?.rows ?? [];
  const toggle = (id, on) => {
    const next = new Set(selected);
    if (on) next.add(id); else next.delete(id);
    setSelected(next);
  };

  return <section className="pp-page">
    <Settings options={options} setOptions={setOptions} busy={!!busy} onSaved={() => setPreview(null)} />

    <section className="pp-card">
      <h3>Preview and apply</h3>
      <p>The preview uses the saved settings. Nothing changes until you apply.</p>
      <div className="pp-tools">
        <label>Show <select value={kind} disabled={!!busy} onChange={event => { setKind(event.target.value); setPreview(null); setStatus(""); }}>
          <option value="gallery">Galleries</option>
          <option value="image">Images</option>
        </select></label>
        <button type="button" disabled={!!busy} onClick={() => runPreview(false)}>Preview</button>
        <button type="button" disabled={!!busy} onClick={applyEverything}>Apply to all {kind === "image" ? "images" : "galleries"}</button>
        {active.current && <button type="button" onClick={() => active.current?.abort()}>Stop</button>}
      </div>
      {status && <p role="status">{status}</p>}
      {error && <p role="alert">{error}</p>}
      {rows.length > 0 && <>
        <div className="pp-tools">
          <label className="pp-check"><input type="checkbox" disabled={!!busy} checked={selected.size === rows.length}
            onChange={event => setSelected(new Set(event.target.checked ? rows.map(row => row.id) : []))} /> Select all {rows.length}</label>
          <button type="button" disabled={!!busy || !selected.size} onClick={applyChosen}>Apply to {selected.size} selected</button>
          {preview.nextCursor != null && <button type="button" disabled={!!busy} onClick={() => runPreview(true)}>Preview more</button>}
        </div>
        <ul className="pp-rows">{rows.map(row => <li key={row.id}>
          <label className="pp-check">
            <input type="checkbox" disabled={!!busy} checked={selected.has(row.id)} onChange={event => toggle(row.id, event.target.checked)} />
            <span><a href={`/${row.kind}/${row.id}`} target="_blank" rel="noreferrer">{shortPath(row.path, options.performerRoots)}</a></span>
          </label>
          <ul>{row.changes.map((change, index) => <li key={index}>{describeChange(change)}</li>)}</ul>
        </li>)}</ul>
      </>}
    </section>

    {preview && <UnknownPerformers entries={preview.unknownPerformers} busy={!!busy} onCreated={() => {}} />}
  </section>;
}

export default { components: { PathParserPage } };
