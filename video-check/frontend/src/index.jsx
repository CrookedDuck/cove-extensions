import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { actionVideoIds, ENCODERS, FIXES, PRESETS, countBy, eachLimited, filterVideos, formatBytes, formatDuration, keepPresent, plural, resolution, shortPath, tick, totalSize } from "./check.js";
import "./style.css";

const { useEffect, useState } = React;
const PAGE = 100;
const base = "/api/extensions/io.github.crookedduck.video-check";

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
  return response.status === 204 ? null : response.json();
}

const call = (path, method, data) => request(base + path, method, data);

function Check({ checked, onChange, disabled, children, hint }) {
  return <label className="vc-check">
    <input type="checkbox" checked={checked} disabled={disabled} onChange={event => onChange(event.target.checked)} />
    <span>{children}{hint && <small>{hint}</small>}</span>
  </label>;
}

/** A list of videos with checkboxes, a filter and "Show more". */
function VideoList({ videos, selected, onSelect, busy, detail, fixFilter }) {
  const [text, setText] = useState("");
  const [fix, setFix] = useState("all");
  const [drawn, setDrawn] = useState(PAGE);
  const visible = filterVideos(videos, { fix, text });
  const ticked = visible.filter(video => selected.has(video.id)).length;
  const counts = countBy(videos, "fix");
  return <>
    <div className="vc-tools">
      <label className="vc-pick">
        <input type="checkbox" disabled={busy || visible.length === 0} aria-label="Select every video shown"
          checked={visible.length > 0 && ticked === visible.length}
          ref={box => { if (box) box.indeterminate = ticked > 0 && ticked < visible.length; }}
          onChange={event => onSelect(visible.map(video => video.id), event.target.checked)} />
        <span>{ticked.toLocaleString("en-US")} of {plural(visible.length, "video")} selected</span>
      </label>
      {fixFilter && <select value={fix} aria-label="Show" onChange={event => { setFix(event.target.value); setDrawn(PAGE); }}>
        <option value="all">Every fix</option>
        {Object.entries(FIXES).map(([key, { label }]) => <option key={key} value={key} disabled={!counts[key]}>{label} ({counts[key] || 0})</option>)}
      </select>}
      <input className="vc-filter" value={text} aria-label="Filter the videos" placeholder="Filter by folder, file, title or codec"
        onChange={event => { setText(event.target.value); setDrawn(PAGE); }} />
    </div>
    <ul className="vc-list">
      {visible.slice(0, drawn).map(video => <li key={video.id} className={selected.has(video.id) ? "" : "vc-off"}>
        <input type="checkbox" checked={selected.has(video.id)} disabled={busy} aria-label={`Select ${video.title || video.path}`}
          onChange={event => onSelect([video.id], event.target.checked)} />
        <a className="vc-thumb" href={`/video/${video.id}`} target="_blank" rel="noreferrer" title="Open in a new tab">
          <img src={`/api/stream/video/${video.id}/screenshot`} alt="" loading="lazy" onError={event => { event.currentTarget.style.visibility = "hidden"; }} />
        </a>
        <div className="vc-info">
          <a href={`/video/${video.id}`} target="_blank" rel="noreferrer" title={video.path}>{video.title || String(video.path).split(/[\\/]/).pop()}</a>
          <small title={video.path}>{shortPath(video.path)}</small>
          <small>{String(video.format || "?").toUpperCase()} · {video.videoCodec} · {video.audioCodec} · {resolution(video)} · {formatDuration(video.duration)} · {formatBytes(video.size)}</small>
          {detail(video)}
        </div>
      </li>)}
      {visible.length === 0 && <li className="vc-quiet">No video matches that filter.</li>}
    </ul>
    {visible.length > drawn && <div className="vc-tools">
      <span>Showing {drawn.toLocaleString("en-US")} of {plural(visible.length, "video")}</span>
      <button type="button" onClick={() => setDrawn(drawn + PAGE * 5)}>Show more</button>
    </div>}
  </>;
}

function Progress({ done, total, text }) {
  const percent = total ? Math.min(100, Math.round((done / total) * 100)) : 0;
  return <div className="vc-progress">
    <div role="progressbar" aria-valuenow={percent} aria-valuemin={0} aria-valuemax={100}><div style={{ width: `${percent}%` }} /></div>
    <small>{text}</small>
  </div>;
}

