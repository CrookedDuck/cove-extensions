// Tag Organizer's settings page: Setup (groups and scan), then 1. Merge, 2. Split, 3. Group, each reviewed and
// applied on its own, and History.
import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import {
  ACTIONS, SOURCES, STAGES, TABS, TRAIT_TARGETS, USES, breakLoops, buildSteps, checks, choiceOf, choose, describeSteps, fromSuggestion, matches,
  plural, runStep, tabCounts, undoRun, uses,
} from "./logic.js";
import "./style.css";

const { useCallback, useEffect, useMemo, useRef, useState } = React;
const BASE = "/api/extensions/io.github.crookedduck.tag-organizer";
const SHOWN = 150;

async function api(method, path, body) {
  const response = await extensionFetch(path, {
    method,
    headers: body ? { "Content-Type": "application/json" } : undefined,
    body: body ? JSON.stringify(body) : undefined,
    timeoutMs: 120_000,
  });
  if (!response.ok) {
    let message = (await response.text()).trim();
    try {
      const parsed = JSON.parse(message);
      message = parsed.error || parsed.message || parsed.title || message;
    } catch { /* not JSON */ }
    throw new Error(message ? String(message).slice(0, 300) : `Cove answered HTTP ${response.status}`);
  }
  const text = await response.text();
  return text ? JSON.parse(text) : {};
}

const PRIMARY = "inline-flex h-9 items-center rounded-lg bg-accent px-4 text-sm text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-60";
const SECONDARY = "inline-flex h-9 items-center rounded-lg border border-border bg-card px-3 text-sm transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";
const SMALL = "inline-flex h-7 items-center rounded-md border border-border bg-card px-2 text-xs transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";
const INPUT = "h-9 rounded-lg border border-border bg-card px-3 text-sm";
const SELECT = "h-8 rounded-md border border-border bg-card px-2 text-sm";

const PAGES = [["setup", "Setup"], ...STAGES, ["history", "History"]];

const STAGE_INTRO = {
  merge: "Merge the tags that are one tag: the same spelling, or names StashDB has for the same tag. The tag that stays takes StashDB's name where StashDB has one, and keeps the other names as aliases. Apply this before splitting and grouping.",
  split: "Split tags that combine other tags, such as Reverse Cowgirl Anal into Reverse Cowgirl and Anal. Apply this after the merges, so the parts are the tags that stay.",
  group: "Put each tag in a group, move lasting performer traits to performers, and delete unused tags.",
  tidy: "Thin out aliases and fix messy names. Cove finds a tag for a scraped name by its name or an alias, ignoring case only, so an alias with other dashes or spaces still catches that spelling; aliases StashDB lists for the tag are never suggested. Misspelled tags are merged in 1. Merge.",
};

