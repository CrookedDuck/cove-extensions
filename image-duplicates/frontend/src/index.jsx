import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { PRESETS, bests, choices, filterGroups, formatBytes, freed, groupKey, keeperOf, plural, resolve, shortPath } from "./dupes.js";
import "./style.css";

const { useEffect, useRef, useState } = React;
// Groups drawn at once; the filter and "Show more" reach the rest.
const PAGE = 40;
const base = "/api/extensions/io.github.crookedduck.image-duplicates";

async function request(url, method = "GET", data) {
  const response = await extensionFetch(url, {
    method, timeoutMs: 300_000,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    let message = (await response.text()).trim();
    try { message = JSON.parse(message).error ?? message; } catch { /* plain text */ }
    throw new Error(`${method} ${url.replace(base, "")} returned ${response.status}${message ? ` (${String(message).slice(0, 250)})` : ""}`);
  }
  return response.status === 204 || response.status === 202 ? null : response.json();
}

const call = (path, method, data) => request(base + path, method, data);
const post = (path, body) => call(path, "POST", body);

/** Cove's own delete, as on the images page: it also removes thumbnails and history, and the file when asked. */
async function removeImages(ids, deleteFiles) {
  const queue = [...ids];
  const worker = async () => {
    while (queue.length) {
      const id = queue.shift();
      await request(`/api/images/${id}?deleteFile=${deleteFiles}&deleteGenerated=true`, "DELETE");
    }
  };
  await Promise.all([worker(), worker(), worker(), worker()]);
}

function Progress({ done, total, text }) {
  const percent = total ? Math.min(100, Math.round((done / total) * 100)) : 0;
  return <div className="dup-progress">
    <div role="progressbar" aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}><div className="bg-accent" style={{ width: `${percent}%` }} /></div>
    <small>{text}</small>
  </div>;
}

function Tile({ image, group, keep, best, onKeep, busy }) {
  const kept = image.id === keep;
  const metadata = [
    image.tags && plural(image.tags, "tag"),
    image.performers && plural(image.performers, "performer"),
    image.galleries && plural(image.galleries, "gallery", "galleries"),
  ].filter(Boolean);
  return <li className={kept ? "dup-tile dup-kept" : "dup-tile dup-gone"}>
    <a className="dup-thumb" href={`/image/${image.id}`} target="_blank" rel="noreferrer" title="Open in a new tab">
      <img src={`/api/stream/image/${image.id}/thumbnail?max=320`} alt="" loading="lazy" />
      <span className="dup-badge">{kept ? "Keep" : "Remove"}</span>
    </a>
    <label className="dup-pick">
      <input type="radio" name={`keep-${groupKey(group)}`} checked={kept} disabled={busy} onChange={() => onKeep(image.id)} />
      <span>Keep this one</span>
    </label>
    <dl>
      <dt>Size</dt><dd className={best.pixels.has(image.id) ? "dup-best" : ""}>{image.width && image.height ? `${image.width} × ${image.height}` : "unknown"}</dd>
      <dt>File</dt><dd className={best.size.has(image.id) ? "dup-best" : ""}>{formatBytes(image.size)} {String(image.format || "").toUpperCase()}{image.files > 1 ? ` · ${image.files} files` : ""}</dd>
      <dt>Details</dt><dd className={best.metadata.has(image.id) ? "dup-best" : ""}>{metadata.length ? metadata.join(", ") : "none"}{image.organized ? " · organized" : ""}</dd>
      {!kept && <><dt>Difference</dt><dd>{image.distance === 0 ? "same hash" : plural(image.distance, "bit")}</dd></>}
    </dl>
    <small className="dup-path" title={image.path}>{shortPath(image.path)}</small>
  </li>;
}

function Group({ group, keep, selected, onSelect, onKeep, onIgnore, busy }) {
  const best = bests(group);
  return <li className={selected ? "dup-group" : "dup-group dup-off"}>
    <div className="dup-group-head">
      <label className="dup-pick">
        <input type="checkbox" checked={selected} disabled={busy} aria-label="Resolve this group" onChange={event => onSelect(event.target.checked)} />
        <span><b>{plural(group.images.length, "image")}</b> · {group.maxDistance === 0 ? "same hash" : `up to ${plural(group.maxDistance, "bit")} apart`} · frees {formatBytes(freed(group, keep))}</span>
      </label>
      <button type="button" disabled={busy} onClick={onIgnore} title="Hide this group from later searches">Not duplicates</button>
    </div>
    <ul className="dup-tiles">
      {group.images.map(image => <Tile key={image.id} image={image} group={group} keep={keep} best={best} onKeep={onKeep} busy={busy} />)}
    </ul>
  </li>;
}