function VideoCheckPage() {
  const [options, setOptions] = useState(null);
  const [under, setUnder] = useState("");
  const [result, setResult] = useState(null);
  const [scanning, setScanning] = useState(false);
  const [convertIds, setConvertIds] = useState(new Set());
  const [removeIds, setRemoveIds] = useState(new Set());
  const [thorough, setThorough] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [deleting, setDeleting] = useState(null);
  const [status, setStatus] = useState({});
  const [error, setError] = useState("");
  const busy = scanning || deleting !== null;

  useEffect(() => { call("/options").then(setOptions, e => setError(e.message)); }, []);

  async function save(change) {
    const next = { ...options, ...change };
    setOptions(next);
    try { setOptions(await call("/options", "PUT", next)); } catch (e) { setError(e.message); }
    return next;
  }

  async function scan(nextOptions = options, keep = true) {
    setScanning(true); setError("");
    try {
      const found = await call("/scan", "POST", { under });
      setResult(found);
      // A first check ticks every video to convert and every damaged one; low quality is left for you to pick.
      setConvertIds(current => keep && result ? keepPresent(current, found.convert) : new Set(found.convert.map(video => video.id)));
      setRemoveIds(current => keep && result ? keepPresent(current, [...found.damaged, ...found.lowQuality, ...found.warnings])
        : new Set(found.damaged.map(video => video.id)));
    } catch (e) {
      setError(e.message);
    } finally {
      setScanning(false);
    }
    return nextOptions;
  }

  async function changeRules(change) {
    const next = await save(change);
    if (result) await scan(next, true);
  }

  async function convert() {
    setError(""); setStatus(s => ({ ...s, convert: "" }));
    try {
      const ids = result.convert.filter(video => convertIds.has(video.id)).map(video => video.id);
      const started = await call("/convert", "POST", { videoIds: ids, deleteOriginal: options.deleteOriginal });
      setStatus(s => ({ ...s, convert: `Queued the conversion of ${plural(started.count, "video")}. Follow it under Jobs; check again once it's done.` }));
    } catch (e) {
      setError(e.message);
    }
  }

  async function checkFiles(onlyUnchecked) {
    setError(""); setStatus(s => ({ ...s, files: "" }));
    try {
      const started = await call("/check-files", "POST", { thorough, onlyUnchecked });
      setStatus(s => ({ ...s, files: started.count === 0
        ? "Every file has been checked already."
        : `Queued a check of ${plural(started.count, "file")}. Follow it under Jobs; check the library again once it's done.` }));
    } catch (e) {
      setError(e.message);
    }
  }

  async function forget() {
    try { await call("/checks", "DELETE"); await scan(); } catch (e) { setError(e.message); }
  }

  async function remove() {
    const all = [...result.damaged, ...result.warnings, ...result.lowQuality];
    const ids = [...new Set(all.filter(video => removeIds.has(video.id)).map(video => video.id))];
    setDeleting({ done: 0, total: ids.length }); setError(""); setStatus(s => ({ ...s, remove: "" }));
    let done = 0;
    try {
      // Cove's own delete, as on the videos page: it removes the files from disk and the generated covers and previews.
      await eachLimited(ids, 3, id => request(`/api/videos/${id}?deleteFile=true&deleteGenerated=true`, "DELETE"),
        n => { done = n; setDeleting({ done: n, total: ids.length }); });
      setStatus(s => ({ ...s, remove: `Deleted ${plural(done, "video")} and ${done === 1 ? "its files" : "their files"}.` }));
    } catch (e) {
      setError(`${e.message}. ${plural(done, "video")} ${done === 1 ? "was" : "were"} deleted before that.`);
    } finally {
      setDeleting(null);
      setConfirmDelete(false);
      await scan();
    }
  }

  if (!options) return <section className="vc-page">{error ? <p role="alert">{error}</p> : <p>Loading…</p>}</section>;

  const selectConvert = (ids, on) => setConvertIds(current => tick(current, ids, on));
  const selectRemove = (ids, on) => setRemoveIds(current => tick(current, ids, on));
  const toConvert = result ? result.convert.filter(video => convertIds.has(video.id)).length : 0;
  const removable = result ? [...result.damaged, ...result.warnings, ...result.lowQuality] : [];
  const toRemove = new Set(removable.filter(video => removeIds.has(video.id)).map(video => video.id));
  const software = options.encoder === "libx264";

  return <section className="vc-page">
    <section className="vc-card">
      <h3>Videos the browser can't play</h3>
      <p>Finds videos that don't play on Direct, so the player has to transcode them while you watch: Windows Media, AVI, DivX and Xvid, MPEG-2,
        10-bit H.264, and Dolby or DTS sound, which plays silently. Converting them makes an MP4 that plays straight away and seeks instantly.
        Nothing changes until you press Convert.</p>
      <div className="vc-grid">
        <Check checked={options.hevcPlays} disabled={busy} onChange={on => changeRules({ hevcPlays: on })}
          hint="Chrome and Edge play HEVC on most GPUs, Safari always, Firefox only on some systems. Leave it off if HEVC videos fail on Direct.">HEVC (H.265) plays in my browsers</Check>
        <Check checked={options.mkvPlays} disabled={busy} onChange={on => changeRules({ mkvPlays: on })}
          hint="Chrome, Edge and newer Firefox open MKV; Safari doesn't. Copying an MKV into an MP4 is lossless and takes seconds.">MKV files play in my browsers</Check>
      </div>
      <div className="vc-tools">
        <label className="vc-under">Only below folder <input value={under} disabled={busy} placeholder="Whole library, or a path such as /videos/old" onChange={event => setUnder(event.target.value)} /></label>
        <button type="button" className="vc-primary" disabled={busy} onClick={() => scan(options, false)}>{result ? "Check again" : "Check library"}</button>
      </div>
      {scanning && <p role="status">Checking…</p>}
      {result && <p role="status">
        {result.convert.length === 0
          ? `All ${plural(result.videos, "video")} play in the browser.`
          : <><b>{plural(result.convert.length, "video")}</b> of {result.videos.toLocaleString("en-US")} don't play on Direct
            {result.remux > 0 && <> · {result.remux.toLocaleString("en-US")} only need copying into an MP4</>}
            {result.audio > 0 && <> · {result.audio.toLocaleString("en-US")} need their sound converted</>}
            {result.video > 0 && <> · {result.video.toLocaleString("en-US")} need re-encoding</>}.</>}
      </p>}
    </section>

    {result && result.convert.length > 0 && <section className="vc-card">
      <h3>Convert</h3>
      <p>Each converted MP4 is saved next to the original and added to the same video. Once Cove has checked it shows the same footage, it becomes
        the video's file, so covers, previews, markers and segments stay as they are. Only the picture of videos marked Re-encode is encoded again;
        the rest keep their picture bit for bit.</p>
      <div className="vc-grid">
        <label className="vc-field">Encoder
          <select value={options.encoder} disabled={busy} onChange={event => save({ encoder: event.target.value })}>
            {ENCODERS.map(([value, label]) => <option key={value} value={value}>{label}</option>)}
          </select>
          <small>{ENCODERS.find(([value]) => value === options.encoder)?.[2]} Used only for Re-encode. If your ffmpeg can't use it, the job says so on the first video.</small>
        </label>
        <label className="vc-field">Quality
          <input type="number" min={10} max={40} value={options.quality} disabled={busy} onChange={event => save({ quality: Number(event.target.value) || 21 })} />
          <small>Lower is better and larger. 18 looks like the original, 21 is the default, 26 is small.</small>
        </label>
        {software && <label className="vc-field">Speed
          <select value={options.preset} disabled={busy} onChange={event => save({ preset: event.target.value })}>
            {PRESETS.map(preset => <option key={preset} value={preset}>{preset}</option>)}
          </select>
          <small>Slower makes smaller files at the same quality.</small>
        </label>}
      </div>
      <Check checked={options.deleteOriginal} disabled={busy} onChange={on => save({ deleteOriginal: on })}
        hint={options.deleteOriginal ? "The original file is deleted from disk once the converted file has taken its place." : "The original stays on the video as an extra file, so it takes up space twice."}>
        Delete the original after converting</Check>
      <VideoList videos={result.convert} selected={convertIds} onSelect={selectConvert} busy={busy} fixFilter
        detail={video => <>
          <small className={`vc-fix vc-fix-${video.fix}`}><b>{FIXES[video.fix]?.label}</b>: {video.reasons.join(", ")}</small>
          {video.problem && <small className="vc-warn">{video.problem}</small>}
        </>} />
      <div className="vc-tools">
        <button type="button" className="vc-primary" disabled={busy || toConvert === 0} onClick={convert}>
          Convert {plural(toConvert, "video")} ({formatBytes(totalSize(result.convert, convertIds))})</button>
      </div>
      {status.convert && <p role="status">{status.convert}</p>}
    </section>}

    <section className="vc-card">
      <h3>Convert automatically</h3>
      <Check checked={options.autoConvert} disabled={busy} onChange={on => save({ autoConvert: on })}
        hint="New videos a scan adds that don't play on Direct are converted with the settings above, in a job that starts after the scan.">
        Convert new videos after each scan</Check>
      <p><small>For the whole library, <b>Convert videos the browser can't play</b> is listed with Cove's other tasks, so it can run on a schedule like Stash's transcode task.</small></p>
    </section>

    <section className="vc-card">
      <h3>Damaged and very low quality</h3>
      <p>Cove marks files it couldn't read while making covers. The file check finds more: it decodes a few seconds at the start, the middle and the end
        of each file, which catches broken files and downloads that stop early. Every frame takes as long as playing the files at high speed.</p>
      <div className="vc-tools">
        <label className="vc-pick"><input type="radio" name="vc-depth" checked={!thorough} disabled={busy} onChange={() => setThorough(false)} /><span>Quick</span></label>
        <label className="vc-pick"><input type="radio" name="vc-depth" checked={thorough} disabled={busy} onChange={() => setThorough(true)} /><span>Every frame</span></label>
        <button type="button" disabled={busy} onClick={() => checkFiles(true)}>Check files not checked yet</button>
        <button type="button" disabled={busy} onClick={() => checkFiles(false)}>Check every file</button>
        {result && result.checked > 0 && <button type="button" className="vc-link" disabled={busy} onClick={forget}>Forget {plural(result.checked, "result")}</button>}
      </div>
      {status.files && <p role="status">{status.files}</p>}
      <div className="vc-grid">
        <label className="vc-field">Fewer lines than
          <input type="number" min={0} max={2160} step={10} value={options.minHeight} disabled={busy} onChange={event => save({ minHeight: Number(event.target.value) || 0 })} onBlur={() => result && scan()} />
          <small>The shorter side, so portrait videos count too. 0 turns it off.</small>
        </label>
        <label className="vc-field">Fewer bits per pixel than
          <input type="number" min={0} max={0.2} step={0.005} value={options.minBitsPerPixel} disabled={busy} onChange={event => save({ minBitsPerPixel: Number(event.target.value) || 0 })} onBlur={() => result && scan()} />
          <small>In H.264 terms (HEVC and AV1 count for more). 0.02 is 1080p30 below about 1.2 Mbit/s: blocky. 0 turns it off.</small>
        </label>
      </div>
      {!result && <p><small>Press Check library above to list them.</small></p>}
      {result && removable.length === 0 && <p role="status">No damaged or very low quality videos{result.checked < result.videos ? ` (${plural(result.videos - result.checked, "file")} not checked yet)` : ""}.</p>}
      {result && removable.length > 0 && <>
        {result.damaged.length > 0 && <><h4>Damaged ({result.damaged.length.toLocaleString("en-US")})</h4>
          <VideoList videos={result.damaged} selected={removeIds} onSelect={selectRemove} busy={busy} detail={video => <small className="vc-bad">{video.problem}</small>} /></>}
        {result.warnings.length > 0 && <><h4>Decode errors, probably still watchable ({result.warnings.length.toLocaleString("en-US")})</h4>
          <VideoList videos={result.warnings} selected={removeIds} onSelect={selectRemove} busy={busy} detail={video => <small className="vc-warn">{video.problem}</small>} /></>}
        {result.lowQuality.length > 0 && <><h4>Very low quality ({result.lowQuality.length.toLocaleString("en-US")})</h4>
          <VideoList videos={result.lowQuality} selected={removeIds} onSelect={selectRemove} busy={busy} detail={video => <small className="vc-warn">{video.problem}</small>} /></>}
        <Check checked={confirmDelete} disabled={busy || toRemove.size === 0} onChange={setConfirmDelete}
          hint="The videos are removed from Cove with their tags, markers and history, and their files are deleted from disk. This can't be undone.">
          I want to delete the {plural(toRemove.size, "selected video")} and {toRemove.size === 1 ? "its files" : "their files"}</Check>
        <div className="vc-tools">
          <button type="button" className="vc-danger" disabled={busy || !confirmDelete || toRemove.size === 0} onClick={remove}>
            Delete {plural(toRemove.size, "video")} from Cove and disk ({formatBytes(totalSize(removable.filter((v, i, all) => all.findIndex(o => o.id === v.id) === i), toRemove))})</button>
        </div>
      </>}
      {deleting && <Progress done={deleting.done} total={deleting.total} text={`Deleting… ${deleting.done.toLocaleString("en-US")} of ${plural(deleting.total, "video")}`} />}
      {status.remove && <p role="status">{status.remove}</p>}
    </section>
    {error && <p role="alert">{error}</p>}
  </section>;
}

/** "Check and convert" on a video's page and for selected videos: queues the check and the conversion as one job. */
async function checkAndConvert(_action, payload) {
  const videoIds = actionVideoIds(payload);
  if (!videoIds.length) return { message: "Video Check: no video selected." };
  const started = await call("/check-and-convert", "POST", { videoIds });
  return { message: started.message, jobId: started.jobId };
}

export default { components: { VideoCheckPage }, actionHandlers: { checkAndConvert } };
