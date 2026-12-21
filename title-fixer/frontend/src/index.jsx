// Title Fixer: goes through videos whose title is only the file name. A button in the Videos toolbar takes what the
// list shows; the bulk and toolbar actions take the videos they are used on.
import React from "@cove/runtime/react";
import { createRoot } from "@cove/runtime/react-dom-client";
import { useQueryClient } from "@cove/runtime/react-query";
import { extensionFetch } from "@cove/runtime/api";
import { EXTENSION_ID, KINDS, SOURCES, describe, insertAt, kindInList, nextOpen, plural, queueQuery, readListFilters } from "./logic.js";
import "./style.css";

const { useCallback, useEffect, useRef, useState } = React;
const BASE = `/api/extensions/${EXTENSION_ID}`;
const PAGE = 24;

async function api(method, path, body) {
  const response = await extensionFetch(path, {
    method,
    headers: body ? { "Content-Type": "application/json" } : undefined,
    body: body ? JSON.stringify(body) : undefined,
    timeoutMs: 120_000,
  });
  const text = await response.text();
  if (!response.ok) {
    let message = text.trim();
    try {
      const parsed = JSON.parse(message);
      message = parsed.error || parsed.message || parsed.detail || parsed.title || message;
    } catch { /* not JSON */ }
    throw new Error(message ? String(message).slice(0, 300) : `Cove answered HTTP ${response.status}`);
  }
  return text ? JSON.parse(text) : {};
}

const PRIMARY = "inline-flex h-9 items-center gap-1.5 rounded-lg bg-accent px-4 text-sm text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-60";
const SECONDARY = "inline-flex h-9 items-center gap-1.5 rounded-lg border border-border bg-card px-3 text-sm transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";
const SMALL = "inline-flex h-7 items-center rounded-md border border-border bg-card px-2 text-xs transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";

/** Opens the editor over the page. Resolves with the number of saved titles once it is closed. */
function openFixer(props) {
  return new Promise((resolve) => {
    const host = document.createElement("div");
    document.body.appendChild(host);
    const root = createRoot(host);
    const close = (count) => {
      root.unmount();
      host.remove();
      resolve(count);
    };
    root.render(<Fixer {...props} onClose={close} />);
  });
}

