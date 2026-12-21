import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { navigateToUrl } from "@cove/runtime/components";
import { createClock, formatTime, listenThrough, pickedIds, plural, trackId } from "./music.js";
import "./style.css";

const { useEffect, useRef, useState } = React;
const base = "/api/extensions/io.github.crookedduck.music-finder";
const clock = createClock();

async function call(path, method = "GET", data) {
  const response = await extensionFetch(base + path, {
    // Shazam may ask to wait before it answers.
    method, timeoutMs: 300_000,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    let message = (await response.text()).trim();
    try { message = JSON.parse(message).error ?? message; } catch { /* plain text */ }
    throw new Error(message ? String(message).slice(0, 300) : `Cove answered ${response.status}`);
  }
  return response.status === 204 ? null : response.json();
}

/** Draws nothing: keeps the player's position for the Music tab. */
function PlayerClock({ hostType, hostId, currentTime }) {
  useEffect(() => { if (hostType === "video") clock.set(hostId, currentTime); }, [hostType, hostId, currentTime]);
  useEffect(() => () => clock.clear(hostId), [hostId]);
  return null;
}

function SongLine({ song }) {
  return <>
    <b>{trackId(song)}</b>
    {song.album && <small>{song.album}</small>}
    {song.url && <a href={song.url} target="_blank" rel="noopener noreferrer">Shazam</a>}
  </>;
}

function Change({ label, before, after }) {
  return <div className="mf-change">
    <span>{label}</span>
    <span>{before && after && before !== after && <><s>{before}</s> → </>}{after ?? (before ? <>{before} <small>(unchanged)</small></> : <small>none found</small>)}</span>
  </div>;
}

function MusicTab({ entityId }) {
  // A new video starts the tab afresh.
  return <VideoMusic key={entityId} id={entityId} />;
}

function VideoMusic({ id }) {
  const [video, setVideo] = useState(null);
  const [options, setOptions] = useState(null);
  const [busy, setBusy] = useState("");
  const [heard, setHeard] = useState([]);
  const [result, setResult] = useState(null);
  const [picked, setPicked] = useState(null);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const stop = useRef(false);

  useEffect(() => {
    let gone = false;
    stop.current = false;
    Promise.all([call(`/videos/${id}`), call("/options")])
      .then(([v, o]) => { if (!gone) { setVideo(v); setOptions(o.options); } }, e => { if (!gone) setError(e.message); });
    return () => { gone = true; stop.current = true; };
  }, [id]);

  const listen = at => call(`/videos/${id}/listen`, "POST", { at });

  async function run(kind, work) {
    setBusy(kind); setError(""); setStatus(""); setResult(null); setPicked(null); setHeard([]);
    stop.current = false;
    try { await work(); } catch (e) { setError(e.message); } finally { setBusy(""); }
  }

  const here = () => run("here", async () => {
    const at = clock.get(id) ?? 0;
    const clip = await listen(at);
    if (clip.song) {
      setResult({ whole: false, best: clip.song, spans: [] });
      setPicked(clip.song);
    } else {
      setStatus(`No song recognised at ${formatTime(clip.at)}. Try a spot with less talking over the music.`);
    }
  });

  const whole = () => run("whole", async () => {
    let clips = [];
    let failure = null;
    try {
      await listenThrough(video.positions, listen, now => { clips = now; setHeard(now); }, () => stop.current);
    } catch (e) {
      failure = e;
    }
    // Songs heard before Shazam stopped answering are still worth showing.
    const found = clips.length ? await call("/summary", "POST", { heard: clips }) : null;
    if (found?.best) {
      setResult({ whole: true, ...found, heard: clips });
      setPicked(found.best);
    } else if (clips.length && !failure) {
      setStatus(`No song recognised at ${plural(clips.length, "position")}.`);
    }
    if (failure) throw failure;
  });

  const save = async () => {
    setBusy("save"); setError("");
    try {
      const done = await call(`/videos/${id}/save`, "POST", { song: picked, heard: result.whole ? result.heard : null });
      setVideo(v => ({ ...v, saved: done.saved }));
      setResult(null); setPicked(null); setHeard([]);
      setStatus([`Saved ${done.saved.trackId}.`, done.segments > 0 && `Added ${plural(done.segments, "segment")}.`, done.note,
        "The Details tab shows it after a reload."].filter(Boolean).join(" "));
    } catch (e) {
      setError(e.message);
    } finally {
      setBusy("");
    }
  };

  if (!video) return <section className="mf-tab">{error ? <p role="alert">{error}</p> : <p>Loading…</p>}</section>;

  const songs = result ? [...new Map([result.best, ...result.spans.map(span => span.song)].map(song => [trackId(song).toLowerCase(), song])).values()] : [];
  const last = heard.at(-1);
  return <section className="mf-tab">
    {video.saved.trackId
      ? <p>Saved song: <b>{video.saved.trackId}</b>{video.saved.genre && <> · {video.saved.genre}</>}</p>
      : <p>No song saved for this video.</p>}
    {video.problem ? <p>{video.problem}</p> : <div className="mf-tools">
      <button type="button" className="mf-primary" disabled={!!busy} onClick={here}>{busy === "here" ? "Listening…" : "Identify at the player's position"}</button>
      {busy === "whole"
        ? <button type="button" onClick={() => { stop.current = true; }}>Stop</button>
        : <button type="button" disabled={!!busy} onClick={whole}>Listen to the whole video ({plural(video.positions.length, "spot")})</button>}
    </div>}
    {busy === "whole" && <div className="mf-progress">
      <progress max={video.positions.length} value={heard.length} aria-label="Spots listened to" />
      <small role="status">{heard.length} of {video.positions.length}{last && ` · ${formatTime(last.at)}: ${last.song ? trackId(last.song) : "nothing recognised"}`}</small>
    </div>}

    {result && picked && <div className="mf-result">
      {songs.length > 1 ? <fieldset>
        <legend>Songs heard. Pick the one to save as TrackId.</legend>
        {songs.map(song => <label key={trackId(song)}>
          <input type="radio" name="mf-song" checked={trackId(picked) === trackId(song)} disabled={!!busy} onChange={() => setPicked(song)} />
          <SongLine song={song} />
        </label>)}
      </fieldset> : <div className="mf-song"><SongLine song={picked} /></div>}
      {result.whole && <p><small>{trackId(result.best)} was heard at {result.bestClips} of {plural(result.clips, "spot")}.
        {!result.sure && " It was heard only once and isn't an exact match, so check it before saving."}</small></p>}
      {result.spans.length > 1 && <ol className="mf-spans">
        {result.spans.map(span => <li key={span.start}>
          <a href={`/video/${id}?t=${Math.floor(span.start)}`} onClick={event => {
            if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
            event.preventDefault();
            navigateToUrl(event.currentTarget.getAttribute("href"));
          }}>{formatTime(span.start)}–{formatTime(span.end)}</a> {trackId(span.song)}
        </li>)}
      </ol>}
      <Change label="TrackId" before={video.saved.trackId} after={trackId(picked)} />
      <Change label="Genre" before={video.saved.genre} after={picked.genre} />
      {result.spans.length > 1 && options?.saveSegments && <p><small>The {result.spans.length} stretches above are saved as segments. They replace the ones Music Finder saved before.</small></p>}
      <div className="mf-tools"><button type="button" className="mf-primary" disabled={!!busy} onClick={save}>{busy === "save" ? "Saving…" : "Save"}</button></div>
    </div>}
    {status && <p role="status">{status}</p>}
    {error && <p role="alert">{error}</p>}
  </section>;
}

function Check({ checked, onChange, children, hint }) {
  return <label className="mf-check">
    <input type="checkbox" checked={checked} onChange={event => onChange(event.target.checked)} />
    <span>{children}<small>{hint}</small></span>
  </label>;
}

function NumberField({ label, value, min, max, hint, onSave }) {
  const [text, setText] = useState(String(value));
  useEffect(() => setText(String(value)), [value]);
  return <label className="mf-field">{label}
    <input type="number" min={min} max={max} value={text} onChange={event => setText(event.target.value)}
      onBlur={() => { const n = Math.round(Number(text)); if (text.trim() && n !== value) onSave(n); else setText(String(value)); }} />
    <small>{hint}</small>
  </label>;
}

function MusicSettings() {
  const [options, setOptions] = useState(null);
  const [misses, setMisses] = useState(0);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");

  useEffect(() => { call("/options").then(o => { setOptions(o.options); setMisses(o.misses); }, e => setError(e.message)); }, []);

  async function attempt(work) {
    setError(""); setStatus("");
    try { await work(); } catch (e) { setError(e.message); }
  }
  const save = change => attempt(async () => setOptions(await call("/options", "PUT", { ...options, ...change })));
  const find = () => attempt(async () => {
    const { count } = await call("/find", "POST", {});
    setStatus(count ? `Queued ${plural(count, "video")}. Follow it under Jobs.` : "Every video has a song or was listened to already.");
  });
  const forget = () => attempt(async () => { await call("/misses", "DELETE"); setMisses(0); });

  if (!options) return <section className="mf-tab">{error ? <p role="alert">{error}</p> : <p>Loading…</p>}</section>;
  return <section className="mf-tab">
    <p>Recognises the music in videos with Shazam and saves the song as <b>TrackId</b> ("Artist - Title") and its <b>Genre</b>. For one video, use the
      Music tab on its page. For several, select them and pick <b>Find music</b>.</p>
    <p><small>Shazam has no public API. This uses the connection of Shazam's own app, which its terms don't allow and which can stop working at any time.
      Only a fingerprint of the sound leaves Cove, never the sound itself.</small></p>
    <Check checked={options.saveSegments} onChange={on => save({ saveSegments: on })}
      hint="When the whole video was listened to and has more than one stretch of music. The times are as exact as the spacing below.">Save each song as a segment</Check>
    <Check checked={options.wholeVideos} onChange={on => save({ wholeVideos: on })}
      hint="For many videos at once. Finds every song but takes much longer: at least 2 seconds per spot.">Listen to whole videos</Check>
    <div className="mf-grid">
      <NumberField label="Seconds between spots" value={options.interval} min={15} max={300} onSave={interval => save({ interval })}
        hint="When listening to a whole video. Long videos are spaced wider, to at most 80 spots." />
      {!options.wholeVideos && <NumberField label="Spots per video" value={options.spots} min={1} max={20} onSave={spots => save({ spots })}
        hint="For many videos at once. The song heard at most spots is saved." />}
    </div>
    <div className="mf-tools">
      <button type="button" className="mf-primary" onClick={find}>Find music in every video without a TrackId</button>
      {misses > 0 && <button type="button" onClick={forget}>Try {plural(misses, "video")} without a result again</button>}
    </div>
    <p><small><b>Find the music in videos</b> is also listed with Cove's other tasks, so it can run on a schedule. Existing TrackIds and genres are kept.</small></p>
    {status && <p role="status">{status}</p>}
    {error && <p role="alert">{error}</p>}
  </section>;
}

async function findMusic(_action, payload) {
  const videoIds = pickedIds(payload);
  if (!videoIds.length) return { message: "No video selected." };
  const { count } = await call("/find", "POST", { videoIds });
  if (!count) return { message: "The selected videos already have a TrackId." };
  const left = videoIds.length - count;
  return { message: `Finding the music in ${plural(count, "video")}. Follow it under Jobs.${left ? ` ${plural(left, "video")} left out: already has a TrackId, or no file to read.` : ""}` };
}

export default { components: { MusicTab, MusicSettings, PlayerClock }, actionHandlers: { findMusic } };
