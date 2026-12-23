import React from "@cove/runtime/react";
import { navigateToUrl } from "@cove/runtime/components";
import { call } from "./api.js";
import { TimestampTradeBrowser } from "./browser.jsx";
import { countLabel, kinds, pickedIds, plural, shareParts, shareQuestion } from "./trade.js";
import "./style.css";

const { useEffect, useState } = React;
function Check({ checked, onChange, children, hint }) {
  return <label className="tt-check">
    <input type="checkbox" checked={checked} onChange={event => onChange(event.target.checked)} />
    <span>{children}{hint && <small>{hint}</small>}</span>
  </label>;
}

function TextField({ label, value, placeholder, hint, onSave }) {
  const [text, setText] = useState(value);
  useEffect(() => setText(value), [value]);
  return <label className="tt-field">{label}
    <input type="text" value={text} placeholder={placeholder} onChange={event => setText(event.target.value)}
      onBlur={() => { if (text.trim() !== value) onSave(text.trim()); }} />
    <small>{hint}</small>
  </label>;
}

function TimestampTradeSettings() {
  const [options, setOptions] = useState(null);
  const [counts, setCounts] = useState(null);
  const [kind, setKind] = useState("markers");
  const [again, setAgain] = useState(false);
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");

  useEffect(() => {
    call("/options").then(setOptions, e => setError(e.message));
    call("/counts").then(setCounts, e => setError(e.message));
  }, []);

  async function attempt(work) {
    setError(""); setStatus(""); setBusy(true);
    try { await work(); } catch (e) { setError(e.message); } finally { setBusy(false); }
  }
  const save = change => attempt(async () => setOptions(await call("/options", "PUT", { ...options, ...change })));
  const sync = all => attempt(async () => {
    const { count } = await call("/sync", "POST", { all });
    setStatus(count ? `Queued ${plural(count, "video")}. Follow it under Jobs.` : "There is no video to look up.");
  });
  const galleries = () => attempt(async () => {
    const { count } = await call("/galleries/sync", "POST", {});
    setStatus(count ? `Queued ${countLabel("galleries", count)}. Follow it under Jobs.` : "There is no gallery to look up.");
  });
  const share = () => {
    if (!window.confirm(shareQuestion(countLabel(kind, counts.submit[kind]), options, kind))) return;
    attempt(async () => {
      const { count } = await call("/submit", "POST", { what: kind, again });
      setStatus(count ? `Queued ${countLabel(kind, count)}. Follow it under Jobs.` : "There is nothing to send.");
    });
  };

  if (!options) return <section className="tt-page">{error ? <p role="alert">{error}</p> : <p>Loading…</p>}</section>;
  const n = value => counts ? ` (${value.toLocaleString("en-US")})` : "";
  return <section className="tt-page">
    <p><a href="https://timestamp.trade" target="_blank" rel="noopener noreferrer">timestamp.trade</a> collects markers that people made for their videos.
      A video is looked up by its StashDB (or other metadata server) ID, so identify it first. For single videos, use <b>Get markers</b> on the video's page or on a selection.</p>
    <p><a href="/timestamp-trade">Open the browser</a> to see what the site has for each video first, and save only what you tick.
      The settings below are for everything else, and decide what is ticked there at first.</p>
    <div className="tt-tools">
      <button type="button" className="tt-primary" disabled={busy} onClick={() => sync(false)}>Get markers for videos without any{n(counts?.withoutMarkers)}</button>
      <button type="button" disabled={busy} onClick={() => sync(true)}>Look up every video{n(counts?.all)}</button>
      <button type="button" disabled={busy} onClick={galleries}>Fill in galleries without a URL{n(counts?.galleries)}</button>
    </div>
    <p><small>At least 2 seconds per video. Galleries are found by the MD5 of their zip file, which Cove only has when MD5s are generated.</small></p>
    {status && <p role="status">{status}</p>}
    {error && <p role="alert">{error}</p>}

    <h3>Markers</h3>
    <Check checked={options.createMarkers} onChange={on => save({ createMarkers: on })}>Save the markers as segments</Check>
    {options.createMarkers && <>
      <label className="tt-field">When a video already has markers
        <select value={options.existing} onChange={event => save({ existing: event.target.value })}>
          <option value="keep">Leave it as it is</option>
          <option value="merge">Add the ones it doesn't have</option>
          <option value="replace">Delete its markers and use the site's</option>
        </select>
        <small>{options.existing === "replace"
          ? "This deletes markers you made yourself or imported from Stash too. After an edit, only markers that came from the site are replaced."
          : "Markers are segments with a tag that you made, imported from Stash, or got from the site. Detected segments don't count and are never touched."}</small>
      </label>
      <TextField label="Leave out markers with these words" value={options.excludedWords} placeholder="intro, credits" onSave={excludedWords => save({ excludedWords })}
        hint={'Separated by commas. From four letters on, a word covers its endings too: "kiss" also leaves out "kissing".'} />
      <TextField label="Only markers with these words" value={options.onlyWords} placeholder="every marker" onSave={onlyWords => save({ onlyWords })}
        hint="Works the same way. Words to leave out win over these. Leave it empty for every marker." />
      <Check checked={options.createTags} onChange={on => save({ createTags: on })}
        hint="Turn it off to only save markers whose tag, or an alias of it, is in Cove.">Make tags that Cove doesn't have</Check>
      <Check checked={options.addTag} onChange={on => save({ addTag: on })}>Add the tag [Timestamp] to each marker</Check>
      <Check checked={options.addTitlePrefix} onChange={on => save({ addTitlePrefix: on })}>Start each title with [TsTrade]</Check>
    </>}

    <h3>Also save</h3>
    <Check checked={options.addSiteUrl} onChange={on => save({ addSiteUrl: on })}>The video's timestamp.trade URL</Check>
    <Check checked={options.extraUrls} onChange={on => save({ extraUrls: on })}>Other URLs the site has for the video</Check>
    {options.extraUrls && <TextField label="Only URLs of these sites" value={options.urlSites} placeholder="every site" onSave={urlSites => save({ urlSites })}
      hint="Separated by commas, such as example.com. Leave it empty for every site." />}
    <Check checked={options.createGroups} onChange={on => save({ createGroups: on })}
      hint="Adds the video to its movie, as a group in Cove with the same URL or name.">Groups</Check>
    {options.createGroups && <Check checked={options.newGroups} onChange={on => save({ newGroups: on })}>Make groups that Cove doesn't have</Check>}
    <Check checked={options.linkGalleries} onChange={on => save({ linkGalleries: on })}
      hint="Links the video to a gallery in Cove whose zip file has the MD5 the site knows.">Links to galleries</Check>
    <TextField label="Download folder for the site's pictures" value={options.downloadFolder} placeholder="/media/timestamp-trade" onSave={downloadFolder => save({ downloadFolder })}
      hint="Inside one of Cove's library folders. Tag a video [Timestamp: Auto Gallery], and its pictures from the site are saved here as a gallery the next time it is looked up. In the browser, tick them for any video." />

    <h3>Automatically</h3>
    <Check checked={options.autoVideos} onChange={on => save({ autoVideos: on })}
      hint="Shortly after you identify or edit a video. Editing other things doesn't ask the site again.">Look up a video when it gets a new ID</Check>
    <Check checked={options.autoGalleries} onChange={on => save({ autoGalleries: on })}>Look up new galleries</Check>
    <p><small><b>Get markers from timestamp.trade</b> and <b>Fill in galleries from timestamp.trade</b> are also listed with Cove's other tasks, so they can run on a schedule.
      The tag [Timestamp: Skip Sync] leaves a video or gallery out.</small></p>

    <h3>Share</h3>
    <p><small>Nothing is sent unless you press the button here or pick <b>Share markers</b> for selected videos. Markers that came from the site or were detected are not sent.
      The tag [Timestamp: Skip Submit] keeps a video or gallery private.</small></p>
    <p>Send along with the title, date, URLs, studio, metadata server IDs and your markers:</p>
    <div className="tt-tools">
      {shareParts.map(part => <Check key={part.option} checked={options[part.option]} onChange={on => save({ [part.option]: on })}>{part.label}</Check>)}
    </div>
    <p><small>Sharing videos in a group always sends the group, and sharing galleries always sends their files, because the site knows a gallery by its file.</small></p>
    <div className="tt-tools">
      <select aria-label="What to share" value={kind} onChange={event => setKind(event.target.value)}>
        {kinds.map(k => <option key={k.id} value={k.id}>{k.label}{n(counts?.submit[k.id])}</option>)}
      </select>
      <button type="button" disabled={busy || !counts?.submit[kind]} onClick={share}>Share…</button>
    </div>
    <Check checked={again} onChange={setAgain}>Also send what was sent before and hasn't changed</Check>
  </section>;
}

async function getMarkers(_action, payload) {
  const videoIds = pickedIds(payload);
  if (!videoIds.length) return { message: "No video selected." };
  const { count } = await call("/sync", "POST", { videoIds });
  return { message: `Getting markers for ${plural(count, "video")}. Follow it under Jobs.` };
}

async function shareMarkers(_action, payload) {
  const videoIds = pickedIds(payload);
  if (!videoIds.length) return { message: "No video selected." };
  const options = await call("/options");
  if (!window.confirm(shareQuestion(plural(videoIds.length, "selected video"), options, "markers"))) return { message: "Nothing was sent." };
  const { count } = await call("/submit", "POST", { what: "markers", videoIds, again: true });
  const left = videoIds.length - count;
  const skipped = left ? ` ${plural(left, "video")} left out: no markers of your own, or tagged [Timestamp: Skip Submit].` : "";
  return { message: count ? `Sending ${plural(count, "video")}. Follow it under Jobs.${skipped}` : `Nothing was sent.${skipped}` };
}

async function pickMarkers(_action, payload) {
  const videoIds = pickedIds(payload);
  if (!videoIds.length) return { message: "No video selected." };
  // An address only holds so many.
  navigateToUrl(`/timestamp-trade?videos=${videoIds.slice(0, 500).join(",")}`);
  return { message: videoIds.length > 500 ? "Showing the first 500 videos." : "Opened in Timestamp Trade." };
}

export default { components: { TimestampTradeSettings, TimestampTradeBrowser }, actionHandlers: { getMarkers, pickMarkers, shareMarkers } };
