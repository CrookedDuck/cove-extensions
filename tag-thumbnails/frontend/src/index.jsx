// Tag Thumbnails: a settings page that finds a picture for every tag without one, and a button on the tag page
// that offers pictures for that tag.
import React from "@cove/runtime/react";
import { createPortal } from "@cove/runtime/react-dom";
import { useQueryClient } from "@cove/runtime/react-query";
import { extensionFetch } from "@cove/runtime/api";
import {
  DEFAULT_SETTINGS, PICTURES, RANKS, RESOLUTIONS, applyRequest, assign, candidateKey, candidateUrl, previewUrl, describe, kindLabel, normalizeSettings,
  plural, runPool, setAll, undoable,
} from "./logic.js";
import "./style.css";

const { useCallback, useEffect, useMemo, useRef, useState } = React;
const BASE = "/api/extensions/io.github.crookedduck.tag-thumbnails";
const PAGE = 60;

async function api(method, path, body) {
  const response = await extensionFetch(path, {
    method,
    headers: body ? { "Content-Type": "application/json" } : undefined,
    body: body ? JSON.stringify(body) : undefined,
    timeoutMs: 180_000,
  });
  if (!response.ok) throw new Error(await errorText(response));
  const text = await response.text();
  return text ? JSON.parse(text) : {};
}

async function errorText(response) {
  let message = (await response.text()).trim();
  try {
    const parsed = JSON.parse(message);
    message = parsed.error || parsed.message || parsed.title || message;
  } catch { /* not JSON */ }
  return message ? String(message).slice(0, 300) : `Cove answered HTTP ${response.status}`;
}

/** Sets one tag's picture through Cove's tag image API and returns the stored image's id. */
async function setTagPicture(tagId, candidate) {
  const step = applyRequest(tagId, candidate);
  let response;
  if (step.kind === "upload") {
    let frame = await extensionFetch(step.from, { timeoutMs: 90_000 });
    if (!frame.ok && step.fallback) frame = await extensionFetch(step.fallback, { timeoutMs: 60_000 });
    if (!frame.ok) throw new Error(`The frame could not be read: ${await errorText(frame)}`);
    const blob = await frame.blob();
    const type = blob.type && blob.type.startsWith("image/") ? blob.type : "image/jpeg";
    const form = new FormData();
    form.append("file", new File([blob], `tag-${tagId}.jpg`, { type }));
    response = await extensionFetch(step.to, { method: "POST", body: form, timeoutMs: 60_000 });
  } else {
    response = await extensionFetch(step.to, {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(step.body),
      timeoutMs: 60_000,
    });
  }
  if (!response.ok) throw new Error(await errorText(response));
  const { blobId } = await response.json();
  if (!blobId) throw new Error("Cove did not say which picture it stored.");
  return blobId;
}

