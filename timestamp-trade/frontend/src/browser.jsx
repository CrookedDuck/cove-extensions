// The Timestamp Trade page: look videos up, see what the site has for each, and save only what is ticked.
import React from "@cove/runtime/react";
import { navigateToUrl } from "@cove/runtime/components";
import { call } from "./api.js";
import { canPick, choiceOf, clock, firstPicks, losesOwn, markerNote, pickCount, pickable, setReplace, toggle } from "./pick.js";
import { plural } from "./trade.js";

const { useEffect, useRef, useState } = React;
// The site is asked twice per video, with pauses, and a running job may be ahead of us.
const SLOW = { timeoutMs: 180_000 };

/** Opened from a video or a selection, the address names the videos. */
const askedFor = () => new URLSearchParams(window.location.search).get("videos");

const name = video => video.title || video.fileName || `Video ${video.id}`;

export function TimestampTradeBrowser() {
  const [ids, setIds] = useState(askedFor);
  const [show, setShow] = useState(ids ? "all" : "without");
  const [text, setText] = useState("");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [list, setList] = useState(null);
  const [found, setFound] = useState({});
  const [picks, setPicks] = useState({});
  const [open, setOpen] = useState({});
  const [state, setState] = useState({});
  const [running, setRunning] = useState("");
  const [error, setError] = useState("");
  const stop = useRef(false);
  const started = useRef(false);

  useEffect(() => {
    const timer = setTimeout(() => { setQuery(text.trim()); setPage(1); }, 350);
    return () => clearTimeout(timer);
  }, [text]);

  useEffect(() => {
    let current = true;
    setError("");
    const params = new URLSearchParams({ show, q: query, page });
    if (ids) params.set("ids", ids);
    call(`/browse?${params}`).then(result => { if (current) setList(result); }, e => { if (current) { setList(null); setError(e.message); } });
    return () => { current = false; };
  }, [ids, show, query, page]);

  // Leaving the page ends a run after the video it is at.
  useEffect(() => () => { stop.current = true; }, []);

  const put = (setter, id, value) => setter(all => ({ ...all, [id]: value }));

  function take(id, preview, chosen) {
    put(setFound, id, preview);
    put(setPicks, id, preview.found ? chosen ?? firstPicks(preview) : undefined);
    setList(all => all && { ...all, items: all.items.map(v => v.id === id && preview.found ? { ...v, markers: preview.existing } : v) });
  }

  async function lookUp(video, expand) {
    put(setState, video.id, { busy: "Looking it up…" });
    try {
      const preview = await call(`/videos/${video.id}/preview`, "POST", undefined, SLOW);
      take(video.id, preview);
      put(setState, video.id, {});
      if (expand && preview.found) put(setOpen, video.id, true);
      return true;
    } catch (e) {
      put(setState, video.id, { error: e.message });
      return false;
    }
  }

  async function save(video) {
    const preview = found[video.id];
    put(setState, video.id, { busy: "Saving…" });
    try {
      const { message, jobId } = await call(`/videos/${video.id}/save`, "POST", choiceOf(preview, picks[video.id]), SLOW);
      const said = jobId ? `${message === "Nothing new." ? "" : message + " "}The pictures follow under Jobs.` : message;
      // From here on what was saved is there, so nothing stays ticked.
      const after = await call(`/videos/${video.id}/preview?cached=true`, "POST", undefined, SLOW);
      take(video.id, after, { replace: false, markers: [], urls: [], groups: [], galleries: [], pictures: false });
      put(setState, video.id, { done: said });
      return true;
    } catch (e) {
      put(setState, video.id, { error: e.message });
      return false;
    }
  }

  const sure = videos => {
    const own = videos.reduce((sum, v) => sum + losesOwn(found[v.id], picks[v.id]), 0);
    return !own || window.confirm(`This deletes ${plural(own, "marker")} that you made yourself or imported. Go on?`);
  };

  /** One after another. After three failures in a row the site is most likely down, so that ends it. */
  async function each(videos, label, work) {
    stop.current = false;
    let failures = 0;
    for (const [i, video] of videos.entries()) {
      if (stop.current || failures >= 3) break;
      setRunning(`${label} ${i + 1} of ${videos.length}…`);
      failures = await work(video) ? 0 : failures + 1;
    }
    setRunning("");
  }

  const videos = list?.items ?? [];
  const unseen = videos.filter(v => !found[v.id]);
  const ticked = videos.filter(v => found[v.id]?.found && pickCount(picks[v.id]) > 0);
  const total = ticked.reduce((sum, v) => sum + pickCount(picks[v.id]), 0);
  const lookUpAll = () => each(unseen, "Looking up", video => lookUp(video, unseen.length <= 3));
  const saveAll = () => { if (sure(ticked)) each(ticked, "Saving", save); };
  const change = (setter, value) => { setter(value); setPage(1); };

  // Somebody picked these videos to look them up, so start with that.
  useEffect(() => {
    if (!ids || !list || started.current) return;
    started.current = true;
    lookUpAll();
  }, [ids, list]);

  return <div className="tt-page tt-browser">
    <header className="tt-tools">
      <h1>Timestamp Trade</h1>
      <a href="/settings/timestamp-trade" onClick={go}>Settings</a>
    </header>
    <p>See what timestamp.trade has for a video before anything is saved, and save only what you tick.</p>
    <div className="tt-tools">
      {ids ? <button type="button" disabled={!!running} onClick={() => { setIds(null); change(setShow, "without"); }}>Show the whole library</button> : <>
        <select aria-label="Which videos" value={show} disabled={!!running} onChange={event => change(setShow, event.target.value)}>
          <option value="without">Videos without markers</option>
          <option value="with">Videos with markers</option>
          <option value="all">All videos</option>
        </select>
        <input type="text" aria-label="Search" placeholder="Title, performer, studio or tag" value={text} disabled={!!running} onChange={event => setText(event.target.value)} />
      </>}
      {list && <span className="tt-muted">{plural(list.total, "video")}</span>}
    </div>
    <div className="tt-tools tt-bar">
      <button type="button" disabled={!!running || !unseen.length} onClick={lookUpAll}>Look up {ids ? "these videos" : "this page"}</button>
      <button type="button" className="tt-primary" disabled={!!running || !total} onClick={saveAll}>
        {total ? `Save ${plural(total, "ticked item")} in ${plural(ticked.length, "video")}` : "Save what is ticked"}
      </button>
      {running && <><span role="status">{running}</span><button type="button" onClick={() => { stop.current = true; }}>Stop</button></>}
    </div>
    {error && <p role="alert">{error}</p>}
    {!list && !error && <p>Loading…</p>}
    {list && !videos.length && <p className="tt-muted">No videos here. Only videos with a StashDB or other metadata server ID can be looked up.</p>}
    <div className="tt-list">
      {videos.map(video => <Row key={video.id} video={video} preview={found[video.id]} picks={picks[video.id]} state={state[video.id] ?? {}}
        open={!!open[video.id]} locked={!!running || !!state[video.id]?.busy}
        onOpen={() => setOpen(all => ({ ...all, [video.id]: !all[video.id] }))}
        onLookUp={() => lookUp(video, true)}
        onPicks={value => put(setPicks, video.id, value)}
        onSave={() => { if (sure([video])) save(video); }} />)}
    </div>
    {list?.pages > 1 && <div className="tt-tools">
      <button type="button" disabled={!!running || list.page <= 1} onClick={() => setPage(list.page - 1)}>Previous</button>
      <span>Page {list.page.toLocaleString("en-US")} of {list.pages.toLocaleString("en-US")}</span>
      <button type="button" disabled={!!running || list.page >= list.pages} onClick={() => setPage(list.page + 1)}>Next</button>
    </div>}
  </div>;
}

