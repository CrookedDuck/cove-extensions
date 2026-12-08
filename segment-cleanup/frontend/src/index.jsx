import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { applyCleanup, collectVideoIds, loadPreview, shortDuration } from "./cleanup.js";
import "./style.css";

const { useRef, useState } = React;
const displayTime = time => time == null ? "—" : `${Number(time.toFixed(3))} s`;

async function api(path, method = "GET", data, signal) {
  const response = await extensionFetch(path, {
    method, signal, timeoutMs: 60_000,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    const message = (await response.text()).trim();
    throw new Error(`${method} ${path} returned ${response.status}${message ? ` (${message.slice(0, 250)})` : ""}`);
  }
  return response.status === 204 ? null : response.json();
}

function PreviewRow({ preview, checked, onChange, busy }) {
  const deletion = preview.invalid.length > 0;
  return <article className="sc-video">
    <label className="sc-video-name">
      <input type="checkbox" checked={checked} disabled={busy || preview.missingDuration} onChange={onChange} />
      {preview.title} <small>#{preview.id}</small>
    </label>
    {preview.missingDuration ? <p>Video duration unavailable. Skipped.</p> :
      <details>
        <summary>{deletion
          ? `${preview.invalid.length} out-of-bounds ${preview.invalid.length === 1 ? "segment" : "segments"}. Delete all ${preview.segments.length} segments`
          : `Repair ${preview.repairs.length} short ${preview.repairs.length === 1 ? "segment" : "segments"}`}</summary>
        <ul>{deletion ? preview.invalid.map(segment =>
          <li key={segment.id}>#{segment.id} · {displayTime(segment.startSec)} to {displayTime(segment.endSec)} · video ends at {displayTime(preview.duration)}</li>
        ) : preview.repairs.map(({ segment, endSec }) =>
          <li key={segment.id}>#{segment.id} · {displayTime(segment.startSec)} · end {displayTime(segment.endSec)} → {displayTime(endSec)}</li>
        )}</ul>
      </details>}
  </article>;
}

export function SegmentCleanupPanel() {
  const [scope, setScope] = useState("");
  const [previews, setPreviews] = useState([]);
  const [selected, setSelected] = useState(new Set());
  const [busy, setBusy] = useState("");
  const [status, setStatus] = useState("");
  const [error, setError] = useState("");
  const active = useRef(null);

  async function scan() {
    if (busy) return;
    const controller = new AbortController();
    active.current = controller;
    setBusy("scan");
    setError("");
    setPreviews([]);
    setSelected(new Set());
    setStatus("Finding videos with segments…");
    const read = path => api(path, "GET", undefined, controller.signal);
    try {
      const requested = scope.trim() ? scope.trim().split(/[\s,]+/).map(Number) : [];
      if (requested.some(id => !Number.isSafeInteger(id) || id < 1))
        throw new Error("Enter video IDs separated by spaces or commas.");
      const ids = requested.length ? [...new Set(requested)] : await collectVideoIds(read);
      const issues = [];
      const errors = [];
      for (const [index, id] of ids.entries()) {
        setStatus(`Checking video ${index + 1} of ${ids.length}…`);
        try {
          const preview = await loadPreview(read, id);
          if (preview.invalid.length || preview.repairs.length || preview.missingDuration)
            issues.push(preview);
        } catch (failure) {
          if (controller.signal.aborted) throw failure;
          errors.push(`#${id}: ${failure.message}`);
        }
      }
      setPreviews(issues);
      setStatus(`Checked ${ids.length - errors.length} videos. ${issues.length} need review.`);
      if (errors.length) setError(`${errors.length} videos could not be checked. ${errors[0]}`);
    } catch (failure) {
      setStatus(controller.signal.aborted ? "Preview cancelled." : "");
      if (!controller.signal.aborted) setError(failure.message);
    } finally {
      active.current = null;
      setBusy("");
    }
  }

  const repairs = previews.filter(row => selected.has(row.id) && row.repairs.length);
  const deletions = previews.filter(row => selected.has(row.id) && row.invalid.length);
  const repairCount = repairs.reduce((count, row) => count + row.repairs.length, 0);
  const deleteCount = deletions.reduce((count, row) => count + row.segments.length, 0);
  const selectable = previews.filter(row => !row.missingDuration);

  async function apply(action) {
    if (busy) return;
    if (action === "delete" && !window.confirm(
      `Delete all ${deleteCount} segments from these ${deletions.length} videos?\n\n` +
      deletions.map(row => `${row.title} (#${row.id})`).join("\n")
    )) return;
    setBusy(action);
    setError("");
    setStatus("Applying cleanup…");
    let changed = 0;
    try {
      await applyCleanup(api, action === "delete" ? deletions : repairs, action, () => {
        changed++;
        setStatus(`${changed} segments processed…`);
      });
      setStatus(`${action === "delete" ? "Deleted" : "Repaired"} ${changed} segments. Run a new preview to check the results.`);
    } catch (failure) {
      setStatus(`${changed} segments processed before the cleanup stopped.`);
      setError(failure.message);
    } finally {
      setPreviews([]);
      setSelected(new Set());
      setBusy("");
    }
  }

  return <section className="sc-panel">
    <p>Review segments shorter than {shortDuration} second and timestamps outside their video.</p>
    <div className="sc-tools">
      <label>Video IDs <input value={scope} placeholder="All videos with segments" disabled={!!busy}
        onChange={event => setScope(event.target.value)} /></label>
      <button type="button" disabled={!!busy} onClick={scan}>Preview cleanup</button>
      {busy === "scan" && <button type="button" onClick={() => active.current?.abort()}>Cancel preview</button>}
    </div>
    {status && <p role="status">{status}</p>}
    {error && <p role="alert">{error}</p>}
    {selectable.length > 0 && <div className="sc-tools">
      <label><input type="checkbox" disabled={!!busy} checked={selected.size === selectable.length}
        onChange={event => setSelected(new Set(event.target.checked ? selectable.map(row => row.id) : []))} /> Select all affected videos</label>
      <button type="button" disabled={!!busy || !repairCount} onClick={() => apply("repair")}>Repair {repairCount} segments</button>
      <button type="button" className="sc-delete" disabled={!!busy || !deleteCount} onClick={() => apply("delete")}>Delete {deleteCount} segments</button>
    </div>}
    {previews.map(preview => <PreviewRow key={preview.id} preview={preview} busy={!!busy}
      checked={selected.has(preview.id)} onChange={event => {
        const next = new Set(selected);
        if (event.target.checked) next.add(preview.id);
        else next.delete(preview.id);
        setSelected(next);
      }} />)}
  </section>;
}

export default { components: { SegmentCleanupPanel } };