function newRunId() {
  return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`;
}

const PRIMARY = "inline-flex h-9 items-center gap-1.5 rounded-lg bg-accent px-4 text-sm text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-60";
const SECONDARY = "inline-flex h-9 items-center gap-1.5 rounded-lg border border-border bg-card px-3 text-sm transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";
const SMALL = "inline-flex h-7 items-center rounded-md border border-border bg-card px-2 text-xs transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";
const SELECT = "h-9 rounded-lg border border-border bg-card px-2 text-sm";
const INPUT = "h-9 rounded-lg border border-border bg-card px-3 text-sm";

// ---------- Settings page ----------

export function TagThumbnailsPage() {
  const [settings, setSettings] = useState(null);
  const [runs, setRuns] = useState([]);
  const [result, setResult] = useState(null);
  const [seed, setSeed] = useState(1);
  const [chosen, setChosen] = useState({});
  const [skipped, setSkipped] = useState({});
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [progress, setProgress] = useState(null);
  const [search, setSearch] = useState("");
  const [shown, setShown] = useState(PAGE);
  const stop = useRef(false);
  const saveTimer = useRef(null);

  useEffect(() => {
    api("GET", BASE + "/state")
      .then((s) => { setSettings(normalizeSettings(s.settings)); setRuns(s.runs ?? []); })
      .catch((e) => { setError(e.message); setSettings(DEFAULT_SETTINGS); });
  }, []);

  const change = useCallback((patch) => {
    setSettings((s) => {
      const next = { ...s, ...patch };
      clearTimeout(saveTimer.current);
      saveTimer.current = setTimeout(() => api("PUT", BASE + "/settings", next).catch(() => {}), 400);
      return next;
    });
  }, []);

  const find = useCallback(async (nextSeed = seed) => {
    setBusy("find");
    setError("");
    setNotice("");
    try {
      const r = await api("POST", BASE + "/candidates", {
        rank: settings.rank, seed: nextSeed, picture: settings.picture, images: settings.images,
        children: settings.children, which: settings.which, minResolution: settings.minResolution, perTag: 8, imageSlots: 2,
      });
      setResult(r);
      setChosen({});
      setSkipped({});
      setShown(PAGE);
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy("");
    }
  }, [settings, seed]);

  const tags = result?.tags ?? [];
  const picks = useMemo(() => assign(tags, { distinct: settings?.distinct, chosen, skipped }), [tags, settings?.distinct, chosen, skipped]);
  const withPick = tags.filter((t) => picks[t.id]);
  const none = tags.filter((t) => t.candidates.length === 0);
  const visible = useMemo(() => {
    const q = search.trim().toLowerCase();
    return tags.filter((t) => t.candidates.length > 0 && (!q || t.name.toLowerCase().includes(q)));
  }, [tags, search]);

  const apply = async () => {
    const items = withPick.map((t) => ({ tag: t, pick: picks[t.id] }));
    if (!items.length) return;
    stop.current = false;
    setBusy("apply");
    setError("");
    setNotice("");
    const run = { id: newRunId(), at: new Date().toISOString(), rank: settings.rank, items: [] };
    setProgress({ done: 0, total: items.length });
    const results = await runPool(items, 3, async ({ tag, pick }) => {
      const blobId = await setTagPicture(tag.id, pick);
      run.items.push({ tagId: tag.id, name: tag.name, kind: pick.kind, sourceId: pick.id, videoId: pick.videoId, before: tag.picture, blobId });
      return blobId;
    }, { onProgress: (done, total) => setProgress({ done, total }), shouldStop: () => stop.current });
    const failed = results.map((r, i) => (r && !r.ok ? `${items[i].tag.name}: ${r.error.message}` : null)).filter(Boolean);
    try {
      if (run.items.length) setRuns((await api("PUT", BASE + "/runs", run)).runs ?? []);
    } catch (e) {
      failed.push(`The run could not be saved for Undo: ${e.message}`);
    }
    setProgress(null);
    setBusy("");
    setNotice(`Set ${plural(run.items.length, "tag picture")}.${stop.current ? " Stopped before the rest." : ""}`);
    if (failed.length) setError(`${plural(failed.length, "problem")}: ${failed.slice(0, 5).join("; ")}${failed.length > 5 ? "…" : ""}`);
    // The tags that got a picture drop out of the next preview.
    const done = new Set(run.items.map((i) => i.tagId));
    setResult((r) => r && {
      ...r,
      tags: r.tags.filter((t) => !done.has(t.id)),
      counts: r.counts && {
        ...r.counts,
        none: r.counts.none - run.items.filter((i) => i.before === "none").length,
        scraped: r.counts.scraped - run.items.filter((i) => i.before === "scraped").length,
      },
    });
  };

  const undo = async (run) => {
    setBusy("undo");
    setError("");
    setNotice("");
    try {
      const current = (await api("POST", BASE + "/current", { ids: run.items.map((i) => i.tagId) })).tags ?? {};
      const items = undoable(run, current);
      const results = await runPool(items, 3, async (item) => {
        const response = await extensionFetch(`/api/tags/${item.tagId}/image`, { method: "DELETE", timeoutMs: 60_000 });
        if (!response.ok && response.status !== 404) throw new Error(await errorText(response));
        item.undone = true;
      });
      const kept = run.items.length - items.length;
      const updated = { ...run, undone: run.items.every((i) => i.undone || !items.includes(i)) };
      setRuns((await api("PUT", BASE + "/runs", updated)).runs ?? []);
      const failed = results.filter((r) => r && !r.ok).length;
      setNotice(`Took back ${plural(items.length - failed, "picture")}.${kept ? ` ${plural(kept, "tag")} kept the picture it has now, because it was changed after this run.` : ""}`);
      if (failed) setError(`${plural(failed, "picture")} could not be taken back.`);
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy("");
    }
  };

  if (!settings) return <div className="tth">{error ? <p className="tth-error">{error}</p> : <p className="tth-muted">Loading…</p>}</div>;

  const counts = result?.counts;
  return (
    <div className="tth">
      <p className="tth-muted">
        Finds a picture for each tag that has none, from the tag's best videos and images. Review the picks, change any of them, then set them. Nothing changes until you press Set, and every run can be undone below.
      </p>

      <section className="tth-options">
        <label className="tth-field">
          <span>Pick from the</span>
          <select className={SELECT} value={settings.rank} onChange={(e) => change({ rank: e.target.value })}>
            {RANKS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
          <span className="tth-muted tth-small">{RANKS.find(([k]) => k === settings.rank)?.[2]}</span>
        </label>
        <label className="tth-field">
          <span>Picture</span>
          <select className={SELECT} value={settings.picture} onChange={(e) => change({ picture: e.target.value })}>
            {PICTURES.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
          <span className="tth-muted tth-small">The frame where the tag happens, from a segment with the tag on the video.</span>
        </label>
        <label className="tth-field">
          <span>Tags</span>
          <select className={SELECT} value={settings.which} onChange={(e) => change({ which: e.target.value })}>
            <option value="missing">Tags without a picture</option>
            <option value="scraped">Also tags with only a scraped picture</option>
          </select>
          <span className="tth-muted tth-small">Pictures you chose yourself are never replaced.</span>
        </label>
        <label className="tth-field">
          <span>Quality</span>
          <select className={SELECT} value={settings.minResolution} onChange={(e) => change({ minResolution: Number(e.target.value) })}>
            {RESOLUTIONS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
          <span className="tth-muted tth-small">Leaves out videos and images below it (the shorter side of their sharpest file).</span>
        </label>
        <div className="tth-checks">
          <label><input type="checkbox" checked={settings.images} onChange={(e) => change({ images: e.target.checked })} /> Use tagged images too</label>
          <label><input type="checkbox" checked={settings.children} onChange={(e) => change({ children: e.target.checked })} /> Use the videos of sub-tags</label>
          <label><input type="checkbox" checked={settings.distinct} onChange={(e) => change({ distinct: e.target.checked })} /> A different video for each tag where possible</label>
        </div>
        <div className="tth-row">
          <button type="button" className={PRIMARY} disabled={!!busy} onClick={() => find()}>
            {busy === "find" ? "Finding…" : result ? "Find again" : "Find pictures"}
          </button>
          {settings.rank === "random" && result ? (
            <button type="button" className={SECONDARY} disabled={!!busy} onClick={() => { const s = seed + 1; setSeed(s); find(s); }}>Shuffle</button>
          ) : null}
        </div>
      </section>

      {error ? <p className="tth-error">{error}</p> : null}
      {notice ? <p className="tth-notice">{notice}</p> : null}

      {result ? (
        <section className="tth-section">
          <div className="tth-summary">
            <div>
              <strong>{plural(withPick.length, "tag")}</strong> will get a picture.
              {none.length ? <span className="tth-muted"> {plural(none.length, "tag")} {none.length === 1 ? "has" : "have"} no video or image to take one from{settings.minResolution ? ` at ${RESOLUTIONS.find(([k]) => k === settings.minResolution)?.[1]}` : ""}.</span> : null}
              {counts ? <span className="tth-muted tth-small"> {counts.tags.toLocaleString()} tags in all, {counts.none.toLocaleString()} without a picture, {counts.scraped.toLocaleString()} with only a scraped one.</span> : null}
            </div>
            <div className="tth-row">
              <input className={INPUT} placeholder="Find a tag" value={search} onChange={(e) => { setSearch(e.target.value); setShown(PAGE); }} />
              <button type="button" className={SECONDARY} disabled={!!busy || !visible.length}
                title={search.trim() ? "Select the tags that match the search" : "Select every tag"}
                onClick={() => setSkipped((m) => setAll(m, visible, false))}>Select all</button>
              <button type="button" className={SECONDARY} disabled={!!busy || !visible.length}
                title={search.trim() ? "Deselect the tags that match the search" : "Deselect every tag"}
                onClick={() => setSkipped((m) => setAll(m, visible, true))}>Deselect all</button>
              {busy === "apply" ? (
                <button type="button" className={SECONDARY} onClick={() => { stop.current = true; }}>Stop</button>
              ) : (
                <button type="button" className={PRIMARY} disabled={!!busy || !withPick.length} onClick={apply}>
                  Set {plural(withPick.length, "picture")}
                </button>
              )}
            </div>
          </div>
          {progress ? (
            <div className="tth-progress" role="progressbar" aria-valuemin={0} aria-valuemax={progress.total} aria-valuenow={progress.done}>
              <div style={{ width: `${(progress.done / Math.max(1, progress.total)) * 100}%` }} />
              <span>{progress.done} of {progress.total}</span>
            </div>
          ) : null}
          <div className="tth-grid">
            {visible.slice(0, shown).map((tag) => (
              <TagCard key={tag.id} tag={tag} pick={picks[tag.id]} skipped={!!skipped[tag.id]}
                onChoose={(c) => { setChosen((m) => ({ ...m, [tag.id]: candidateKey(c) })); setSkipped((m) => ({ ...m, [tag.id]: false })); }}
                onSkip={(v) => setSkipped((m) => ({ ...m, [tag.id]: v }))} />
            ))}
          </div>
          {visible.length > shown ? (
            <button type="button" className={SECONDARY} onClick={() => setShown((n) => n + PAGE)}>Show {Math.min(PAGE, visible.length - shown)} more of {visible.length - shown}</button>
          ) : null}
          {!tags.length ? <p className="tth-muted">Every tag has a picture.</p> : null}
          {none.length ? (
            <details className="tth-none">
              <summary>{plural(none.length, "tag")} without a video or image</summary>
              <p className="tth-muted tth-small">{none.map((t) => t.name).join(", ")}</p>
            </details>
          ) : null}
        </section>
      ) : null}

      <History runs={runs} busy={busy} onUndo={undo} />
    </div>
  );
}

function TagCard({ tag, pick, skipped, onChoose, onSkip }) {
  return (
    <article className={skipped ? "tth-card tth-card-off" : "tth-card"}>
      <div className="tth-main">
        {pick ? <Picture candidate={pick} max={480} full className="tth-main-img" /> : <div className="tth-empty">Left out</div>}
        {pick ? <span className="tth-badge">{kindLabel(pick)}</span> : null}
      </div>
      <div className="tth-body">
        <div className="tth-title-row">
          <a className="tth-name" href={`/tag/${tag.id}`} title={tag.name}>{tag.name}</a>
          <label className="tth-skip"><input type="checkbox" checked={!skipped} onChange={(e) => onSkip(!e.target.checked)} /> Set</label>
        </div>
        {pick ? (
          <p className="tth-small tth-muted tth-from" title={pick.title}>
            {pick.title}{pick.via ? <> · via {pick.via}</> : null}
            {describe(pick) ? <><br />{describe(pick)}</> : null}
          </p>
        ) : null}
        <div className="tth-alts">
          {tag.candidates.map((c) => (
            <button key={candidateKey(c)} type="button" title={`${kindLabel(c)} · ${c.title}${describe(c) ? " · " + describe(c) : ""}`}
              className={pick && !skipped && candidateKey(pick) === candidateKey(c) ? "tth-alt tth-alt-on" : "tth-alt"} onClick={() => onChoose(c)}>
              <Picture candidate={c} max={160} />
            </button>
          ))}
        </div>
        <p className="tth-small tth-muted">
          {tag.picture === "scraped" ? "Has a scraped picture · " : ""}
          {tag.videos || tag.images ? `${plural(tag.videos, "video")}${tag.images ? `, ${plural(tag.images, "image")}` : ""}` : "Pictures from its sub-tags"}
        </p>
      </div>
    </article>
  );
}

// full: the frame from the video file for a segment (what Set stores), falling back to Cove's own picture.
function Picture({ candidate, max, className, full }) {
  const [step, setStep] = useState(full ? 0 : 1);
  useEffect(() => setStep(full ? 0 : 1), [candidateKey(candidate), full]);
  if (step > 1) return <div className={`tth-missing ${className ?? ""}`}>No picture</div>;
  const src = step === 0 ? previewUrl(candidate, max) : candidateUrl(candidate, max);
  return <img className={className} src={src} alt="" loading="lazy" onError={() => setStep((s) => s + 1)} />;
}

function History({ runs, busy, onUndo }) {
  if (!runs.length) return null;
  return (
    <section className="tth-section">
      <h3>History</h3>
      <table className="tth-table">
        <thead><tr><th>When</th><th>Pictures</th><th>Picked from</th><th /></tr></thead>
        <tbody>
          {runs.map((run) => (
            <tr key={run.id}>
              <td className="tth-nowrap">{new Date(run.at).toLocaleString()}</td>
              <td>
                {plural(run.items?.length ?? 0, "tag")}
                <span className="tth-muted tth-small"> {(run.items ?? []).slice(0, 6).map((i) => i.name).join(", ")}{(run.items?.length ?? 0) > 6 ? "…" : ""}</span>
              </td>
              <td>{RANKS.find(([k]) => k === run.rank)?.[1] ?? run.rank ?? ""}</td>
              <td className="tth-right">
                {run.undone ? <span className="tth-muted">Undone</span> : (
                  <button type="button" className={SMALL} disabled={!!busy} onClick={() => onUndo(run)}>Undo</button>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}

// ---------- Tag page button ----------

// Cove passes the slot's context ({ tag, onNavigate }) as props.
export function TagThumbnailButton(props) {
  const tag = props.tag ?? props.context?.tag;
  const [open, setOpen] = useState(false);
  if (!tag?.id) return null;
  return (
    <>
      <button type="button" onClick={() => setOpen(true)}
        className="inline-flex h-10 items-center gap-1.5 rounded-lg border border-border bg-card px-3 text-sm transition-colors hover:border-accent">
        Find picture
      </button>
      {open ? createPortal(<TagPicker tag={tag} onClose={() => setOpen(false)} />, document.body) : null}
    </>
  );
}

function TagPicker({ tag, onClose }) {
  const queryClient = useQueryClient();
  const [rank, setRank] = useState("best");
  const [picture, setPictureKind] = useState("frame");
  const [minResolution, setMinResolution] = useState(0);
  const [data, setData] = useState(null);
  const [error, setError] = useState("");
  const [saving, setSaving] = useState("");

  useEffect(() => {
    api("GET", BASE + "/state").then((s) => {
      const st = normalizeSettings(s.settings);
      setRank(st.rank);
      setPictureKind(st.picture);
      setMinResolution(st.minResolution);
    }).catch(() => {});
  }, []);

  useEffect(() => {
    let cancelled = false;
    setData(null);
    api("POST", BASE + "/candidates", { rank, picture, minResolution, images: true, children: true, tagIds: [tag.id], perTag: 24, imageSlots: 8, seed: Date.now() % 100000 })
      .then((r) => { if (!cancelled) setData(r.tags?.[0] ?? { candidates: [] }); })
      .catch((e) => { if (!cancelled) setError(e.message); });
    return () => { cancelled = true; };
  }, [tag.id, rank, picture, minResolution]);

  useEffect(() => {
    const onKey = (e) => { if (e.key === "Escape") onClose(); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);

  const choose = async (c) => {
    setSaving(candidateKey(c));
    setError("");
    try {
      const blobId = await setTagPicture(tag.id, c);
      await api("PUT", BASE + "/runs", {
        id: newRunId(), at: new Date().toISOString(), rank,
        items: [{ tagId: tag.id, name: tag.name, kind: c.kind, sourceId: c.id, videoId: c.videoId, before: data?.picture, blobId }],
      }).catch(() => {});
      queryClient.invalidateQueries({ queryKey: ["tag", tag.id] });
      queryClient.invalidateQueries({ queryKey: ["tags"] });
      onClose();
    } catch (e) {
      setError(e.message);
      setSaving("");
    }
  };

  return (
    <div className="tth-overlay" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className="tth-dialog" role="dialog" aria-label={`Picture for ${tag.name}`}>
        <header className="tth-dialog-head">
          <h3>Picture for {tag.name}</h3>
          <button type="button" className={SMALL} onClick={onClose}>Close</button>
        </header>
        <div className="tth-row">
          <select className={SELECT} value={rank} onChange={(e) => setRank(e.target.value)} aria-label="Pick from">
            {RANKS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
          <select className={SELECT} value={picture} onChange={(e) => setPictureKind(e.target.value)} aria-label="Picture">
            {PICTURES.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
          <select className={SELECT} value={minResolution} onChange={(e) => setMinResolution(Number(e.target.value))} aria-label="Quality">
            {RESOLUTIONS.map(([key, label]) => <option key={key} value={key}>{label}</option>)}
          </select>
          {data?.picture === "own" ? <span className="tth-muted tth-small">Choosing one replaces the picture this tag has.</span> : null}
        </div>
        {error ? <p className="tth-error">{error}</p> : null}
        {data?.belowQuality ? (
          <p className="tth-muted tth-small">
            {plural(data.belowQuality, "video or image", "videos or images")} with this tag {data.belowQuality === 1 ? "is" : "are"} below {RESOLUTIONS.find(([k]) => k === minResolution)?.[1] ?? "the quality setting"} and not shown.
            {" "}<button type="button" className="tth-link" onClick={() => setMinResolution(0)}>Show all resolutions</button>
          </p>
        ) : null}
        {!data ? <p className="tth-muted">Finding pictures…</p> : !data.candidates.length ? (
          <p className="tth-muted">No video or image with this tag{picture === "frame-only" ? " has a segment for it" : ""}{minResolution ? ` at ${RESOLUTIONS.find(([k]) => k === minResolution)?.[1] ?? minResolution}` : ""}.</p>
        ) : (
          <div className="tth-picks">
            {data.candidates.map((c) => (
              <button key={candidateKey(c)} type="button" className="tth-pick" disabled={!!saving} onClick={() => choose(c)}>
                <Picture candidate={c} max={360} full />
                <span className="tth-pick-text">
                  <span className="tth-pick-title">{kindLabel(c)} · {c.title}</span>
                  <span className="tth-muted">{saving === candidateKey(c) ? "Setting…" : describe(c) || (c.via ? `via ${c.via}` : "\u00a0")}</span>
                </span>
              </button>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}

export default {
  components: { TagThumbnailsPage, TagThumbnailButton },
};