export function TagOrganizerPage() {
  const [page, setPage] = useState("setup");
  const [state, setState] = useState(null);
  const [coveGroups, setCoveGroups] = useState([]);
  const [error, setError] = useState("");
  const [saving, setSaving] = useState(false);
  const saveTimer = useRef(null);
  const pending = useRef(null);
  const loaded = useRef(false);

  const load = useCallback(async () => {
    try {
      const [s, g] = await Promise.all([api("GET", BASE + "/state"), api("GET", "/api/taggroups")]);
      setState(s);
      setCoveGroups(Array.isArray(g) ? g : []);
      setError("");
      if (!loaded.current && s.scan?.tags.length) setPage("merge");
      loaded.current = true;
    } catch (e) {
      setError(e.message);
    }
  }, []);
  useEffect(() => { load(); }, [load]);

  // The plan is saved half a second after the last change; the answer brings fresh suggestions.
  const flush = useCallback(async () => {
    clearTimeout(saveTimer.current);
    const plan = pending.current;
    if (!plan) return;
    pending.current = null;
    setSaving(true);
    try {
      const result = await api("PUT", BASE + "/plan", plan);
      setState((s) => ({ ...s, suggestions: result.suggestions ?? s.suggestions }));
      setError("");
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }, []);

  const updatePlan = useCallback((change) => {
    setState((s) => {
      const plan = typeof change === "function" ? change(s.plan) : { ...s.plan, ...change };
      pending.current = plan;
      clearTimeout(saveTimer.current);
      saveTimer.current = setTimeout(flush, 500);
      return { ...s, plan };
    });
  }, [flush]);
  useEffect(() => () => { clearTimeout(saveTimer.current); if (pending.current) flush(); }, [flush]);

  if (!state) return <div className="tgo">{error ? <p className="tgo-error">{error}</p> : <p className="tgo-muted">Loading…</p>}</div>;

  const scanned = !!state.scan;
  return (
    <div className="tgo">
      <header className="tgo-head">
        <p className="tgo-muted">
          Work through the steps in order: merge, split, group, then tidy. Each is applied on its own, and Cove is scanned again after it, so the next step sees the tags as they are then. Nothing changes until you apply, and every run can be undone under History.
        </p>
        <span className="tgo-muted tgo-saved">{saving ? "Saving…" : "Saved"}</span>
      </header>
      <nav className="tgo-pages">
        {PAGES.map(([key, label]) => (
          <button key={key} type="button" className={page === key ? "tgo-page tgo-page-on" : "tgo-page"}
            disabled={!scanned && STAGES.some(([k]) => k === key)} onClick={async () => { await flush(); setPage(key); }}>
            {label}
          </button>
        ))}
      </nav>
      {error ? <p className="tgo-error">{error}</p> : null}
      {page === "setup" ? (
        <>
          <ScanPage state={state} setState={setState} onDone={() => setPage("merge")} flush={flush} />
          <GroupsPage state={state} coveGroups={coveGroups} updatePlan={updatePlan} />
        </>
      ) : null}
      {scanned && STAGES.some(([k]) => k === page) ? (
        <div key={page}>
          <p className="tgo-muted tgo-intro">{STAGE_INTRO[page]} <span className="tgo-small">Last scan {new Date(state.scan.scannedAt).toLocaleString()}.</span></p>
          <ReviewPage stage={page} state={state} coveGroups={coveGroups} updatePlan={updatePlan} />
          <ApplyPage stage={page} state={state} coveGroups={coveGroups} flush={flush} reload={load} updatePlan={updatePlan} />
        </div>
      ) : null}
      {page === "history" ? <HistoryPage reload={load} /> : null}
    </div>
  );
}

// ---------- 1. Groups ----------

function GroupsPage({ state, coveGroups, updatePlan }) {
  const { plan, stash } = state;
  const groups = plan.groups;
  const setGroups = (next) => updatePlan({ groups: next });
  const change = (i, patch) => setGroups(groups.map((g, j) => (j === i ? { ...g, ...patch } : g)));
  const move = (i, by) => {
    const next = [...groups];
    const [g] = next.splice(i, 1);
    next.splice(Math.max(0, Math.min(next.length, i + by)), 0, g);
    setGroups(next);
  };
  const remove = (i) => {
    const key = groups[i].key;
    const used = Object.values(plan.decisions).filter((d) => d.group === key).length;
    if (used && !window.confirm(`${plural(used, "tag")} are put in ${groups[i].name}. Remove the group and clear their group?`)) return;
    updatePlan((p) => ({
      ...p,
      groups: p.groups.filter((_, j) => j !== i),
      removedGroups: [...new Set([...(p.removedGroups || []), key])],
      decisions: Object.fromEntries(Object.entries(p.decisions).map(([id, d]) => [id, d.group === key ? { ...d, group: undefined } : d])),
    }));
  };
  const add = () => {
    let n = groups.length + 1;
    while (groups.some((g) => g.key === `group${n}`)) n += 1;
    setGroups([...groups, { key: `group${n}`, name: `New group ${n}`, color: "#888888", description: "", keywords: [] }]);
  };
  const mapped = plan.categoryMap || {};

  return (
    <section className="tgo-section">
      <p className="tgo-muted">
        The groups your tags go into, in the order Cove shows them on a video. Keywords suggest a group for tags whose name contains them; separate them with commas or new lines. The names of StashDB's tags in the categories that go to a group count as its keywords too. A group can reuse a tag group Cove already has; groups are only created when you apply.
      </p>
      <table className="tgo-table">
        <thead>
          <tr><th /><th>Group</th><th>What belongs in it</th><th>Keywords</th><th>Cove group</th><th>Act timing</th><th /></tr>
        </thead>
        <tbody>
          {groups.map((g, i) => (
            <tr key={g.key}>
              <td><input type="color" value={g.color || "#888888"} onChange={(e) => change(i, { color: e.target.value })} title="Color" /></td>
              <td><input className={INPUT} value={g.name} onChange={(e) => change(i, { name: e.target.value })} aria-label="Group name" /></td>
              <td><input className={INPUT + " tgo-wide"} value={g.description || ""} onChange={(e) => change(i, { description: e.target.value })} aria-label="Description" /></td>
              <td>
                <KeywordEditor keywords={g.keywords || []} onChange={(keywords) => change(i, { keywords })} />
                <StashKeywords categories={stash.categories.filter((c) => (mapped[c.name] ?? c.suggested ?? "") === g.key)} />
              </td>
              <td>
                <select className={SELECT} value={g.existingGroupId ?? ""} onChange={(e) => change(i, { existingGroupId: e.target.value ? Number(e.target.value) : null })}>
                  <option value="">{coveGroups.some((c) => c.name.toLowerCase() === g.name.toLowerCase()) ? "Same name" : "Create new"}</option>
                  {coveGroups.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                </select>
              </td>
              <td title="Tags in this group get the minimum segment length, so a video is tagged with an act only once its segments last long enough.">
                <input type="checkbox" checked={(plan.segmentGroups || []).includes(g.key)}
                  onChange={(e) => updatePlan({ segmentGroups: e.target.checked ? [...(plan.segmentGroups || []), g.key] : (plan.segmentGroups || []).filter((k) => k !== g.key) })} />
              </td>
              <td className="tgo-nowrap">
                <button type="button" className={SMALL} onClick={() => move(i, -1)} disabled={i === 0} aria-label="Move up">↑</button>
                <button type="button" className={SMALL} onClick={() => move(i, 1)} disabled={i === groups.length - 1} aria-label="Move down">↓</button>
                <button type="button" className={SMALL} onClick={() => remove(i)} aria-label="Remove">✕</button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="tgo-row">
        <button type="button" className={SECONDARY} onClick={add}>Add group</button>
      </div>

      <h3>Act timing and performer traits</h3>
      <div className="tgo-row">
        <label>
          Minimum segment length{" "}
          <input className={INPUT + " tgo-num"} type="number" min={0} max={3600} value={plan.minSegmentSec}
            onChange={(e) => updatePlan({ minSegmentSec: Number(e.target.value) || 0 })} /> seconds
        </label>
        <label>
          Lasting traits are in{" "}
          <select className={SELECT} value={plan.traitsGroup} onChange={(e) => updatePlan({ traitsGroup: e.target.value })}>
            {groups.map((g) => <option key={g.key} value={g.key}>{g.name}</option>)}
          </select>
        </label>
      </div>
      <p className="tgo-muted">
        A video with segments of a timed tag counts as tagged with it once they last this long in all. Tags it already had by hand stay. Tags in the traits group that are on videos are suggested to move to the videos' performers.
      </p>

      <h3>StashDB categories</h3>
      {stash.categories.length === 0 ? (
        <p className="tgo-muted">{stash.configured ? "Scan once to read StashDB's categories." : "Set up StashDB with an API key under Settings → Metadata servers to sort StashDB tags by their category."}</p>
      ) : (
        <table className="tgo-table tgo-narrow">
          <thead><tr><th>StashDB category</th><th>StashDB group</th><th>Goes to</th></tr></thead>
          <tbody>
            {stash.categories.map((c) => (
              <tr key={c.name}>
                <td>{c.name}</td>
                <td className="tgo-muted">{c.group || ""}</td>
                <td>
                  <select className={SELECT} value={mapped[c.name] ?? c.suggested ?? ""}
                    onChange={(e) => updatePlan({ categoryMap: { ...mapped, [c.name]: e.target.value } })}>
                    <option value="">No group</option>
                    {groups.map((g) => <option key={g.key} value={g.key}>{g.name}</option>)}
                  </select>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

/** The keywords as text. The text is the user's while they type; it becomes a list on each change and
 * is tidied when they leave the box, so a comma or space just typed isn't taken away. */
function KeywordEditor({ keywords, onChange }) {
  const joined = keywords.join(", ");
  const [text, setText] = useState(joined);
  const editing = useRef(false);
  useEffect(() => { if (!editing.current) setText(joined); }, [joined]);
  const parse = (value) => [...new Map(value.split(/[,\n]/).map((k) => k.trim()).filter(Boolean).map((k) => [k.toLowerCase(), k])).values()];
  return (
    <textarea className="tgo-keywords" rows={3} value={text} aria-label="Keywords" placeholder="beach, pool, hotel room"
      onFocus={() => { editing.current = true; }}
      onChange={(e) => { setText(e.target.value); onChange(parse(e.target.value)); }}
      onBlur={(e) => { editing.current = false; const list = parse(e.target.value); setText(list.join(", ")); onChange(list); }} />
  );
}

function StashKeywords({ categories }) {
  const tags = categories.flatMap((c) => c.tags || []);
  if (!categories.length) return null;
  return (
    <details className="tgo-stashwords tgo-small">
      <summary className="tgo-muted">and {plural(tags.length, "StashDB tag")} from {categories.map((c) => c.name).join(", ")}</summary>
      <div className="tgo-stashlist">{tags.join(", ")}</div>
    </details>
  );
}

// ---------- Scan ----------

function ScanPage({ state, setState, onDone, flush }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const scan = async (refreshStash) => {
    setBusy(true);
    setError("");
    try {
      await flush();
      setState(await api("POST", BASE + "/scan", { refreshStash }));
      onDone();
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy(false);
    }
  };
  const { scan: last, stash, suggestions } = state;
  const counts = useMemo(() => {
    const c = {};
    for (const stage of ["merge", "split", "group"])
      for (const s of Object.values(suggestions?.[stage] || {})) c[`${s.action}:${s.confidence}`] = (c[`${s.action}:${s.confidence}`] || 0) + 1;
    return c;
  }, [suggestions]);
  const sum = (action) => Object.entries(counts).filter(([k]) => k.startsWith(action + ":")).reduce((a, [, n]) => a + n, 0);

  return (
    <section className="tgo-section">
      <p className="tgo-muted">
        Reads every tag with its aliases, group, parents, uses and StashDB tag, and suggests a group or an action for each. StashDB is read once for all of its tags, and again after a day.
      </p>
      <div className="tgo-row">
        <button type="button" className={PRIMARY} disabled={busy} onClick={() => scan(false)}>{busy ? "Scanning…" : last ? "Scan again" : "Scan tags"}</button>
        <button type="button" className={SECONDARY} disabled={busy || !stash.configured} onClick={() => scan(true)}>Scan and read StashDB again</button>
      </div>
      {error ? <p className="tgo-error">{error}</p> : null}
      <ul className="tgo-facts">
        <li>StashDB: {stash.configured
          ? (stash.fetchedAt ? `${plural(stash.tags, "tag")} in ${plural(stash.categories.length, "category", "categories")}, read ${new Date(stash.fetchedAt).toLocaleString()}` : "set up, not read yet")
          : "not set up (Settings → Metadata servers), so StashDB categories are left out"}</li>
        {last ? <li>Last scan: {plural(last.tags.length, "tag")}, {new Date(last.scannedAt).toLocaleString()}</li> : null}
        {last?.stashProblem ? <li className="tgo-warn">{last.stashProblem}</li> : null}
      </ul>
      {last ? (
        <table className="tgo-table tgo-narrow">
          <thead><tr><th>Suggestion</th><th>Tags</th></tr></thead>
          <tbody>
            <tr><td>1. Merge into another tag</td><td>{sum("merge")}</td></tr>
            <tr><td>1. Rename to StashDB's name</td><td>{sum("rename")}</td></tr>
            <tr><td>2. Split into the tags it combines</td><td>{sum("split")}</td></tr>
            <tr><td>3. Put in a group</td><td>{sum("keep")} <span className="tgo-muted">({counts["keep:high"] || 0} sure, {counts["keep:medium"] || 0} likely, {counts["keep:low"] || 0} unsure)</span></td></tr>
            <tr><td>3. Move to performers</td><td>{sum("traits")}</td></tr>
            <tr><td>3. Delete (unused)</td><td>{sum("delete")}</td></tr>
            <tr><td>3. No group found</td><td>{sum("leave")}</td></tr>
          </tbody>
        </table>
      ) : null}
    </section>
  );
}

// ---------- 3. Review ----------

const CONFIDENCE = { high: "Sure", medium: "Likely", low: "Unsure", none: "" };
const KEYS = { merge: "M merge · R rename · K keep", split: "S split · K keep", tidy: "T tidy · K keep", group: "1–9, 0 group · P parent · D delete · L leave" };

function ReviewPage({ stage, state, coveGroups, updatePlan }) {
  const { plan, scan } = state;
  const suggestions = state.suggestions?.[stage] || {};
  const tags = scan.tags;
  const decisions = plan.decisions || {};
  const [filter, setFilter] = useState({ tab: TABS[stage][0][0], search: "", source: "", uses: "", confidence: "", group: "" });
  const [shown, setShown] = useState(SHOWN);
  const [ticked, setTicked] = useState(() => new Set());
  const [focus, setFocus] = useState(0);
  const tableRef = useRef(null);

  const byId = useMemo(() => new Map(tags.map((t) => [t.id, t])), [tags]);
  const groupName = useMemo(() => Object.fromEntries(plan.groups.map((g) => [g.key, g.name])), [plan.groups]);
  const coveGroupName = useMemo(() => Object.fromEntries(coveGroups.map((g) => [g.id, g.name])), [coveGroups]);
  const counts = useMemo(() => tabCounts(tags, suggestions, decisions, stage), [tags, suggestions, decisions, stage]);
  const problems = useMemo(() => checks(tags, decisions, plan.groups, stage), [tags, decisions, plan.groups, stage]);
  const rows = useMemo(() => tags.filter((t) => matches(t, suggestions[t.id], decisions[t.id], filter, stage)), [tags, suggestions, decisions, filter, stage]);
  const visible = rows.slice(0, shown);
  useEffect(() => { setShown(SHOWN); setFocus(0); }, [filter]);

  const decide = (ids, make) => updatePlan((p) => {
    const next = { ...p.decisions };
    for (const id of ids) {
      const value = make(id, next[id]);
      if (value) next[id] = value; else delete next[id];
    }
    // In Merge, a new merge wins over an older one it would go round in a circle with.
    return { ...p, decisions: stage === "merge" ? breakLoops(next, suggestions, ids) : next };
  });
  const accept = (ids) => decide(ids, (id, d) => fromSuggestion(suggestions[id], d, stage));
  // A change to this stage's decision: start from the suggestion when the stage isn't decided yet.
  const edit = (id, patch) => decide([id], (_, d) => {
    const cur = choiceOf(stage, d) ? d : fromSuggestion(suggestions[id], d, stage);
    return choose(stage, cur, patch.action ?? choiceOf(stage, cur), patch);
  });
  const clear = (ids) => decide(ids, (_, d) => choose(stage, d, null));

  const onKey = (e) => {
    if (e.target.closest("input, select, textarea")) return;
    const row = visible[focus];
    if (e.key === "ArrowDown" || e.key === "j") { setFocus((f) => Math.min(visible.length - 1, f + 1)); e.preventDefault(); }
    else if (e.key === "ArrowUp" || e.key === "k") { setFocus((f) => Math.max(0, f - 1)); e.preventDefault(); }
    else if (!row) return;
    else if (e.key === "Enter") { accept([row.id]); setFocus((f) => Math.min(visible.length - 1, f + 1)); e.preventDefault(); }
    else if (e.key === "Backspace" || e.key === "Delete") clear([row.id]);
    else if (stage === "merge" && e.key === "m") { edit(row.id, { action: "merge", targetId: suggestions[row.id]?.targetId }); setTimeout(() => tableRef.current?.querySelector(`[data-merge="${row.id}"]`)?.focus(), 50); }
    else if (stage === "merge" && e.key === "r") { edit(row.id, { action: "rename", newName: decisions[row.id]?.newName ?? suggestions[row.id]?.newName ?? row.name }); setTimeout(() => tableRef.current?.querySelector(`[data-rename="${row.id}"]`)?.focus(), 50); }
    else if (stage !== "group" && e.key === "k") edit(row.id, { action: "keep" });
    else if (stage === "tidy" && e.key === "t") edit(row.id, { action: "tidy" });
    else if (stage === "split" && e.key === "s") { edit(row.id, { action: "split", partIds: decisions[row.id]?.partIds ?? suggestions[row.id]?.partIds ?? [] }); setTimeout(() => tableRef.current?.querySelector(`[data-split="${row.id}"]`)?.focus(), 50); }
    else if (stage !== "group") return;
    else if (/^[0-9]$/.test(e.key)) {
      const g = plan.groups[e.key === "0" ? 9 : Number(e.key) - 1];
      if (g) { edit(row.id, { action: g.key === plan.traitsGroup && row.videos ? "traits" : "keep", group: g.key }); e.preventDefault(); }
    } else if (e.key === "d") edit(row.id, { action: "delete" });
    else if (e.key === "l") edit(row.id, { action: "leave" });
    else if (e.key === "p") setTimeout(() => tableRef.current?.querySelector(`[data-parent="${row.id}"]`)?.focus(), 50);
  };
  useEffect(() => {
    tableRef.current?.querySelector(`[data-row="${focus}"]`)?.scrollIntoView({ block: "nearest" });
  }, [focus]);

  const tickAll = rows.length > 0 && rows.every((r) => ticked.has(r.id));
  const tickedIds = [...ticked].filter((id) => byId.has(id));
  const focused = visible[focus];

  return (
    <section className="tgo-section">
      <div className="tgo-tabs">
        {TABS[stage].map(([key, label]) => (
          <button key={key} type="button" className={filter.tab === key ? "tgo-tab tgo-tab-on" : "tgo-tab"} onClick={() => setFilter({ ...filter, tab: key })}>
            {label} <span className="tgo-count">{counts[key].toLocaleString()}</span>
          </button>
        ))}
      </div>
      <div className="tgo-row tgo-filters">
        <input className={INPUT} placeholder="Search names and aliases" value={filter.search} onChange={(e) => setFilter({ ...filter, search: e.target.value })} />
        <select className={SELECT} value={filter.source} onChange={(e) => setFilter({ ...filter, source: e.target.value })}>
          <option value="">Any source</option>{SOURCES.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
        </select>
        <select className={SELECT} value={filter.uses} onChange={(e) => setFilter({ ...filter, uses: e.target.value })}>
          <option value="">Any use</option>{USES.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
        </select>
        {stage === "group" ? <select className={SELECT} value={filter.group} onChange={(e) => setFilter({ ...filter, group: e.target.value })}>
          <option value="">Any group</option><option value="-">No group</option>
          {plan.groups.map((g) => <option key={g.key} value={g.key}>{g.name}</option>)}
        </select> : null}
        <select className={SELECT} value={filter.confidence} onChange={(e) => setFilter({ ...filter, confidence: e.target.value })}>
          <option value="">Any confidence</option><option value="high">Sure</option><option value="medium">Likely</option><option value="low">Unsure</option><option value="none">No suggestion</option>
        </select>
      </div>
      <div className="tgo-row tgo-bulk">
        <span>{tickedIds.length ? `${plural(tickedIds.length, "tag")} ticked` : `${plural(rows.length, "tag")} in this view`}</span>
        <button type="button" className={SECONDARY} disabled={!tickedIds.length} onClick={() => { accept(tickedIds); setTicked(new Set()); }}>Accept ticked</button>
        {stage === "group" ? <select className={SELECT} disabled={!tickedIds.length} value="" onChange={(e) => {
          const g = e.target.value;
          decide(tickedIds, (id, d) => choose("group", d, g === plan.traitsGroup && byId.get(id)?.videos ? "traits" : "keep", { group: g }));
          setTicked(new Set());
        }}>
          <option value="">Put ticked in group…</option>{plan.groups.map((g) => <option key={g.key} value={g.key}>{g.name}</option>)}
        </select> : null}
        <select className={SELECT} disabled={!tickedIds.length} value="" onChange={(e) => {
          const a = e.target.value;
          decide(tickedIds, (id, d) => choose(stage, choiceOf(stage, d) ? d : fromSuggestion(suggestions[id], d, stage), a === "clear" ? null : a));
          setTicked(new Set());
        }}>
          <option value="">Set ticked to…</option>
          {stage === "group" ? <><option value="delete">Delete</option><option value="leave">Leave as it is</option></> : <option value="keep">Keep as it is</option>}
          <option value="clear">No decision</option>
        </select>
        <span className="tgo-muted tgo-keys">Keys: ↑ ↓ move · Enter accept · {KEYS[stage]} · ⌫ undecide</span>
      </div>

      <div className="tgo-review">
        <div className="tgo-scroll" ref={tableRef} tabIndex={0} onKeyDown={onKey}>
          <table className="tgo-table tgo-tags">
            <thead>
              <tr>
                <th><input type="checkbox" checked={tickAll} aria-label="Tick all" onChange={(e) => setTicked(e.target.checked ? new Set(rows.map((r) => r.id)) : new Set())} /></th>
                <th>Tag</th><th>Uses</th><th>Now</th><th>Suggestion</th><th>Decision</th><th />
              </tr>
            </thead>
            <tbody>
              {visible.map((tag, i) => (
                <TagRow key={tag.id} stage={stage} index={i} tag={tag} suggestion={suggestions[tag.id]} decision={decisions[tag.id]} problems={problems[tag.id]}
                  focused={i === focus} onFocus={() => setFocus(i)} ticked={ticked.has(tag.id)}
                  onTick={(on) => setTicked((s) => { const n = new Set(s); on ? n.add(tag.id) : n.delete(tag.id); return n; })}
                  plan={plan} byId={byId} groupName={groupName} coveGroupName={coveGroupName} tags={tags}
                  onAccept={() => accept([tag.id])} onEdit={(patch) => edit(tag.id, patch)} onClear={() => clear([tag.id])} />
              ))}
            </tbody>
          </table>
          {rows.length > shown ? (
            <div className="tgo-row"><button type="button" className={SECONDARY} onClick={() => setShown(shown + SHOWN)}>Show {Math.min(SHOWN, rows.length - shown)} more of {rows.length - shown}</button></div>
          ) : null}
          {rows.length === 0 ? <p className="tgo-muted">No tags in this view.</p> : null}
        </div>
        <aside className="tgo-side">{focused ? <SidePanel tag={focused} suggestion={suggestions[focused.id]} byId={byId} tags={tags} /> : null}</aside>
      </div>
      <datalist id="tgo-tag-names">{tags.map((t) => <option key={t.id} value={t.name} />)}</datalist>
    </section>
  );
}

function suggestionText(s, byId, groupName) {
  if (!s) return "";
  if (s.action === "rename") return `Rename to ${s.newName}`;
  if (s.action === "tidy") {
    const n = Object.keys(s.removeAliases || {}).length;
    return [n ? `Remove ${plural(n, "alias", "aliases")}` : "", s.fixName ? `Call it ${s.fixName}` : ""].filter(Boolean).join(", ");
  }
  if (s.action === "merge") return `Merge into ${byId.get(s.targetId)?.name ?? s.targetId}`;
  if (s.action === "split") return `Split into ${(s.partIds || []).map((id) => byId.get(id)?.name ?? id).join(" + ")}`;
  if (s.action === "traits") return `Move to performers (${groupName[s.group] ?? s.group})`;
  if (s.action === "delete") return "Delete";
  if (s.action === "keep") return groupName[s.group] ?? s.group;
  return "No suggestion";
}

function TagPicker({ value, onPick, byId, placeholder, data }) {
  const [text, setText] = useState(value != null ? byId.get(value)?.name ?? "" : "");
  useEffect(() => { setText(value != null ? byId.get(value)?.name ?? "" : ""); }, [value, byId]);
  const pick = (name) => {
    const lower = name.trim().toLowerCase();
    const found = [...byId.values()].find((t) => t.name.toLowerCase() === lower);
    if (found) onPick(found.id);
  };
  return (
    <input className={SELECT + " tgo-picker"} list="tgo-tag-names" placeholder={placeholder} value={text} {...data}
      onChange={(e) => { setText(e.target.value); pick(e.target.value); }} />
  );
}

// The group a row goes to, picked right in the row. It shows the decision once there is one, else the suggestion,
// and picking anything decides the row, keeping the suggested parents.
function GroupCombo({ tag, suggestion, decision, plan, onEdit }) {
  const valueOf = (x) => !x ? "" : x.action === "keep" || x.action === "traits" ? x.group || "" : x.action === "delete" || x.action === "leave" ? x.action : "";
  const suggested = valueOf(suggestion);
  const value = decision ? valueOf(decision) : suggested;
  const label = (k, l) => (k === suggested && suggestion?.action !== "leave" ? `${l} (suggested)` : l);
  const pick = (v) => {
    if (v === "delete" || v === "leave") return onEdit({ action: v });
    // Like the number keys: a tag on videos that goes to the traits group moves to performers.
    const traits = v === plan.traitsGroup && tag.videos > 0;
    onEdit({ action: traits ? "traits" : "keep", group: v });
  };
  return (
    <select className={SELECT + " tgo-combo" + (decision ? " tgo-combo-decided" : "")} value={value} aria-label={`Group for ${tag.name}`}
      onChange={(e) => e.target.value && pick(e.target.value)}>
      {!value ? <option value="">{suggestion ? "No group found" : "Pick a group"}</option> : null}
      {plan.groups.map((g) => <option key={g.key} value={g.key}>{label(g.key, g.name)}</option>)}
      <option value="delete">{label("delete", "Delete the tag")}</option>
      <option value="leave">Leave as it is</option>
    </select>
  );
}

function TagRow({ stage, index, tag, suggestion, decision, problems, focused, onFocus, ticked, onTick, plan, byId, groupName, coveGroupName, onAccept, onEdit, onClear }) {
  const choice = choiceOf(stage, decision);
  const d = choice ? decision : null;
  const parents = d?.parentIds ?? tag.parentIds;
  const pick = (action) => onEdit(
    action === "merge" ? { action, targetId: d?.targetId ?? suggestion?.targetId }
      : action === "rename" ? { action, newName: d?.newName ?? suggestion?.newName ?? tag.name }
        : action === "split" ? { action, partIds: d?.partIds ?? suggestion?.partIds ?? [] }
        : action === "tidy" ? { action, removeAliases: d?.removeAliases ?? Object.keys(suggestion?.removeAliases || {}), fixName: d?.fixName ?? suggestion?.fixName }
          : { action });
  return (
    <tr data-row={index} className={(focused ? "tgo-focus " : "") + (d ? "tgo-decided" : "")} onClick={onFocus}>
      <td><input type="checkbox" checked={ticked} onChange={(e) => onTick(e.target.checked)} aria-label={`Tick ${tag.name}`} /></td>
      <td>
        <div className="tgo-name">{tag.name} <span className={`tgo-chip tgo-src-${tag.source}`}>{SOURCES.find(([k]) => k === tag.source)?.[1]}</span></div>
        {tag.aliases.length ? <div className="tgo-muted tgo-small">{tag.aliases.slice(0, 6).join(", ")}{tag.aliases.length > 6 ? ", …" : ""}</div> : null}
      </td>
      <td className="tgo-nowrap tgo-small" title={`${tag.videos} videos, ${tag.segments} segments, ${tag.performers} performers, ${tag.images} images, ${tag.galleries} galleries`}>
        {tag.videos.toLocaleString()} videos{tag.segments ? <div>{tag.segments.toLocaleString()} segments</div> : null}{tag.performers ? <div>{tag.performers.toLocaleString()} performers</div> : null}
        {!tag.videos && uses(tag) ? <div>{(tag.images + tag.galleries).toLocaleString()} images</div> : null}
      </td>
      <td className="tgo-small">
        {tag.groupId != null ? <div>{coveGroupName[tag.groupId] ?? tag.groupName}</div> : <div className="tgo-muted">No group</div>}
        {tag.parentIds.length ? <div className="tgo-muted">under {tag.parentIds.map((p) => byId.get(p)?.name ?? p).join(", ")}</div> : null}
      </td>
      <td className="tgo-small">
        {stage === "group" ? <GroupCombo tag={tag} suggestion={suggestion} decision={d} plan={plan} onEdit={onEdit} /> : null}
        <div>{stage === "group" ? null : suggestionText(suggestion, byId, groupName)} {suggestion?.confidence && suggestion.confidence !== "none" ? <span className={`tgo-chip tgo-conf-${suggestion.confidence}`}>{CONFIDENCE[suggestion.confidence]}</span> : null}</div>
        <div className="tgo-muted">{suggestion?.reason}</div>
      </td>
      <td className="tgo-decision">
        {d ? (
          <div className="tgo-edit">
            <select className={SELECT} value={choice} onChange={(e) => pick(e.target.value)} aria-label="Action">
              {ACTIONS[stage].map(([k, l]) => <option key={k} value={k}>{l}</option>)}
            </select>
            {stage === "merge" && choice === "rename" ? (
              <input className={SELECT + " tgo-picker"} placeholder="New name" value={d.newName || ""} data-rename={tag.id} onChange={(e) => onEdit({ action: "rename", newName: e.target.value })} />
            ) : null}
            {stage === "merge" && choice === "merge" ? <TagPicker value={d.targetId} byId={byId} placeholder="Tag to merge into" onPick={(id) => onEdit({ targetId: id })} data={{ "data-merge": tag.id }} /> : null}
            {stage === "tidy" && choice === "tidy" ? (
              <>
                <input className={SELECT + " tgo-picker"} placeholder={`Name (now ${tag.name})`} value={d.fixName ?? ""} onChange={(e) => onEdit({ action: "tidy", fixName: e.target.value })} />
                <div className="tgo-parents" title="Click an alias to remove it or keep it">
                  {tag.aliases.map((a) => {
                    const off = (d.removeAliases || []).includes(a);
                    return (
                      <button key={a} type="button" className={"tgo-chip" + (off ? " tgo-struck" : "")} title={suggestion?.removeAliases?.[a] || ""}
                        onClick={() => onEdit({ action: "tidy", removeAliases: off ? d.removeAliases.filter((x) => x !== a) : [...(d.removeAliases || []), a] })}>
                        {a}
                      </button>
                    );
                  })}
                  {!tag.aliases.length ? <span className="tgo-muted tgo-small">No aliases</span> : null}
                </div>
              </>
            ) : null}
            {stage === "split" && choice === "split" ? (
              <div className="tgo-parents">
                {(d.partIds || []).map((p) => (
                  <span key={p} className="tgo-chip">{byId.get(p)?.name ?? p} <button type="button" aria-label="Remove part" onClick={() => onEdit({ partIds: d.partIds.filter((x) => x !== p) })}>×</button></span>
                ))}
                <TagPicker value={null} byId={byId} placeholder="Add a part" onPick={(id) => id !== tag.id && !(d.partIds || []).includes(id) && onEdit({ partIds: [...(d.partIds || []), id] })} data={{ "data-split": tag.id }} />
              </div>
            ) : null}
            {stage === "group" && choice === "traits" ? (
              <select className={SELECT} value={d.traitTarget || "one-female"} onChange={(e) => onEdit({ traitTarget: e.target.value })} aria-label="Which performers">
                {TRAIT_TARGETS.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
              </select>
            ) : null}
            {stage === "group" && choice === "keep" ? (
              <>
                {d.newName ? <div className="tgo-muted tgo-small">Renamed to {d.newName} in Merge</div> : null}
                <div className="tgo-parents">
                  {parents.map((p) => (
                    <span key={p} className="tgo-chip">{byId.get(p)?.name ?? p} <button type="button" aria-label="Remove parent" onClick={() => onEdit({ parentIds: parents.filter((x) => x !== p) })}>×</button></span>
                  ))}
                  <TagPicker value={null} byId={byId} placeholder="Add parent" onPick={(id) => id !== tag.id && !parents.includes(id) && onEdit({ parentIds: [...parents, id] })} data={{ "data-parent": tag.id }} />
                </div>
              </>
            ) : null}
            {problems?.length ? <div className="tgo-error tgo-small">{problems.join(" ")}</div> : null}
          </div>
        ) : <span className="tgo-muted tgo-small">Not decided</span>}
      </td>
      <td className="tgo-nowrap">
        {d ? <button type="button" className={SMALL} onClick={onClear}>Undecide</button>
          : <button type="button" className={SMALL} onClick={onAccept} disabled={stage === "group" ? !suggestion || suggestion.action === "leave" : !suggestion}>Accept</button>}
        {!d ? <button type="button" className={SMALL} onClick={() => onEdit({})}>Edit</button> : null}
      </td>
    </tr>
  );
}

function SidePanel({ tag, suggestion, byId, tags }) {
  const key = (n) => n.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase().replace(/[^\p{L}\p{N}]+/gu, "");
  const k = key(tag.name);
  const alike = k.length >= 4 ? tags.filter((t) => t.id !== tag.id && (key(t.name).includes(k) || (key(t.name).length >= 4 && k.includes(key(t.name))))).slice(0, 8) : [];
  const children = tags.filter((t) => t.parentIds.includes(tag.id));
  return (
    <div className="tgo-panel">
      <h4>{tag.name}</h4>
      <p className="tgo-small"><a href={`/tag/${tag.id}`} target="_blank" rel="noreferrer">Open the tag</a></p>
      {tag.stashCategory ? <p className="tgo-small">StashDB category: <b>{tag.stashCategory}</b></p> : null}
      {tag.stashDescription || tag.description ? <p className="tgo-small tgo-muted">{tag.stashDescription || tag.description}</p> : null}
      {tag.examples.length ? (
        <>
          <div className="tgo-label">On videos such as</div>
          <div className="tgo-examples">
            {tag.examples.map((v) => (
              <a key={v.id} href={`/video/${v.id}`} target="_blank" rel="noreferrer" className="tgo-example">
                <img src={`/api/stream/video/${v.id}/screenshot`} alt="" loading="lazy" onError={(e) => { e.currentTarget.style.display = "none"; }} />
                <span>{v.title}</span>
              </a>
            ))}
          </div>
        </>
      ) : null}
      {suggestion?.action === "merge" ? <p className="tgo-small">Merging moves its links to {byId.get(suggestion.targetId)?.name}, and its name becomes an alias there.</p> : null}
      {suggestion?.action === "tidy" && suggestion.removeAliases ? (
        <><div className="tgo-label">Aliases to remove</div><ul className="tgo-small tgo-list">{Object.entries(suggestion.removeAliases).map(([a, why]) => <li key={a}><b>{a}</b>: {why}</li>)}</ul></>
      ) : null}
      {suggestion?.action === "split" ? <p className="tgo-small">Splitting puts {(suggestion.partIds || []).map((id) => byId.get(id)?.name).join(" and ")} on its videos, performers and segments, then removes it. On a segment, the part in Acts or Positions becomes its tag and the others become extra tags.</p> : null}
      {alike.length ? (<><div className="tgo-label">Similar names</div><ul className="tgo-small tgo-list">{alike.map((t) => <li key={t.id}>{t.name} <span className="tgo-muted">({t.videos})</span></li>)}</ul></>) : null}
      {children.length ? (<><div className="tgo-label">Its children</div><p className="tgo-small">{children.map((c) => c.name).join(", ")}</p></>) : null}
    </div>
  );
}

// ---------- Apply a stage ----------

const APPLY_NOTE = {
  merge: "Only tags you decided change, through Cove's own tag API. Cove moves the merged tags' links, keeps their names as aliases and rewrites saved filters that point at them. Then the renames run; a renamed tag keeps its old name as an alias, so searches and Cadence's montage rules still find it.",
  split: "The parts go on the tag's videos, performers, images and galleries. On a video segment the part in a timed group (Acts, then Positions) becomes the segment's tag and the others become extra tags. Then the tag is merged into that part, so saved filters follow. Its name doesn't stay as an alias, so a scraper that brings it back makes a new tag, and the next scan suggests the split again.",
  tidy: "Names whose spacing or capitals change keep no alias of the old spelling, since Cove ignores case. Removed aliases come back with Undo. A scraper that sends a removed spelling makes a new tag, which the next Merge step suggests merging back.",
  group: "Only tags you decided change. The steps run in this order. Performer traits go to the woman of each video by default when there is exactly one.",
};

function ApplyPage({ stage, state, coveGroups, flush, reload, updatePlan }) {
  const { plan, scan } = state;
  const steps = useMemo(() => buildSteps(plan, scan.tags, coveGroups, stage), [plan, scan.tags, coveGroups, stage]);
  const problems = useMemo(() => checks(scan.tags, plan.decisions || {}, plan.groups, stage), [scan.tags, plan, stage]);
  const byId = useMemo(() => new Map(scan.tags.map((t) => [t.id, t])), [scan.tags]);
  const blocked = Object.keys(problems).length;
  const [running, setRunning] = useState(null);
  const [result, setResult] = useState(null);
  const [open, setOpen] = useState(null);
  const stop = useRef(false);

  const apply = async (only) => {
    const chosen = steps.filter((s) => s.items.length && (only == null || s.kind === only));
    if (!chosen.length) return;
    const total = chosen.reduce((a, s) => a + s.items.length, 0);
    if (!window.confirm(`Apply ${chosen.map((s) => `${s.title.toLowerCase()} (${s.items.length})`).join(", ")}? You can undo it under History.`)) return;
    await flush();
    stop.current = false;
    const record = { id: Date.now().toString(36), at: new Date().toISOString(), summary: describeSteps(only == null ? steps : chosen), steps: [], finished: false };
    const save = (r) => api("PUT", BASE + "/runs", r);
    await save(record);
    const groupIds = {};
    let before = 0;
    try {
      for (const step of chosen) {
        setRunning({ title: step.title, done: 0, total: step.items.length, overall: before, all: total });
        await runStep(step, {
          api, record, save, groupIds, stopped: () => stop.current,
          progress: (done, n) => setRunning({ title: step.title, done, total: n, overall: before + done, all: total }),
        });
        before += step.items.length;
        if (stop.current) break;
      }
      record.finished = !stop.current;
    } catch (e) {
      record.steps.push({ kind: "error", title: "Stopped", done: [], problems: [e.message] });
    } finally {
      await save(record).catch(() => {});
      setRunning(null);
      setResult(record);
      // The plan's tags changed: scan again so the review shows Cove as it is now.
      await api("POST", BASE + "/scan", {}).catch(() => {});
      await reload();
    }
  };

  return (
    <section className="tgo-section tgo-apply">
      <h3>Apply {STAGES.find(([k]) => k === stage)[1].replace(/^\d\. /, "").toLowerCase()}</h3>
      <p><b>{describeSteps(steps)}</b></p>
      <p className="tgo-muted">{APPLY_NOTE[stage]}</p>
      {blocked ? (
        <div className="tgo-problems">
          <b>{plural(blocked, "tag")} need a fix before Apply:</b>
          <ul>{Object.entries(problems).slice(0, 20).map(([id, list]) => <li key={id}>{byId.get(Number(id))?.name}: {list.join(" ")}</li>)}</ul>
          {stage === "merge" && Object.values(problems).some((l) => l.some((t) => t.includes("circle"))) ? (
            <button type="button" className={SECONDARY} onClick={() => updatePlan((p) => ({ ...p, decisions: breakLoops(p.decisions || {}, state.suggestions?.merge || {}) }))}>
              Take back the merges that go round in a circle
            </button>
          ) : null}
        </div>
      ) : null}
      <ol className="tgo-steps">
        {steps.map((s) => (
          <li key={s.kind}>
            <div className="tgo-row">
              <button type="button" className="tgo-link" onClick={() => setOpen(open === s.kind ? null : s.kind)} disabled={!s.items.length}>
                {s.title}: {s.kind === "merge" ? `${plural(s.items.reduce((a, m) => a + m.sources.length, 0), "tag")} into ${s.items.length}` : plural(s.items.length, s.kind === "groups" ? "group" : "tag")}
              </button>
              <button type="button" className={SMALL} disabled={!s.items.length || !!running || blocked > 0} onClick={() => apply(s.kind)}>Apply this step</button>
            </div>
            {open === s.kind ? <StepItems step={s} plan={plan} /> : null}
          </li>
        ))}
      </ol>
      <div className="tgo-row">
        <button type="button" className={PRIMARY} disabled={!!running || blocked > 0 || steps.every((s) => !s.items.length)} onClick={() => apply(null)}>{steps.length > 1 ? "Apply all of it" : "Apply"}</button>
        {running ? <button type="button" className={SECONDARY} onClick={() => { stop.current = true; }}>Stop</button> : null}
      </div>
      {running ? (
        <div className="tgo-progress">
          <div>{running.title}: {running.done} of {running.total}</div>
          <div className="tgo-bar"><div style={{ width: `${Math.round((100 * running.overall) / Math.max(1, running.all))}%` }} /></div>
        </div>
      ) : null}
      {result ? <RunResult run={result} /> : null}
    </section>
  );
}

function StepItems({ step, plan }) {
  const groupName = Object.fromEntries(plan.groups.map((g) => [g.key, g.name]));
  const target = Object.fromEntries(TRAIT_TARGETS);
  const line = (i) => {
    switch (step.kind) {
      case "groups": return i.name;
      case "regroup": return `${i.name} → ${groupName[i.group]}`;
      case "reparent": return `${i.name}: ${i.parentIds.length} parents`;
      case "rename": return `${i.name} → ${i.newName}`;
      case "merge": return `${i.sources.map((s) => s.name).join(", ")} → ${i.name}`;
      case "split": return `${i.name} → ${i.parts.join(" + ")}${i.segments ? ` (${plural(i.segments, "segment")})` : ""}`;
      case "length": return `${i.name}: ${i.seconds} s`;
      case "traits": return `${i.name} (${plural(i.videos, "video")}) → ${target[i.target]}`;
      case "delete": return i.name;
      case "fixname": return `${i.name} → ${i.newName}`;
      case "aliases": return `${i.name}: ${i.remove.join(", ")}`;
      default: return "";
    }
  };
  return (
    <ul className="tgo-items">
      {step.items.slice(0, 100).map((i, n) => <li key={n}>{line(i)}</li>)}
      {step.items.length > 100 ? <li className="tgo-muted">and {step.items.length - 100} more</li> : null}
    </ul>
  );
}

function RunResult({ run }) {
  const problems = run.steps.flatMap((s) => s.problems.map((p) => `${s.title}: ${p}`));
  const changed = run.steps.reduce((a, s) => a + s.done.length, 0);
  return (
    <div className="tgo-result">
      <b>{run.finished ? "Done." : "Stopped."}</b> {plural(changed, "change")} made{problems.length ? `, ${plural(problems.length, "problem")}` : ""}. Undo it under History.
      {problems.length ? <ul>{problems.slice(0, 30).map((p, i) => <li key={i}>{p}</li>)}</ul> : null}
    </div>
  );
}

// ---------- 5. History ----------

function HistoryPage({ reload }) {
  const [runs, setRuns] = useState(null);
  const [busy, setBusy] = useState(null);
  const [message, setMessage] = useState("");
  const load = useCallback(async () => setRuns(await api("GET", BASE + "/runs")), []);
  useEffect(() => { load().catch((e) => setMessage(e.message)); }, [load]);
  if (!runs) return <p className="tgo-muted">Loading…</p>;
  const list = [...runs].reverse();
  const newest = list.find((r) => !r.undone);

  const undo = async (run) => {
    if (!window.confirm(`Undo the run of ${new Date(run.at).toLocaleString()}? Merged and deleted tags are made again and put back on their videos, performers, images and galleries.`)) return;
    setBusy({ done: 0, total: 1 });
    try {
      const problems = await undoRun(run, { api, progress: (done, total) => setBusy({ done, total }) });
      await api("PUT", BASE + "/runs", { ...run, undone: new Date().toISOString(), undoProblems: problems });
      setMessage(problems.length ? `Undone, with ${plural(problems.length, "problem")}: ${problems.slice(0, 5).join(" ")}` : "Undone.");
      await api("POST", BASE + "/scan", {}).catch(() => {});
      await load();
      await reload();
    } catch (e) {
      setMessage(e.message);
    } finally {
      setBusy(null);
    }
  };

  return (
    <section className="tgo-section">
      <p className="tgo-muted">The last 20 runs. Undo takes back the newest run that isn't undone yet; undo runs newest first. Links added after a run stay, and segments that moved in a merge stay on the surviving tag.</p>
      {message ? <p>{message}</p> : null}
      {busy ? <div className="tgo-progress"><div>Undoing: {busy.done} of {busy.total}</div><div className="tgo-bar"><div style={{ width: `${Math.round((100 * busy.done) / Math.max(1, busy.total))}%` }} /></div></div> : null}
      {list.length === 0 ? <p className="tgo-muted">Nothing applied yet.</p> : (
        <table className="tgo-table">
          <thead><tr><th>When</th><th>What</th><th>Changes</th><th /></tr></thead>
          <tbody>
            {list.map((run) => (
              <tr key={run.id}>
                <td className="tgo-nowrap">{new Date(run.at).toLocaleString()}</td>
                <td>{run.summary}{run.finished ? "" : " (stopped)"}{run.undone ? <div className="tgo-muted">Undone {new Date(run.undone).toLocaleString()}</div> : null}</td>
                <td>{run.steps.reduce((a, s) => a + s.done.length, 0)}</td>
                <td>{run === newest ? <button type="button" className={SMALL} disabled={!!busy} onClick={() => undo(run)}>Undo</button> : null}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}

export default {
  components: { TagOrganizerPage },
};