function Fixer({ ids: given, list, onClose }) {
  const [kind, setKind] = useState(() => (list && kindInList(readListFilters(list.search).objectFilter)) || "needs");
  const [ids, setIds] = useState(given ?? null);
  const [index, setIndex] = useState(0);
  const [videos, setVideos] = useState({});
  const [drafts, setDrafts] = useState({});
  const [saved, setSaved] = useState({});
  const [last, setLast] = useState(null);
  const [view, setView] = useState("one");
  const [error, setError] = useState("");
  const asked = useRef(new Set());
  const dialog = useRef(null);
  const savedCount = Object.keys(saved).length;

  useEffect(() => {
    if (given) return undefined;
    let cancelled = false;
    setIds(null);
    setError("");
    api("POST", "/api/videos/find-ids", queueQuery({ ...list, kind }))
      .then((r) => { if (!cancelled) { setIds(r.ids ?? []); setIndex(0); } })
      .catch((e) => { if (!cancelled) { setError(e.message); setIds([]); } });
    return () => { cancelled = true; };
  }, [given, list, kind]);

  // Loads what is shown and a few videos ahead, so the next one is there at once.
  const load = useCallback(async (wanted) => {
    const missing = wanted.filter((id) => id && !asked.current.has(id));
    if (!missing.length) return;
    missing.forEach((id) => asked.current.add(id));
    try {
      const found = (await api("POST", BASE + "/videos", { ids: missing })).videos ?? [];
      const byId = Object.fromEntries(found.map((v) => [v.id, v]));
      setVideos((all) => ({ ...all, ...Object.fromEntries(missing.map((id) => [id, byId[id] ?? { id, gone: true }])) }));
      setDrafts((all) => {
        const next = { ...all };
        for (const v of found) if (next[v.id] === undefined) next[v.id] = v.kind === "own" ? v.title ?? "" : v.prefill ?? "";
        return next;
      });
    } catch (e) {
      missing.forEach((id) => asked.current.delete(id));
      setError(e.message);
    }
  }, []);

  const pageStart = Math.floor(index / PAGE) * PAGE;
  useEffect(() => {
    if (!ids?.length) return;
    load(view === "list" ? ids.slice(pageStart, pageStart + PAGE) : ids.slice(index, index + 4));
  }, [ids, index, pageStart, view, load]);

  const write = async (id, title) => {
    await api("PUT", `/api/videos/${id}`, { title });
    // The title is saved by now; at worst the filter shows a title that still looks like a file name again.
    await api("POST", `${BASE}/keep/${id}`, { title }).catch(() => {});
  };

  const save = async (id, title) => {
    const text = title.trim();
    if (!text) return false;
    setError("");
    try {
      await write(id, text);
    } catch (e) {
      setError(`Could not save “${text}”: ${e.message}`);
      return false;
    }
    setDrafts((all) => ({ ...all, [id]: text }));
    // `before` stays the title the video had when the editor opened.
    setSaved((all) => ({ ...all, [id]: { before: all[id]?.before ?? videos[id]?.title ?? "", title: text } }));
    setLast(id);
    return true;
  };

  const undo = async (id) => {
    setError("");
    try {
      await api("PUT", `/api/videos/${id}`, { title: saved[id].before });
      await api("POST", `${BASE}/keep/${id}`, { title: null });
    } catch (e) {
      setError(`Could not undo: ${e.message}`);
      return;
    }
    setSaved(({ [id]: _gone, ...rest }) => rest);
    setLast(null);
    const at = ids.indexOf(id);
    if (at >= 0) setIndex(at);
  };

  const touched = useRef(0);
  touched.current = Math.max(touched.current, savedCount);
  const close = () => onClose(touched.current);

  useEffect(() => {
    // The page behind must not react to the keys typed here.
    const onKey = (e) => {
      if (e.key === "Escape") { e.preventDefault(); close(); }
      e.stopPropagation();
    };
    // On the element React listens on: any deeper and the editor's own fields would not get their keys.
    const element = dialog.current?.parentElement;
    element?.addEventListener("keydown", onKey);
    dialog.current?.focus();
    const overflow = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      element?.removeEventListener("keydown", onKey);
      document.body.style.overflow = overflow;
    };
  }, []);

  const total = ids?.length ?? 0;
  const id = ids?.[index];
  const finished = total > 0 && nextOpen(ids, saved, index) === -1;

  return (
    <div className="tfx-overlay" ref={dialog} tabIndex={-1}>
      <div className="tfx-dialog" role="dialog" aria-modal="true" aria-label="Fix titles">
        <header className="tfx-head">
          <h3>Fix titles</h3>
          {list ? (
            <select className="tfx-select" aria-label="Which titles" value={kind} onChange={(e) => setKind(e.target.value)}>
              {KINDS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
            </select>
          ) : null}
          <span className="tfx-muted tfx-count">
            {ids === null ? "Looking for videos…" : `${plural(total, "video")}${savedCount ? `, ${savedCount.toLocaleString()} saved` : ""}`}
          </span>
          {total > 1 ? (
            <div className="tfx-tabs" role="group" aria-label="View">
              <button type="button" aria-pressed={view === "one"} onClick={() => setView("one")}>One by one</button>
              <button type="button" aria-pressed={view === "list"} onClick={() => setView("list")}>List</button>
            </div>
          ) : null}
          <button type="button" className={SMALL} onClick={close}>Close</button>
        </header>
        {error ? <p className="tfx-error" role="alert">{error}</p> : null}
        {last && saved[last] ? (
          <p className="tfx-saved" role="status">
            <span>Saved “{saved[last].title}”</span>
            <button type="button" className="tfx-link" onClick={() => undo(last)}>Undo</button>
          </p>
        ) : null}
        {ids !== null && !total && !error ? (
          <p className="tfx-empty">No videos {list ? "in this list " : ""}with a title to fix.</p>
        ) : null}
        {total && view === "one" ? (
          <One key={id} id={id} video={videos[id]} draft={drafts[id] ?? ""} saved={saved[id]} finished={finished}
            position={`${(index + 1).toLocaleString()} of ${total.toLocaleString()}`}
            onDraft={(text) => setDrafts((all) => ({ ...all, [id]: text }))}
            onSave={async (text) => {
              if (!(await save(id, text))) return;
              const next = nextOpen(ids, { ...saved, [id]: true }, index);
              if (next >= 0) setIndex(next);
            }}
            onMove={total > 1 ? (step) => setIndex((i) => (i + step + total) % total) : null} />
        ) : null}
        {total && view === "list" ? (
          <List ids={ids.slice(pageStart, pageStart + PAGE)} videos={videos} drafts={drafts} saved={saved} onSave={save}
            onDraft={(rowId, text) => setDrafts((all) => ({ ...all, [rowId]: text }))}
            page={pageStart / PAGE + 1} pages={Math.ceil(total / PAGE)} onPage={(p) => setIndex((p - 1) * PAGE)} />
        ) : null}
      </div>
    </div>
  );
}

