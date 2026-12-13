import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { TABS, applySelected, classify, chosen, fieldLabels, fieldSummary, filterRows, performerName, plural, previewAll, shortPath, splitList, totals } from "./pathparser.js";
import "./style.css";

const { useEffect, useRef, useState } = React;
// Rows drawn at once; the tabs and the filter narrow the rest.
const DRAWN = 300;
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

function RulesEditor({ rules, setRules, splitCase, setSplitCase, splitDashes, setSplitDashes, splitJoined, setSplitJoined, busy }) {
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
      <Check label="Split run-together words" hint="mybigfatgreekweddingsusanrose → My Big Fat Greek Wedding, and finds Susan Rose" checked={splitJoined} disabled={busy} onChange={setSplitJoined} />
    </div>
    <p><small>Names are always matched to Cove's performers and studios without spaces, case or dashes, so “AnnaMaria”, “anna-maria” and “Anna Maria” all find Anna Maria. Run-together words are only split into common English words and names Cove knows (performers, studios and tags), so other words stay as they are.</small></p>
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

function Settings({ options, setOptions, roots, setRoots, ignored, setIgnored, draft, save, busy }) {
  const [state, setState] = useState("");
  const set = (key, value) => setOptions({ ...options, [key]: value });

  async function saveNow() {
    setState("Saving…");
    try {
      await save();
      setState("Saved.");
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
      splitDashes={options.splitDashes} setSplitDashes={value => set("splitDashes", value)}
      splitJoined={options.splitJoined} setSplitJoined={value => set("splitJoined", value)} busy={busy} />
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
      <button type="button" disabled={busy} onClick={saveNow}>Save settings</button>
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

// One field before and after, the old value crossed out above the new one, like the Renamer's preview.
function FieldChange({ change }) {
  if (change.field === "performer")
    return <div className="pp-change"><span className="pp-label">Performer</span><span className="pp-new">+ {change.to}</span></div>;
  return <div className="pp-change">
    <span className="pp-label">{fieldLabels[change.field] ?? change.field}</span>
    <span className="pp-values">
      {change.from && <span className="pp-old">{change.from}</span>}
      <span className="pp-new">{change.to}</span>
    </span>
  </div>;
}

const statusNote = (row, noScanFile) => ({
  noscan: `Skipped: a ${noScanFile || ".noscan"} file is in this folder or above it`,
  organized: "Skipped: marked organized",
  unchanged: "Nothing to change",
})[row.status];

function PreviewRow({ row, roots, noScanFile, selected, onSelect, busy }) {
  const changes = row.status === "change";
  return <li className={changes ? (selected ? "" : "pp-off") : "pp-quiet"}>
    <div className="pp-item">
      {changes ? <label className="pp-pick">
        <input type="checkbox" checked={selected} disabled={busy} aria-label="Apply to this one" onChange={event => onSelect(event.target.checked)} />
        <a href={`/${row.kind}/${row.id}`} target="_blank" rel="noreferrer" title={row.path}>{shortPath(row.path, roots)}</a>
      </label> : <a href={`/${row.kind}/${row.id}`} target="_blank" rel="noreferrer" title={row.path}>{shortPath(row.path, roots)}</a>}
      {row.title && !changes && <small>{row.title}</small>}
      {row.unknownPerformer && <small className="pp-warn">Cove has no performer for the folder “{row.unknownPerformer}”</small>}
    </div>
    <div className="pp-fields">
      {changes ? row.changes.map((change, index) => <FieldChange key={index} change={change} />)
        : <small>{statusNote(row, noScanFile)}</small>}
    </div>
  </li>;
}

function Progress({ done, total, text }) {
  const percent = total ? Math.min(100, Math.round((done / total) * 100)) : 0;
  return <div className="pp-progress">
    <div role="progressbar" aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}><div className="bg-accent" style={{ width: `${percent}%` }} /></div>
    <small>{text}</small>
  </div>;
}

function Preview({ options, kind, setKind, saveFirst, busy, setBusy }) {
  const [scan, setScan] = useState(null); // { rows, total, done, stopped, unknownPerformers }
  const [tab, setTab] = useState("change");
  const [search, setSearch] = useState("");
  const [drawAll, setDrawAll] = useState(false);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const [applying, setApplying] = useState(null); // { done, total }
  // Rows unticked in the preview. Every row that changes starts ticked.
  const [excluded, setExcluded] = useState(new Set());
  const generation = useRef(0);
  useEffect(() => () => { generation.current++; }, []);

  const nouns = kind === "image" ? ["image", "images"] : ["gallery", "galleries"];
  const count = n => plural(n, ...nouns);

  async function run() {
    const mine = ++generation.current;
    setBusy(true);
    setStatus("");
    setError("");
    setDrawAll(false);
    setExcluded(new Set());
    try {
      if (!(await saveFirst())) return;
      setScan({ rows: [], total: null, done: false, unknownPerformers: [] });
      const rows = await previewAll(post, kind, state => setScan(state), () => generation.current === mine);
      if (rows) setTab(rows.some(row => row.status === "change") ? "change" : "all");
    } catch (failure) {
      if (generation.current === mine) setError(failure.message);
    } finally {
      if (generation.current === mine) setBusy(false);
    }
  }

  function stop() {
    generation.current++;
    setBusy(false);
    setScan(current => current && { ...current, stopped: true });
  }

  const rows = scan?.rows ?? [];
  const t = totals(rows);
  const filtered = filterRows(rows, tab, search);
  const drawn = drawAll ? filtered : filtered.slice(0, DRAWN);
  const changing = rows.filter(row => classify(row).change);
  // Apply works on what is on screen: every changing item, or those the tab and filter leave.
  const narrowed = search.trim() !== "" || (tab !== "all" && tab !== "change");
  const shown = narrowed ? filtered.filter(row => classify(row).change) : changing;
  const targets = chosen(shown, excluded);
  const partial = narrowed || targets.length < changing.length;
  const visibleChanging = filtered.filter(row => classify(row).change);
  const visibleTicked = chosen(visibleChanging, excluded).length;
  const tick = (ids, on) => setExcluded(current => {
    const next = new Set(current);
    for (const id of ids) if (on) next.delete(id); else next.add(id);
    return next;
  });

  async function apply() {
    const ids = targets.map(row => row.id);
    if (!ids.length) return;
    if (!window.confirm(`Fill in ${count(ids.length)} from their folders? ${options.overwrite ? "Values already set WILL be replaced." : "Only empty fields are filled."} Performers are added, never removed.`)) return;
    setBusy(true);
    setError("");
    setStatus("");
    try {
      const updated = await applySelected(post, kind, ids, (done, sent) => setApplying({ done: sent, total: ids.length }));
      setStatus(`Updated ${count(updated)}.`);
      setScan(null);
    } catch (failure) {
      setError(failure.message);
      setScan(null);
    } finally {
      setApplying(null);
      setBusy(false);
    }
  }

  const switchKind = value => { generation.current++; setKind(value); setScan(null); setStatus(""); setError(""); setSearch(""); setExcluded(new Set()); setBusy(false); };
  const enabled = kind === "image" ? options.images : options.galleries;

  return <>
    <section className="pp-card">
      <h3>Preview and apply</h3>
      <p>Reads every {nouns[0]} below a performers folder with the saved settings and shows what would change. Nothing changes until you press Apply.</p>
      <div className="pp-tools">
        <div className="pp-tabs" role="group" aria-label="What to preview">
          {[["gallery", "Galleries"], ["image", "Images"]].map(([value, text]) =>
            <button key={value} type="button" aria-pressed={kind === value} disabled={busy && !scan} onClick={() => switchKind(value)}>{text}</button>)}
        </div>
        <button type="button" disabled={busy || !enabled} onClick={run}>{scan ? "Preview again" : "Save and preview"}</button>
        {scan && !scan.done && !scan.stopped && <button type="button" onClick={stop}>Stop</button>}
        {scan && (scan.done || scan.stopped) && targets.length > 0 &&
          <button type="button" className="pp-primary" disabled={busy} onClick={apply}>Apply to {count(targets.length)}{partial ? " selected" : ""}</button>}
        {scan && (scan.done || scan.stopped) && shown.length > 0 && targets.length === 0 && <small>None selected.</small>}
      </div>
      {!enabled && <p className="pp-warn">{nouns[1][0].toUpperCase() + nouns[1].slice(1)} are turned off under What to fill in.</p>}
      {scan && !scan.done && !scan.stopped && <Progress done={rows.length} total={scan.total}
        text={scan.total == null ? `Counting ${nouns[1]}…` : `Checked ${rows.length.toLocaleString("en-US")} of ${count(scan.total)}…`} />}
      {applying && <Progress done={applying.done} total={applying.total} text={`Applying… ${applying.done.toLocaleString("en-US")} of ${count(applying.total)} sent`} />}
      {status && <p role="status">{status}</p>}
      {error && <p role="alert">{error}</p>}
      {scan && scan.total != null && <p role="status">
        <b>Matched {count(scan.total)}</b> below {options.performerRoots[0] ?? "performers"}/PERFORMER/
        {scan.stopped && !scan.done ? `. Stopped after ${rows.length.toLocaleString("en-US")}; the counts below cover those. ` : ". "}
        {rows.length > 0 && <>
          {t.change ? `${count(t.change)} will change (${fieldSummary(t.fields)}). ` : "Nothing will change. "}
          {t.unchanged ? `${t.unchanged.toLocaleString("en-US")} already ${t.unchanged === 1 ? "matches" : "match"}. ` : ""}
          {t.noscan ? `${t.noscan.toLocaleString("en-US")} skipped for ${options.noScanFile || ".noscan"}. ` : ""}
          {t.organized ? `${t.organized.toLocaleString("en-US")} skipped as organized. ` : ""}
          {t.unknown ? `${t.unknown.toLocaleString("en-US")} ${t.unknown === 1 ? "sits" : "sit"} in a performer folder Cove does not know.` : ""}
        </>}
      </p>}
      {rows.length > 0 && <div className="pp-tabs">
        {TABS.filter(([key]) => key === "all" || t[key] > 0).map(([key, text]) =>
          <button key={key} type="button" aria-pressed={tab === key} onClick={() => { setTab(key); setDrawAll(false); }}>{text} ({t[key].toLocaleString("en-US")})</button>)}
      </div>}
      {rows.length > 0 && <input className="pp-filter" value={search} aria-label="Filter the preview"
        placeholder={`Filter ${count(filtered.length)} by folder, file or title`} onChange={event => { setSearch(event.target.value); setDrawAll(false); }} />}
      {rows.length > 0 && <div className="pp-table">
        <div className="pp-head">
          {visibleChanging.length > 0 ? <label className="pp-pick">
            <input type="checkbox" disabled={busy} aria-label="Select every row in this view that changes"
              checked={visibleTicked === visibleChanging.length}
              ref={box => { if (box) box.indeterminate = visibleTicked > 0 && visibleTicked < visibleChanging.length; }}
              onChange={event => tick(visibleChanging.map(row => row.id), event.target.checked)} />
            <span>{kind === "image" ? "Image" : "Gallery"} ({visibleTicked.toLocaleString("en-US")} of {visibleChanging.length.toLocaleString("en-US")} selected)</span>
          </label> : <span>{kind === "image" ? "Image" : "Gallery"}</span>}
          <span>Now, then new</span>
        </div>
        <ul className="pp-rows">
          {drawn.map(row => <PreviewRow key={row.id} row={row} roots={options.performerRoots} noScanFile={options.noScanFile}
            selected={!excluded.has(row.id)} onSelect={on => tick([row.id], on)} busy={busy} />)}
          {filtered.length === 0 && <li className="pp-quiet">{search.trim() ? `No ${nouns[0]} matches that filter.` : `No ${nouns[1]} in this view.`}</li>}
        </ul>
        <div className="pp-foot">
          <span>Showing {drawn.length.toLocaleString("en-US")} of {count(filtered.length)}{scan.done ? "" : " so far"}</span>
          {filtered.length > drawn.length && <button type="button" onClick={() => setDrawAll(true)}>Show all {filtered.length.toLocaleString("en-US")}</button>}
        </div>
      </div>}
      {scan?.done && scan.total === 0 && <p>No {nouns[0]} sits below a performers folder. Check Performer folders above.</p>}
    </section>
    {scan && <UnknownPerformers entries={scan.unknownPerformers} busy={busy} />}
  </>;
}

export function PathParserPage() {
  const [options, setOptions] = useState(null);
  const [roots, setRoots] = useState("");
  const [ignored, setIgnored] = useState("");
  const [kind, setKind] = useState("gallery");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const load = saved => {
    setOptions(saved);
    setRoots(saved.performerRoots.join(", "));
    setIgnored(saved.ignoredWords.join(", "));
  };

  useEffect(() => {
    call("/options").then(load, failure => setError(failure.message));
  }, []);

  const draft = () => ({ ...options, performerRoots: splitList(roots), ignoredWords: splitList(ignored) });
  const save = async () => load(await call("/options", "PUT", draft()));
  // The preview reads the saved settings, so it saves what is on screen first.
  const saveFirst = async () => {
    try {
      await save();
      setError("");
      return true;
    } catch (failure) {
      setError(`The settings could not be saved: ${failure.message}`);
      return false;
    }
  };

  if (!options) return <section className="pp-page">{error ? <p role="alert">{error}</p> : <p>Loading…</p>}</section>;

  return <section className="pp-page">
    <Settings options={options} setOptions={setOptions} roots={roots} setRoots={setRoots} ignored={ignored} setIgnored={setIgnored}
      draft={draft} save={save} busy={busy} />
    {error && <p role="alert">{error}</p>}
    <Preview options={options} kind={kind} setKind={setKind} saveFirst={saveFirst} busy={busy} setBusy={setBusy} />
  </section>;
}

export default { components: { PathParserPage } };