function go(event) {
  if (event.button || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  event.preventDefault();
  navigateToUrl(event.currentTarget.getAttribute("href"));
}

function Row({ video, preview, picks, state, open, locked, onOpen, onLookUp, onPicks, onSave }) {
  const facts = [video.studio, video.date, video.performers.slice(0, 4).join(", "), video.duration ? clock(video.duration) : "", video.markers ? plural(video.markers, "marker") : "no markers"];
  const fresh = preview?.found ? preview.markers.filter(m => m.state === "new").length : 0;
  const verdict = !preview ? "" : !preview.found ? preview.reason
    : fresh ? `${plural(fresh, "new marker")}` : preview.markers.length ? "No new markers" : "The site has no markers";
  return <article className="tt-row">
    <div className="tt-head">
      <a href={`/video/${video.id}`} target="_blank" rel="noreferrer"><img src={`/api/stream/video/${video.id}/screenshot?max=160`} alt="" loading="lazy" /></a>
      <div className="tt-name">
        <a href={`/video/${video.id}`} target="_blank" rel="noreferrer" title={video.fileName}>{name(video)}</a>
        <small>{facts.filter(Boolean).join(" · ")}</small>
        {state.busy && <small role="status">{state.busy}</small>}
        {state.done && <small role="status" className="tt-good">{state.done}</small>}
        {state.error && <small role="alert">{state.error}</small>}
      </div>
      {verdict && !state.busy && <span className={fresh ? "tt-good" : "tt-muted"}>{verdict}</span>}
      {preview?.found
        ? <button type="button" aria-expanded={open} onClick={onOpen}>{open ? "Hide" : "Show"}</button>
        : <button type="button" disabled={locked} onClick={onLookUp}>{preview ? "Try again" : "Look up"}</button>}
    </div>
    {open && preview?.found && picks && <Details video={video} preview={preview} picks={picks} locked={locked} onPicks={onPicks} onSave={onSave} />}
  </article>;
}

function Details({ video, preview, picks, locked, onPicks, onSave }) {
  const set = change => onPicks({ ...picks, ...change });
  const all = pickable(preview, picks.replace);
  const count = pickCount(picks);
  return <fieldset className="tt-details" disabled={locked}>
    <p>On the site: <a href={preview.url} target="_blank" rel="noopener noreferrer">{preview.title || "this video"}</a></p>
    {preview.markers.length > 0 && <>
      <div className="tt-tools">
        <h2>Markers</h2>
        <button type="button" disabled={picks.markers.length === all.length} onClick={() => set({ markers: all })}>All</button>
        <button type="button" disabled={!picks.markers.length} onClick={() => set({ markers: [] })}>None</button>
        {preview.existing > 0 && <select aria-label="What to do with the markers it has" value={picks.replace ? "replace" : "add"}
          onChange={event => onPicks(setReplace(preview, picks, event.target.value === "replace"))}>
          <option value="add">Keep the {plural(preview.existing, "marker")} it has</option>
          <option value="replace">Delete the {plural(preview.existing, "marker")} it has</option>
        </select>}
      </div>
      <ul className="tt-markers">
        {preview.markers.map((marker, i) => {
          const can = canPick(marker, picks.replace);
          const note = markerNote(marker, picks.replace);
          return <li key={i} className={can ? "" : "tt-off"}>
            <label>
              <input type="checkbox" disabled={!can} checked={picks.markers.includes(i)} onChange={() => set({ markers: toggle(picks.markers, i) })} />
              <b>{marker.tag}</b>
              {marker.title && marker.title !== marker.tag && <span>{marker.title}</span>}
              {note && <small>{note}</small>}
            </label>
            <a href={`/video/${video.id}?t=${Math.floor(marker.start)}`} target="_blank" rel="noreferrer" title="Play from here in a new tab">
              {clock(marker.start)}{marker.end ? `–${clock(marker.end)}` : ""}</a>
          </li>;
        })}
      </ul>
    </>}
    <Things title="URLs" items={preview.urls} picked={picks.urls} onChange={urls => set({ urls })}
      label={u => <a href={u.url} target="_blank" rel="noopener noreferrer">{u.url}</a>} />
    <Things title="Groups" items={preview.groups} picked={picks.groups} onChange={groups => set({ groups })}
      label={g => <>{g.title}{g.date ? ` (${g.date.slice(0, 4)})` : ""}{g.groupId ? null : <small>new group</small>}</>} />
    <Things title="Galleries" items={preview.galleries} picked={picks.galleries} onChange={galleries => set({ galleries })} label={g => g.title} />
    {preview.pictures.count > 0 && <div className="tt-things"><h2>Pictures</h2>
      <label><input type="checkbox" checked={picks.pictures} disabled={!preview.pictures.hasFolder} onChange={event => set({ pictures: event.target.checked })} />
        <span>Save {plural(preview.pictures.count, "picture")} as a gallery{preview.pictures.hasFolder ? null : <small>set a download folder in the settings first</small>}</span></label>
    </div>}
    <div className="tt-tools">
      <button type="button" className="tt-primary" disabled={!count} onClick={onSave}>{count ? `Save ${plural(count, "ticked item")}` : "Nothing ticked"}</button>
    </div>
  </fieldset>;
}

function Things({ title, items, picked, onChange, label }) {
  if (!items.length) return null;
  return <div className="tt-things"><h2>{title}</h2>
    {items.map((item, i) => <label key={i}>
      <input type="checkbox" disabled={item.have} checked={picked.includes(i)} onChange={() => onChange(toggle(picked, i))} />
      <span>{label(item)}{item.have && <small>already there</small>}</span>
    </label>)}
  </div>;
}