function One({ id, video, draft, saved, finished, position, onDraft, onSave, onMove }) {
  const input = useRef(null);
  const [busy, setBusy] = useState(false);
  const ready = !!video && !video.gone;

  useEffect(() => {
    if (!ready) return;
    input.current?.focus();
    input.current?.select();
  }, [ready]);

  const submit = async (text) => {
    if (busy || !text.trim()) return;
    setBusy(true);
    await onSave(text);
    setBusy(false);
  };

  const insert = (text) => {
    const field = input.current;
    const next = insertAt(draft, text, field?.selectionStart, field?.selectionEnd);
    onDraft(next.value);
    requestAnimationFrame(() => { field?.focus(); field?.setSelectionRange(next.caret, next.caret); });
  };

  const onKeyDown = (e) => {
    if (e.nativeEvent.isComposing) return;
    if (e.key === "Enter") { e.preventDefault(); submit(draft); }
    else if (e.altKey && /^[1-9]$/.test(e.key) && video.suggestions[e.key - 1]) { e.preventDefault(); onDraft(video.suggestions[e.key - 1].title); }
    else if (onMove && (e.key === "PageDown" || e.key === "PageUp")) { e.preventDefault(); onMove(e.key === "PageDown" ? 1 : -1); }
  };

  if (!video) return <p className="tfx-empty">Loading…</p>;
  if (video.gone) return (
    <div className="tfx-empty"><p>This video is gone.</p>{onMove ? <button type="button" className={SECONDARY} onClick={() => onMove(1)}>Next</button> : null}</div>
  );

  const names = [...video.performers, video.studio, video.date].filter(Boolean);
  return (
    <div className="tfx-one">
      <Preview id={id} version={video.version} />
      <div className="tfx-side">
        <div>
          <p className="tfx-label">{video.title ? "Title now" : "No title, Cove shows the file name"}</p>
          <p className="tfx-now">{video.title || video.fileName || "Untitled"}</p>
          <p className="tfx-muted tfx-small tfx-path" title={video.path}>{video.path}</p>
          <p className="tfx-muted tfx-small">{describe(video)}</p>
        </div>
        <label className="tfx-field">
          <span className="tfx-label">New title</span>
          <input ref={input} type="text" value={draft} placeholder="Type a title" onChange={(e) => onDraft(e.target.value)} onKeyDown={onKeyDown} />
        </label>
        {video.suggestions.length ? (
          <div className="tfx-suggestions">
            {video.suggestions.map((s, i) => (
              <button key={s.source + s.title} type="button" aria-pressed={draft === s.title} title={`Alt+${i + 1}`} onClick={() => { onDraft(s.title); input.current?.focus(); }}>
                <span>{s.title}</span>
                <span className="tfx-muted tfx-small">{SOURCES[s.source]}</span>
              </button>
            ))}
          </div>
        ) : null}
        {names.length || video.tags.length ? (
          <div>
            <p className="tfx-label">Add to the title</p>
            <div className="tfx-chips">
              {names.map((n) => <button key={"n" + n} type="button" onClick={() => insert(n)}>{n}</button>)}
              {video.tags.slice(0, 20).map((n) => <button key={"t" + n} type="button" className="tfx-tag" onClick={() => insert(n)}>{n}</button>)}
            </div>
          </div>
        ) : null}
        <footer className="tfx-foot">
          <button type="button" className={PRIMARY} disabled={busy || !draft.trim()} onClick={() => submit(draft)}>
            {busy ? "Saving…" : onMove && !finished ? "Save and next" : "Save"}
          </button>
          {onMove ? <button type="button" className={SECONDARY} onClick={() => onMove(-1)}>Back</button> : null}
          {onMove ? <button type="button" className={SECONDARY} onClick={() => onMove(1)}>Skip</button> : null}
          {saved ? null : (
            <button type="button" className={SECONDARY} disabled={busy || !(video.title || video.fileName)}
              title="Keep the title as it is and take the video off the list"
              onClick={() => submit(video.title || video.fileName.replace(/\.[^.]{1,5}$/, ""))}>Keep as it is</button>
          )}
          <span className="tfx-muted tfx-small">{position}</span>
        </footer>
        <p className="tfx-muted tfx-small tfx-keys">
          <kbd>Enter</kbd> save{onMove ? <> · <kbd>Page Down</kbd> skip · <kbd>Page Up</kbd> back</> : null}{video.suggestions.length ? <> · <kbd>Alt</kbd>+<kbd>1</kbd>… suggestion</> : null} · <kbd>Esc</kbd> close
        </p>
      </div>
    </div>
  );
}