export function ImageDuplicatesPage() {
  const [distance, setDistance] = useState(4);
  const [under, setUnder] = useState("");
  const [checkPixels, setCheckPixels] = useState(true);
  const [result, setResult] = useState(null); // the last search
  const [groups, setGroups] = useState([]);
  const [picks, setPicks] = useState(new Map()); // group → image to keep, where it differs from the rules
  const [excluded, setExcluded] = useState(new Set()); // groups unticked
  const [attachFiles, setAttachFiles] = useState(false);
  const [search, setSearch] = useState("");
  const [drawn, setDrawn] = useState(PAGE);
  const [busy, setBusy] = useState(false);
  const [searching, setSearching] = useState(false);
  const [resolving, setResolving] = useState(null);
  const [ignored, setIgnored] = useState(0);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const alive = useRef(true);
  useEffect(() => {
    call("/not-duplicates").then(r => setIgnored(r.count), () => {});
    return () => { alive.current = false; };
  }, []);

  async function find() {
    setBusy(true);
    setSearching(true);
    setError("");
    setStatus("");
    try {
      const found = await post("/search", { distance, under: under.trim() || null, checkPixels });
      if (!alive.current) return;
      setResult(found);
      setGroups(found.groups);
      setPicks(new Map());
      setExcluded(new Set());
      setDrawn(PAGE);
    } catch (failure) {
      setError(failure.message);
    } finally {
      setBusy(false);
      setSearching(false);
    }
  }

  async function generate() {
    setError("");
    try {
      await request("/api/jobs/generate-image-phashes", "POST");
      setStatus("Cove started generating image perceptual hashes. Find duplicates again when the job is done (see Settings → Tasks).");
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function ignore(group) {
    setError("");
    try {
      const r = await post("/not-duplicates", { ids: group.images.map(image => image.id) });
      setIgnored(r.count);
      setGroups(current => current.filter(g => g !== group));
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function forget() {
    if (!window.confirm(`Forget all ${plural(ignored, "group")} marked Not duplicates? They show again on the next search.`)) return;
    try {
      setIgnored((await call("/not-duplicates", "DELETE")).count);
    } catch (failure) {
      setError(failure.message);
    }
  }

  const visible = filterGroups(groups, search);
  const narrowed = search.trim() !== "";
  const list = choices(visible, picks, excluded);
  const copies = list.reduce((sum, choice) => sum + choice.remove.length, 0);
  const bytes = visible.filter(group => !excluded.has(groupKey(group))).reduce((sum, group) => sum + freed(group, keeperOf(group, picks)), 0);
  const tickedVisible = visible.filter(group => !excluded.has(groupKey(group))).length;
  const tick = (keys, on) => setExcluded(current => {
    const next = new Set(current);
    for (const key of keys) if (on) next.delete(key); else next.add(key);
    return next;
  });

  async function apply() {
    if (!list.length) return;
    const what = attachFiles
      ? "Their files move onto the image that is kept, so nothing is deleted from disk."
      : `Their files are DELETED from disk (${formatBytes(bytes)}).`;
    if (!window.confirm(`Remove ${plural(copies, "copy", "copies")} from ${plural(list.length, "group")}? Their tags, performers and galleries are added to the image that is kept. ${what}`)) return;
    setBusy(true);
    setError("");
    setStatus("");
    setResolving({ done: 0, total: list.length });
    const resolvedKeys = new Set(visible.filter(group => !excluded.has(groupKey(group))).map(groupKey));
    try {
      const outcome = await resolve(post, removeImages, list, attachFiles, (done, total) => setResolving({ done, total }));
      setStatus(`Removed ${plural(outcome.removed, "copy", "copies")}.${outcome.problems.length ? " " + outcome.problems.join(" ") : ""}`);
      setGroups(current => current.filter(group => !resolvedKeys.has(groupKey(group))));
    } catch (failure) {
      setError(`${failure.message}. Some groups may be resolved already; find duplicates again to see what is left.`);
    } finally {
      setResolving(null);
      setBusy(false);
    }
  }

  return <section className="dup-page">
    <section className="dup-card">
      <h3>Find duplicate images</h3>
      <p>Compares the perceptual hashes Cove keeps for every image, so copies are found even when they were resized, recompressed or saved in another format.
        Nothing changes until you press Resolve.</p>
      <div className="dup-presets" role="radiogroup" aria-label="How alike">
        {PRESETS.map(([value, label, hint]) => <label key={value} className="dup-check">
          <input type="radio" name="distance" checked={distance === value} disabled={busy} onChange={() => setDistance(value)} />
          <span>{label} <small>{hint}</small></span>
        </label>)}
      </div>
      <label className="dup-check">
        <input type="checkbox" checked={checkPixels} disabled={busy} onChange={event => setCheckPixels(event.target.checked)} />
        <span>Compare details <small>Looks at each match's pixels too, so shots that differ only in a facial expression, a hand or a watermark aren't grouped. Turn it off to also find cropped and watermarked copies.</small></span>
      </label>
      <div className="dup-tools">
        <label className="dup-under">Only below folder <input value={under} disabled={busy} placeholder="Whole library, or a path such as /pics/performers" onChange={event => setUnder(event.target.value)} /></label>
        <button type="button" className="dup-primary" disabled={busy} onClick={find}>{result ? "Find again" : "Find duplicates"}</button>
      </div>
      {searching && <p role="status">Comparing hashes…</p>}
      {result && result.unhashed > 0 && <p className="dup-warn">
        {plural(result.unhashed, "image")} of {result.images.toLocaleString("en-US")} have no perceptual hash yet, so they were not compared.{" "}
        <button type="button" className="dup-link" onClick={generate}>Generate the missing hashes</button>
      </p>}
      {ignored > 0 && <p><small>{plural(ignored, "group")} marked Not duplicates {ignored === 1 ? "is" : "are"} hidden. <button type="button" className="dup-link" disabled={busy} onClick={forget}>Show them again</button></small></p>}
    </section>

    {result && <section className="dup-card">
      <h3>Groups</h3>
      <p role="status">
        {result.groups.length === 0
          ? `No duplicates among ${plural(result.hashed, "image")}.`
          : <>Compared {plural(result.hashed, "image")} in {result.seconds} s. <b>{plural(groups.length, "group")}</b> left to review.</>}
        {result.pixelChecked && result.rejected > 0 && <> Comparing details turned down {plural(result.rejected, "hash match", "hash matches")} between different shots.</>}
        {result.pixelChecked && result.unchecked > 0 && <> {plural(result.unchecked, "image")} couldn't be read (in a zip, or ffmpeg couldn't open it), so {result.unchecked === 1 ? "it was" : "they were"} matched by hash alone.</>}
      </p>
      {groups.length > 0 && <>
        <p>Each group keeps the image with the most pixels, then the larger file, then the one with more filled in. Pick another with <i>Keep this one</i>.
          Resolving adds the other copies' tags, performers, galleries and URLs to the kept image, fills its empty title, date, studio and details, and moves gallery covers to it. Then Cove removes the copies.</p>
        <div className="dup-checks">
          <label className="dup-check">
            <input type="radio" name="files" checked={!attachFiles} disabled={busy} onChange={() => setAttachFiles(false)} />
            <span>Delete the copies' files <small>Frees the space. The files are gone from disk.</small></span>
          </label>
          <label className="dup-check">
            <input type="radio" name="files" checked={attachFiles} disabled={busy} onChange={() => setAttachFiles(true)} />
            <span>Keep every file <small>The copies' files become extra files of the kept image, so nothing is deleted and the next scan doesn't add them back.</small></span>
          </label>
        </div>
        <div className="dup-tools">
          <label className="dup-pick">
            <input type="checkbox" disabled={busy} aria-label="Select every group in this view"
              checked={visible.length > 0 && tickedVisible === visible.length}
              ref={box => { if (box) box.indeterminate = tickedVisible > 0 && tickedVisible < visible.length; }}
              onChange={event => tick(visible.map(groupKey), event.target.checked)} />
            <span>{tickedVisible.toLocaleString("en-US")} of {plural(visible.length, "group")} selected</span>
          </label>
          <input className="dup-filter" value={search} aria-label="Filter the groups" placeholder="Filter by folder, file or title"
            onChange={event => { setSearch(event.target.value); setDrawn(PAGE); }} />
          <button type="button" className="dup-primary" disabled={busy || !list.length} onClick={apply}>
            Resolve {plural(list.length, "group")}{narrowed ? " shown" : ""} ({plural(copies, "copy", "copies")}, {formatBytes(bytes)})
          </button>
        </div>
      </>}
      {resolving && <Progress done={resolving.done} total={resolving.total} text={`Resolving… ${resolving.done.toLocaleString("en-US")} of ${plural(resolving.total, "group")}`} />}
      {status && <p role="status">{status}</p>}
      {error && <p role="alert">{error}</p>}
      {groups.length > 0 && <ul className="dup-groups">
        {visible.slice(0, drawn).map(group => <Group key={groupKey(group)} group={group} keep={keeperOf(group, picks)} busy={busy}
          selected={!excluded.has(groupKey(group))} onSelect={on => tick([groupKey(group)], on)}
          onKeep={id => setPicks(current => new Map(current).set(groupKey(group), id))} onIgnore={() => ignore(group)} />)}
        {visible.length === 0 && <li className="dup-quiet">No group matches that filter.</li>}
      </ul>}
      {visible.length > drawn && <div className="dup-foot">
        <span>Showing {drawn.toLocaleString("en-US")} of {plural(visible.length, "group")}</span>
        <button type="button" onClick={() => setDrawn(drawn + PAGE * 5)}>Show more</button>
      </div>}
    </section>}
    {!result && error && <p role="alert">{error}</p>}
  </section>;
}

export default { components: { ImageDuplicatesPage } };