/** Cove's preview clip on a loop when there is one, else the cover. Play switches to the whole video. */
function Preview({ id, version }) {
  const [mode, setMode] = useState("clip");
  const [failed, setFailed] = useState(false);
  const cover = `/api/stream/video/${id}/screenshot?v=${version}`;
  return (
    <div className="tfx-preview">
      <div className="tfx-screen">
        {mode === "clip" ? <video src={`/api/stream/video/${id}/preview`} poster={cover} autoPlay muted loop playsInline onError={() => setMode("cover")} /> : null}
        {mode === "cover" ? <img src={cover} alt="" /> : null}
        {mode === "video" ? <video src={`/api/stream/video/${id}`} poster={cover} autoPlay muted controls playsInline onError={() => { setFailed(true); setMode("cover"); }} /> : null}
      </div>
      <div className="tfx-foot">
        {mode !== "video" && !failed ? <button type="button" className={SMALL} onClick={() => setMode("video")}>Play the video</button> : null}
        {failed ? <span className="tfx-muted tfx-small">The browser can't play this file directly.</span> : null}
        <a className="tfx-link tfx-small" href={`/video/${id}`} target="_blank" rel="noreferrer">Open its page</a>
      </div>
    </div>
  );
}

function List({ ids, videos, drafts, saved, onSave, onDraft, page, pages, onPage }) {
  const [busy, setBusy] = useState(false);
  const rows = useRef({});
  const open = ids.filter((id) => {
    const text = drafts[id]?.trim();
    return text && videos[id] && !videos[id].gone && text !== (saved[id]?.title ?? videos[id].title);
  });

  const saveAll = async () => {
    setBusy(true);
    for (const id of open) if (!(await onSave(id, drafts[id]))) break;
    setBusy(false);
  };

  const onKeyDown = async (e, i) => {
    if (e.nativeEvent.isComposing || busy) return;
    const step = e.key === "ArrowDown" ? 1 : e.key === "ArrowUp" ? -1 : 0;
    if (e.key !== "Enter" && !step) return;
    e.preventDefault();
    if (e.key === "Enter" && !(await onSave(ids[i], drafts[ids[i]] ?? ""))) return;
    const next = rows.current[ids[i + (step || 1)]];
    next?.focus();
    next?.select();
  };

  return (
    <>
      <div className="tfx-rows">
        {ids.map((id, i) => {
          const video = videos[id];
          return (
            <div key={id} className="tfx-row">
              <img src={`/api/stream/video/${id}/screenshot?max=160`} alt="" loading="lazy" />
              <div className="tfx-row-now">
                <span title={video?.path}>{!video ? "Loading…" : video.gone ? "This video is gone." : video.title || video.fileName || "Untitled"}</span>
                <span className="tfx-muted tfx-small">{video && !video.gone ? [describe(video), video.performers.join(", ")].filter(Boolean).join(" · ") : ""}</span>
              </div>
              <input ref={(el) => { rows.current[id] = el; }} type="text" aria-label="New title" placeholder="Type a title" disabled={!video || video.gone}
                value={drafts[id] ?? ""} onChange={(e) => onDraft(id, e.target.value)} onKeyDown={(e) => onKeyDown(e, i)} />
              <span className="tfx-row-state">{saved[id] && saved[id].title === drafts[id]?.trim() ? "Saved" : ""}</span>
            </div>
          );
        })}
      </div>
      <footer className="tfx-foot">
        <button type="button" className={PRIMARY} disabled={busy || !open.length} onClick={saveAll}>{busy ? "Saving…" : `Save ${plural(open.length, "title")}`}</button>
        {pages > 1 ? (
          <>
            <button type="button" className={SECONDARY} disabled={page <= 1 || busy} onClick={() => onPage(page - 1)}>Previous page</button>
            <button type="button" className={SECONDARY} disabled={page >= pages || busy} onClick={() => onPage(page + 1)}>Next page</button>
            <span className="tfx-muted tfx-small">Page {page.toLocaleString()} of {pages.toLocaleString()}</span>
          </>
        ) : null}
        <span className="tfx-muted tfx-small">Clear a field to leave that video out. <kbd>Enter</kbd> saves one row.</span>
      </footer>
    </>
  );
}

// Cove passes the list's context ({ pageKey, filter, … }) as props.
export function FixTitlesButton(props) {
  const queryClient = useQueryClient();
  const filter = props.filter ?? props.context?.filter;
  const open = async () => {
    const count = await openFixer({ list: { search: window.location.search, filter: filter ?? {} } });
    if (count) queryClient.invalidateQueries({ queryKey: ["videos"] });
  };
  return (
    <button type="button" onClick={open} title="Give the videos in this list a proper title, where it is only the file name"
      className="inline-flex h-9 items-center rounded-lg border border-border bg-card px-3 text-sm transition-colors hover:border-accent sm:h-8 sm:text-xs">
      Fix titles
    </button>
  );
}

async function fixTitles(_action, payload) {
  const ids = [...new Set((payload?.entityIds ?? payload?.selectedIds ?? []).map(Number).filter((id) => id > 0))];
  if (!ids.length) return { cancelled: true };
  const count = await openFixer({ ids });
  return count ? { message: `Saved ${plural(count, "title")}.` } : { cancelled: true };
}

export default {
  components: { FixTitlesButton },
  actionHandlers: { fixTitles },
};
