// Gallery Organizer: the settings page (both steps, live sample, preview of every matching gallery, undo)
// and the button on a gallery's page. The bulk action on selected galleries calls /run through Cove itself.
import React from "@cove/runtime/react";
import { useQueryClient } from "@cove/runtime/react-query";
import { extensionFetch } from "@cove/runtime/api";

const base = "/api/extensions/io.github.crookedduck.gallery-organizer";
const h = React.createElement;

export const PRESETS = [
  ["Gallery", "$gallery"],
  ["Studio / Gallery", "$studio/$gallery"],
  ["Performer / Gallery", "$performer/$gallery"],
  ["Studio / Year / Gallery", "$studio/{$year/}$gallery"],
  ["Date Gallery", "{$date }$gallery"],
];

export const FIELDS = [
  ["performers", "Performers", "added; the image keeps its own"],
  ["tags", "Tags", "added; the image keeps its own"],
  ["studio", "Studio"],
  ["date", "Date"],
  ["photographer", "Photographer"],
  ["code", "Code"],
  ["details", "Details"],
];

// Galleries per preview request and per apply request.
const PAGE = 50;
// Rows drawn at once; the filter and the tabs narrow the rest.
const DRAWN = 300;

export async function call(method, path, data) {
  const response = await extensionFetch(base + path, {
    method,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    let message = (await response.text()).trim();
    try { message = JSON.parse(message).error || message; } catch { /* not JSON */ }
    throw new Error(message ? message.slice(0, 300) : `Cove answered HTTP ${response.status}`);
  }
  return response.json();
}

export const plural = (n, word, many) => `${n.toLocaleString()} ${n === 1 ? word : many || word + "s"}`;

// Cove's button looks (HERO_PRIMARY_ACTION_BUTTON_CLASS and HERO_ACTION_BUTTON_CLASS), a little smaller.
const PRIMARY = "inline-flex h-9 items-center rounded-lg bg-accent px-4 text-sm text-white transition-colors "
  + "hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-60";
const SECONDARY = "inline-flex h-9 items-center rounded-lg border border-border bg-card px-3 text-sm "
  + "transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60";
const HERO_BUTTON = "inline-flex h-10 items-center gap-1.5 rounded-lg border border-border bg-card px-3 text-sm "
  + "transition-colors hover:border-accent hover:text-foreground disabled:cursor-not-allowed disabled:opacity-60";
const INPUT = "h-9 rounded-lg border border-border bg-card px-3 text-sm";
const muted = { opacity: 0.7 };
const mono = { fontFamily: "ui-monospace, SFMono-Regular, Menlo, monospace", fontSize: "0.85em", wordBreak: "break-all" };
const old = { ...mono, opacity: 0.55, textDecoration: "line-through" };
const label = { fontSize: "0.7em", letterSpacing: "0.06em", textTransform: "uppercase", opacity: 0.6 };
const border = "1px solid var(--color-border, #333)";
const warn = { color: "var(--color-warning, #d9a400)" };

function Check({ label: text, hint, checked, disabled, onChange }) {
  return h("label", { style: { display: "flex", gap: "8px", alignItems: "baseline" } },
    h("input", { type: "checkbox", checked: !!checked, disabled, onChange: (e) => onChange(e.target.checked) }),
    h("span", null, text, hint ? h("small", { style: { ...muted, marginLeft: "6px" } }, hint) : null));
}

function Section({ title, children }) {
  return h("fieldset", { style: { display: "grid", gap: "8px", border: "none", padding: 0, margin: 0 } },
    h("legend", { style: { fontWeight: 600, marginBottom: "4px" } }, title), ...[].concat(children));
}

function useDebounced(value, ms) {
  const [current, setCurrent] = React.useState(value);
  React.useEffect(() => {
    const timer = setTimeout(() => setCurrent(value), ms);
    return () => clearTimeout(timer);
  }, [value, ms]);
  return current;
}

// A path below one of Cove's library folders, shown from that folder's name on: /data/images/Anna/Set → images/Anna/Set.
export function shortPath(path, libraries) {
  if (!path) return "";
  const root = (libraries || []).filter((r) => path === r || path.startsWith(r.endsWith("/") ? r : r + "/"))
    .sort((a, b) => b.length - a.length)[0];
  if (!root) return path;
  const name = root.replace(/\/+$/, "").split("/").pop() || root;
  return name + path.slice(root.replace(/\/+$/, "").length);
}

// Old folder crossed out above the new one, like the Renamer's live preview.
function FolderChange({ from, to, libraries, note }) {
  const moves = to && from !== to;
  return h("div", { style: { display: "grid", gap: "2px", minWidth: 0 } },
    moves && from ? h("span", { style: old, title: from }, shortPath(from, libraries)) : null,
    to ? h("span", { style: mono, title: to }, shortPath(to, libraries)) : from ? h("span", { style: { ...mono, ...muted }, title: from }, shortPath(from, libraries)) : null,
    note ? h("small", { style: note.warn ? warn : muted }, note.text) : null);
}

function Samples({ options, libraries }) {
  const debounced = useDebounced(options, 400);
  const [state, setState] = React.useState({ samples: [], error: null });
  React.useEffect(() => {
    let live = true;
    call("POST", "/sample", { options: debounced })
      .then((result) => live && setState(result), (error) => live && setState({ samples: [], error: error.message }));
    return () => { live = false; };
  }, [JSON.stringify(debounced)]);
  if (state.error) return h("p", { role: "alert", style: { color: "var(--color-destructive, #d33)" } }, state.error);
  if (!state.samples.length) return h("p", { style: muted }, "No galleries with images to show yet.");
  return h("div", { style: { display: "grid", gap: "8px" } },
    h("small", { style: muted }, "Live preview with your recent galleries:"),
    ...state.samples.map((s) => h("div", { key: s.id, style: { border, borderRadius: "10px", padding: "10px 12px", display: "grid", gap: "4px" } },
      h("span", { style: label }, s.name || `Gallery ${s.id}`),
      s.problem
        ? h(FolderChange, { from: s.current, libraries, note: { text: `Stays: ${s.problem}`, warn: true } })
        : h(FolderChange, { from: s.current, to: s.folder, libraries }))));
}

// Which tab a preview row belongs to. A row can be in several: one that changes can still leave files behind.
export function classify(row) {
  const move = row.move;
  const moves = !!move && !move.problem && move.moves > 0;
  const copies = !!row.copy && row.copy.updated > 0;
  const missing = !!move?.missing;
  const attention = !!move && (!!move.problem && !missing || move.skippedCount > 0);
  return { change: moves || copies, moves, copies, missing, attention, nothing: !(moves || copies) && !missing && !attention };
}

export function totals(rows) {
  const t = { all: rows.length, change: 0, attention: 0, missing: 0, nothing: 0, files: 0, images: 0, moving: 0, copying: 0 };
  for (const row of rows) {
    const c = classify(row);
    if (c.change) t.change++;
    if (c.attention) t.attention++;
    if (c.missing) t.missing++;
    if (c.nothing) t.nothing++;
    if (c.moves) { t.moving++; t.files += row.move.moves; }
    if (c.copies) { t.copying++; t.images += row.copy.updated; }
  }
  return t;
}

const TABS = [
  ["all", "All"],
  ["change", "Will change"],
  ["attention", "Needs attention"],
  ["missing", "Missing a value"],
  ["nothing", "Nothing to do"],
];

function copyText(copy) {
  if (!copy) return null;
  if (!copy.images) return { text: "No images" };
  if (!copy.updated) return { text: `Up to date (${plural(copy.images, "image")})`, quiet: true };
  const fields = Object.entries(copy.fields || {}).filter(([, n]) => n > 0).map(([f]) => f).join(", ");
  return { text: `${copy.updated.toLocaleString()} of ${plural(copy.images, "image")}`, detail: fields };
}

function moveNote(move) {
  if (!move) return null;
  if (move.problem) return { text: `Stays: ${move.problem}`, warn: !move.missing };
  const parts = [];
  if (move.moves) parts.push(move.zip ? (move.moves > 1 ? `the zip and ${plural(move.moves - 1, "file")}` : "the zip") : plural(move.moves, "file"));
  const extra = [];
  if (move.moves && move.alreadyThere) extra.push(`${move.alreadyThere} already there`);
  if (move.skippedCount) extra.push(`${move.skippedCount} stay${move.skippedCount === 1 ? "s" : ""} where ${move.skippedCount === 1 ? "it is" : "they are"}`);
  const head = move.moves ? `Moves ${parts.join("")}` : move.alreadyThere ? "Already in place" : "Nothing to move";
  return { text: head + (extra.length ? ` (${extra.join(", ")})` : ""), warn: move.skippedCount > 0 };
}

const GRID = { display: "grid", gridTemplateColumns: "minmax(9rem, 1fr) minmax(7rem, 0.7fr) minmax(0, 2.2fr)", gap: "12px", alignItems: "start" };

function PreviewRow({ row, libraries }) {
  const [open, setOpen] = React.useState(false);
  const move = row.move;
  const copy = copyText(row.copy);
  const details = (move?.examples?.length || 0) + (move?.skipped?.length || 0) > 0;
  const changes = classify(row).change;
  return h("li", { style: { padding: "10px 12px", borderTop: border, opacity: changes ? 1 : 0.75 } },
    h("div", { style: GRID },
      h("div", { style: { display: "grid", gap: "2px", minWidth: 0 } },
        h("a", { href: `/gallery/${row.id}`, target: "_blank", rel: "noopener noreferrer", style: { fontWeight: 600, wordBreak: "break-word" } }, row.name || `Gallery ${row.id}`),
        details ? h("button", { type: "button", onClick: () => setOpen(!open), style: { fontSize: "0.8em", textDecoration: "underline", justifySelf: "start", ...muted } }, open ? "Hide files" : "Show files") : null),
      h("div", { style: { display: "grid", gap: "2px" } },
        copy ? h("span", { style: copy.quiet ? muted : null }, copy.text) : h("span", { style: muted }, "–"),
        copy?.detail ? h("small", { style: muted }, copy.detail) : null),
      move ? h(FolderChange, { from: move.currentFolder, to: move.problem ? null : move.folder, libraries, note: moveNote(move) })
        : h("span", { style: muted }, "–")),
    open ? h("ul", { style: { listStyle: "none", margin: "8px 0 0 0", paddingLeft: "16px", display: "grid", gap: "6px" } },
      ...(move.examples || []).map((m, i) => h("li", { key: "m" + i, style: { display: "grid" } },
        h("span", { style: old }, shortPath(m.from, libraries)), h("span", { style: mono }, shortPath(m.to, libraries)))),
      move.moves > (move.examples || []).length ? h("li", { key: "more", style: muted }, `… and ${plural(move.moves - move.examples.length, "more file")}`) : null,
      ...(move.skipped || []).map((s, i) => h("li", { key: "s" + i, style: { display: "grid" } },
        h("span", { style: mono }, shortPath(s.path, libraries)), h("small", { style: warn }, `stays: ${s.reason}`)))) : null);
}

function Progress({ done, total, text }) {
  const percent = total ? Math.min(100, Math.round((done / total) * 100)) : 0;
  return h("div", { style: { display: "grid", gap: "6px" } },
    h("div", { role: "progressbar", "aria-valuenow": percent, "aria-valuemin": 0, "aria-valuemax": 100,
      style: { height: "6px", borderRadius: "3px", background: "var(--color-border, #333)", overflow: "hidden" } },
      h("div", { className: "bg-accent", style: { width: `${percent}%`, height: "100%", transition: "width 0.2s" } })),
    h("small", { style: muted }, text));
}

function Preview({ options, saveFirst, busy, setBusy, libraries }) {
  const [scan, setScan] = React.useState(null); // { rows, total, libraryTotal, done }
  const [tab, setTab] = React.useState("change");
  const [search, setSearch] = React.useState("");
  const [drawAll, setDrawAll] = React.useState(false);
  const [status, setStatus] = React.useState("");
  const [applying, setApplying] = React.useState(null); // { done, total }
  const generation = React.useRef(0);
  const queryClient = useQueryClient();
  React.useEffect(() => () => { generation.current++; }, []);

  const run = async () => {
    const mine = ++generation.current;
    setBusy(true);
    setStatus("");
    setDrawAll(false);
    try {
      if (!(await saveFirst())) return;
      let rows = [];
      let cursor = null;
      setScan({ rows, total: null, libraryTotal: null, done: false });
      do {
        const page = await call("POST", "/preview", { cursor, limit: PAGE });
        if (generation.current !== mine) return;
        rows = rows.concat(page.galleries);
        cursor = page.nextCursor;
        setScan({ rows, total: page.total, libraryTotal: page.libraryTotal, done: cursor == null });
      } while (cursor != null);
      setTab(totals(rows).change ? "change" : "all");
    } catch (error) {
      if (generation.current === mine) setStatus(error.message);
    } finally {
      if (generation.current === mine) setBusy(false);
    }
  };

  const stop = () => {
    generation.current++;
    setBusy(false);
    setScan((s) => s && { ...s, stopped: true });
  };

  const rows = scan?.rows || [];
  const t = totals(rows);
  const needle = search.trim().toLowerCase();
  const filtered = rows.filter((row) => (tab === "all" || classify(row)[tab])
    && (!needle || [row.name, row.move?.currentFolder, row.move?.folder, String(row.id)].some((v) => v && v.toLowerCase().includes(needle))));
  const drawn = drawAll ? filtered : filtered.slice(0, DRAWN);
  const changing = rows.filter((row) => classify(row).change);
  const steps = [options.copyToImages && "copy details", options.moveToFolders && "move files"].filter(Boolean).join(" and ");

  const apply = async () => {
    const what = [t.copying && `copy details to ${plural(t.images, "image")}`, t.moving && `move ${plural(t.files, "file")}`].filter(Boolean).join(" and ");
    if (!window.confirm(`Apply to ${plural(changing.length, "gallery", "galleries")}: ${what}? File names stay the same. `
      + "Undo below moves the files back; copied details stay on the images.")) return;
    setBusy(true);
    setStatus("");
    const ids = changing.map((r) => r.id);
    let runId = null;
    const sum = { files: 0, images: 0, stayed: 0, galleries: 0 };
    try {
      for (let i = 0; i < ids.length; i += PAGE) {
        setApplying({ done: i, total: ids.length });
        const result = await call("POST", "/run", { entityIds: ids.slice(i, i + PAGE), apply: true, continueRun: runId });
        runId = result.runId || runId;
        for (const g of result.galleries) {
          sum.galleries++;
          sum.files += g.move && !g.move.problem ? g.move.moves : 0;
          sum.images += g.copy ? g.copy.updated : 0;
          sum.stayed += g.move ? g.move.skippedCount : 0;
        }
      }
      setStatus(`Done with ${plural(sum.galleries, "gallery", "galleries")}: `
        + [options.copyToImages && `updated details on ${plural(sum.images, "image")}`, options.moveToFolders && `moved ${plural(sum.files, "file")}`].filter(Boolean).join(", ")
        + "." + (sum.stayed ? ` ${plural(sum.stayed, "file")} stayed where ${sum.stayed === 1 ? "it was" : "they were"}; preview again to see why.` : ""));
      setScan(null);
      queryClient.invalidateQueries();
    } catch (error) {
      setStatus(`Stopped after ${plural(sum.galleries, "gallery", "galleries")}: ${error.message}`);
      setScan(null);
    } finally {
      setApplying(null);
      setBusy(false);
    }
  };

  const scope = options.onlyOrganizedGalleries ? "organized galleries with images" : "galleries with images";

  return h(Section, { title: "Preview and apply" }, [
    h("p", { key: "p", style: muted }, `Checks every one of your ${scope} with the saved settings and shows what would change. Nothing changes until you press Apply.`),
    h("div", { key: "b", style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "center" } },
      h("button", { type: "button", className: SECONDARY, disabled: busy || !steps, onClick: run }, scan ? "Preview again" : "Save and preview"),
      scan && !scan.done && !scan.stopped ? h("button", { type: "button", className: SECONDARY, onClick: stop }, "Stop") : null,
      scan?.done && changing.length ? h("button", { type: "button", className: PRIMARY, disabled: busy, onClick: apply },
        `Apply to ${plural(changing.length, "gallery", "galleries")}`) : null),
    !steps ? h("p", { key: "off", style: warn }, "Turn on Copy to images or Move to folders above.") : null,
    scan && !scan.done && !scan.stopped ? h(Progress, { key: "sp", done: rows.length, total: scan.total,
      text: scan.total == null ? "Counting galleries…" : `Checked ${rows.length.toLocaleString()} of ${plural(scan.total, "gallery", "galleries")}…` }) : null,
    applying ? h(Progress, { key: "ap", done: applying.done, total: applying.total,
      text: `Applying… ${applying.done.toLocaleString()} of ${plural(applying.total, "gallery", "galleries")} done` }) : null,
    status ? h("p", { key: "s", role: "status" }, status) : null,
    scan && scan.total != null ? h("p", { key: "sum", role: "status" },
      h("b", null, `Matched ${plural(scan.total, "gallery", "galleries")}`),
      ` (${scope}, of ${scan.libraryTotal.toLocaleString()} in Cove)`,
      scan.stopped && !scan.done ? `. Stopped after ${rows.length.toLocaleString()}; the counts below cover those.` : ". ",
      rows.length ? [
        t.change ? `${plural(t.change, "gallery", "galleries")} will change: ` + [t.copying && `details copied to ${plural(t.images, "image")}`, t.moving && `${plural(t.files, "file")} moved`].filter(Boolean).join(", ") + ". " : "Nothing will change. ",
        t.missing ? `${t.missing.toLocaleString()} lack a value the template needs. ` : "",
        t.attention ? `${t.attention.toLocaleString()} need attention. ` : "",
      ].join("") : null) : null,
    scan && rows.length ? h("div", { key: "tabs", style: { display: "flex", gap: "6px", flexWrap: "wrap" } },
      ...TABS.filter(([key]) => key === "all" || t[key] > 0).map(([key, text]) => h("button", {
        key, type: "button", "aria-pressed": tab === key, onClick: () => { setTab(key); setDrawAll(false); },
        className: `rounded-lg border px-3 py-1 text-xs font-medium ${tab === key ? "border-accent bg-accent/15 text-foreground" : "border-border bg-card text-secondary hover:text-foreground"}`,
      }, `${text} (${t[key].toLocaleString()})`))) : null,
    scan && rows.length ? h("input", { key: "f", className: INPUT, value: search, placeholder: `Filter ${plural(filtered.length, "gallery", "galleries")} by name or folder`,
      "aria-label": "Filter the preview", onChange: (e) => { setSearch(e.target.value); setDrawAll(false); } }) : null,
    scan && rows.length ? h("div", { key: "t", style: { border, borderRadius: "10px", overflow: "hidden" } },
      h("div", { style: { ...GRID, padding: "8px 12px", ...label } },
        h("span", null, "Gallery"),
        h("span", null, options.copyToImages ? "Images to update" : ""),
        h("span", null, options.moveToFolders ? "Folder: now, then new" : "")),
      h("ul", { style: { listStyle: "none", padding: 0, margin: 0, maxHeight: "65vh", overflowY: "auto" } },
        ...drawn.map((row) => h(PreviewRow, { key: row.id, row, libraries })),
        filtered.length === 0 ? h("li", { key: "none", style: { padding: "16px 12px", borderTop: border, ...muted } }, needle ? "No gallery matches that filter." : "No galleries in this view.") : null),
      h("div", { style: { display: "flex", justifyContent: "space-between", alignItems: "center", gap: "8px", padding: "8px 12px", borderTop: border, fontSize: "0.8em", ...muted } },
        h("span", null, `Showing ${drawn.length.toLocaleString()} of ${plural(filtered.length, "gallery", "galleries")}${scan.done ? "" : " so far"}`),
        filtered.length > drawn.length ? h("button", { type: "button", style: { textDecoration: "underline" }, onClick: () => setDrawAll(true) }, `Show all ${filtered.length.toLocaleString()}`) : null)) : null,
    scan?.done && scan.total === 0 ? h("p", { key: "empty", style: muted },
      options.onlyOrganizedGalleries ? "No organized gallery has images. Mark galleries organized, or turn off Only galleries marked organized." : "No gallery has images.") : null,
  ]);
}

function Undo({ busy, setBusy }) {
  const [runs, setRuns] = React.useState(null);
  const [status, setStatus] = React.useState("");
  const queryClient = useQueryClient();
  const refresh = () => call("GET", "/runs").then(setRuns, (error) => setStatus(error.message));
  React.useEffect(() => { refresh(); }, [busy]);

  const undo = async () => {
    const last = runs[0];
    if (!window.confirm(`Move the ${last.files} files of the last run back where they were? Copied details stay on the images.`)) return;
    setBusy(true);
    setStatus("Moving back…");
    try {
      const result = await call("POST", "/undo");
      setStatus(result.message);
      queryClient.invalidateQueries();
    } catch (error) {
      setStatus(error.message);
    } finally {
      setBusy(false);
    }
  };

  return h(Section, { title: "Undo" }, [
    h("p", { key: "h", style: muted }, "Moves the files of the last run back and points the galleries at their old folders. Copied details stay on the images. The last 20 runs are kept, newest first."),
    !runs ? h("p", { key: "l" }, "Loading…")
      : runs.length === 0 ? h("p", { key: "n", style: muted }, "Nothing to undo yet.")
      : h("ul", { key: "r", style: { margin: 0, paddingLeft: "18px" } }, ...runs.slice(0, 5).map((run, i) =>
        h("li", { key: i }, `${new Date(run.at).toLocaleString()}: ${plural(run.files, "file")} of ${plural(run.galleries, "gallery", "galleries")}`))),
    runs && runs.length ? h("div", { key: "b" }, h("button", { type: "button", className: SECONDARY, disabled: busy, onClick: undo }, "Undo the last run")) : null,
    status ? h("p", { key: "s", role: "status" }, status) : null,
  ]);
}

function GalleryOrganizerPage() {
  const [options, setOptions] = React.useState(null);
  const [saved, setSaved] = React.useState(null);
  const [info, setInfo] = React.useState({ libraries: [], tokens: [], cases: [] });
  const [status, setStatus] = React.useState("");
  const [busy, setBusy] = React.useState(false);

  React.useEffect(() => {
    call("GET", "/options").then((o) => { setOptions(o); setSaved(o); }, (error) => setStatus(error.message));
    call("GET", "/info").then(setInfo, () => {});
  }, []);

  if (!options) return h("p", { role: "status" }, status || "Loading…");

  const set = (key) => (value) => { setOptions({ ...options, [key]: value }); setStatus(""); };
  const setCopy = (key) => (value) => { setOptions({ ...options, copy: { ...options.copy, [key]: value } }); setStatus(""); };
  const setFolder = (key) => (value) => { setOptions({ ...options, folders: { ...options.folders, [key]: value } }); setStatus(""); };
  const folders = options.folders;
  const dirty = JSON.stringify(options) !== JSON.stringify(saved);
  const save = async () => {
    setStatus("Saving…");
    try {
      const result = await call("PUT", "/options", options);
      setOptions(result);
      setSaved(result);
      setStatus("Saved.");
      return true;
    } catch (error) {
      setStatus(error.message);
      return false;
    }
  };
  const saveFirst = async () => (dirty ? save() : true);
  const number = (key) => (e) => setFolder(key)(Math.max(0, parseInt(e.target.value, 10) || 0));
  const off = { opacity: 0.5, pointerEvents: "none" };

  return h("div", { style: { display: "grid", gap: "24px", maxWidth: "60rem" } },
    h("p", null, "For each gallery, Gallery Organizer first copies the gallery's performers, tags, studio and other details to its images, ",
      "then moves the images into a folder named after the gallery. Every file keeps its name, and a zip gallery moves as one zip. Use ",
      h("b", null, "Copy & move"), " on a gallery's page, ", h("b", null, "Copy to images and move"), " with galleries selected, or the preview below."),

    h(Section, { title: "Galleries" }, [
      h(Check, { key: "o", label: "Only galleries marked organized", hint: "the others are skipped", checked: options.onlyOrganizedGalleries, disabled: busy, onChange: set("onlyOrganizedGalleries") }),
      h(Check, { key: "d", label: "Dry run", hint: "the gallery button and the bulk action only report what they would do",
        checked: options.dryRun, disabled: busy, onChange: set("dryRun") }),
    ]),

    h(Section, { title: "1. Copy to images" }, [
      h(Check, { key: "on", label: "Copy the gallery's details to its images", checked: options.copyToImages, disabled: busy, onChange: set("copyToImages") }),
      h("div", { key: "f", style: { display: "grid", gap: "6px", paddingLeft: "24px", ...(options.copyToImages ? null : off) } },
        ...FIELDS.map(([key, text, hint]) => h(Check, { key, label: text, hint, checked: options.copy[key], disabled: busy, onChange: setCopy(key) })),
        h(Check, { key: "ov", label: "Replace values the image already has", hint: "studio, date, photographer, code and details; otherwise only empty fields are filled",
          checked: options.copy.overwrite, disabled: busy, onChange: setCopy("overwrite") }),
        h(Check, { key: "so", label: "Skip images marked organized", checked: options.copy.skipOrganized, disabled: busy, onChange: setCopy("skipOrganized") })),
    ]),

    h(Section, { title: "2. Move to folders" }, [
      h(Check, { key: "on", label: "Move the gallery's images into its folder", checked: options.moveToFolders, disabled: busy, onChange: set("moveToFolders") }),
      h("div", { key: "body", style: { display: "grid", gap: "10px", paddingLeft: "24px", ...(options.moveToFolders ? null : off) } },
        h("div", { style: { display: "flex", gap: "6px", flexWrap: "wrap" } },
          ...PRESETS.map(([text, template]) => h("button", { key: template, type: "button", className: SECONDARY, disabled: busy,
            onClick: () => setFolder("template")(template) }, text))),
        h("input", { className: INPUT, style: { ...mono, fontSize: "0.95em" }, value: folders.template, disabled: busy,
          "aria-label": "Folder template", spellCheck: false, onChange: (e) => setFolder("template")(e.target.value) }),
        h("small", { style: muted }, "Use / between folders. Text in { } only appears when a token in it has a value, ",
          "and a gallery missing any other token is skipped (see below). Write $$ for a dollar sign."),
        h("label", { style: { display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" } },
          h("span", null, "Write token values in"),
          h("select", { className: INPUT, value: folders.tokenCase || "", disabled: busy, "aria-label": "Case of token values", onChange: (e) => setFolder("tokenCase")(e.target.value) },
            ...info.cases.map((c) => h("option", { key: c.name, value: c.name }, `${c.label}: ${c.example}`))),
          h("small", { style: muted }, "text you type in the template stays as typed")),
        h(Samples, { options: folders, libraries: info.libraries }),
        h("details", null, h("summary", null, "Tokens"),
          h("table", { style: { marginTop: "6px", borderSpacing: "12px 2px" } }, h("tbody", null,
            ...info.tokens.map((tk) => h("tr", { key: tk.name }, h("td", { style: mono }, tk.name), h("td", null, tk.help)))))),
        h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Under"),
          h("select", { className: INPUT, value: folders.under, disabled: busy, onChange: (e) => setFolder("under")(e.target.value) },
            h("option", { value: "" }, "The library folder the files are in now"),
            ...info.libraries.map((path) => h("option", { key: path, value: path }, path)))),
        h("label", { style: { display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" } },
          h("span", null, "Keep the first"),
          h("input", { className: INPUT, style: { width: "5rem" }, type: "number", min: 0, max: 10, value: folders.keepFolders ?? 0,
            disabled: busy, "aria-label": "Folders to keep", onChange: number("keepFolders") }),
          h("span", null, "folders below the library folder")),
        h("small", { style: muted }, "The template starts below them. With 1, files in LIBRARY/Anna/old/set go to ",
          "LIBRARY/Anna/ plus the template, so each performer folder keeps its own galleries. 0 starts at the library folder."),
        h("div", { style: { display: "flex", gap: "16px", flexWrap: "wrap", alignItems: "end" } },
          h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Between names"),
            h("input", { className: INPUT, style: { width: "6rem" }, value: folders.separator, disabled: busy, onChange: (e) => setFolder("separator")(e.target.value) })),
          h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Most performers"),
            h("input", { className: INPUT, style: { width: "6rem" }, type: "number", min: 0, value: folders.performerLimit, disabled: busy, onChange: number("performerLimit") })),
          h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Most tags"),
            h("input", { className: INPUT, style: { width: "6rem" }, type: "number", min: 0, value: folders.tagLimit, disabled: busy, onChange: number("tagLimit") }))),
        h("small", { style: muted }, "For $performers and $tags. Names are sorted alphabetically; 0 uses all of them."),
        h(Check, { label: "Skip galleries missing a value the template needs", hint: "e.g. no studio for $studio; tokens inside { } stay optional",
          checked: folders.skipMissingTokens, disabled: busy, onChange: setFolder("skipMissingTokens") }),
        h(Check, { label: "Link galleries without a folder to their new folder", hint: "so a scan doesn't make a second gallery there",
          checked: folders.linkGalleryFolder, disabled: busy, onChange: setFolder("linkGalleryFolder") }),
        h(Check, { label: "Delete folders the move leaves empty", hint: "only completely empty ones, never a library folder",
          checked: folders.removeEmptyFolders, disabled: busy, onChange: setFolder("removeEmptyFolders") })),
    ]),

    h("div", { style: { display: "flex", gap: "12px", alignItems: "center" } },
      h("button", { type: "button", className: PRIMARY, disabled: busy || !dirty, onClick: save }, "Save"),
      h("span", { role: "status" }, status || (dirty ? "Unsaved changes." : ""))),

    h(Preview, { options, saveFirst, busy, setBusy, libraries: info.libraries }),
    h(Undo, { busy, setBusy }));
}

export function buttonLabel(options) {
  const text = options.copyToImages && options.moveToFolders ? "Copy & move"
    : options.copyToImages ? "Copy to images" : options.moveToFolders ? "Move to folder" : "Copy & move";
  return options.dryRun ? `${text} (dry run)` : text;
}

// The confirmation before a real run on one gallery, from its preview row.
export function confirmText(row) {
  const parts = [];
  if (row.copy?.updated) parts.push(`copy its details to ${plural(row.copy.updated, "image")}`);
  if (row.move && !row.move.problem && row.move.moves)
    parts.push(`move ${row.move.zip ? "the zip" : plural(row.move.moves, "file")} to ${row.move.folder}`);
  return parts.length ? `For this gallery: ${parts.join(", then ")}? File names stay the same.` : null;
}

function GalleryOrganizerButton({ gallery }) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = React.useState(false);
  const [options, setOptions] = React.useState({ dryRun: true, copyToImages: true, moveToFolders: true });
  // Re-read on every gallery so a changed setting shows without reloading the page.
  React.useEffect(() => {
    call("GET", "/options").then(setOptions, () => {});
  }, [gallery?.id]);
  if (!gallery?.id) return null;

  const run = async () => {
    setBusy(true);
    try {
      if (!options.dryRun) {
        // Show what will happen before changing anything.
        const preview = await call("POST", "/preview", { ids: [gallery.id], limit: 1 });
        const row = preview.galleries[0];
        const question = row && !row.skippedUnorganized ? confirmText(row) : null;
        if (question && !window.confirm(question)) return;
      }
      const result = await call("POST", "/run", { entityIds: [gallery.id] });
      setOptions({ ...options, dryRun: !!result.dryRun });
      window.alert(result.message);
      // After the alert: Cove caches reads for a second, so an immediate refetch can return the old values.
      if (!result.dryRun) queryClient.invalidateQueries();
    } catch (error) {
      window.alert(error.message || "Gallery Organizer failed.");
    } finally {
      setBusy(false);
    }
  };

  return h("button", { type: "button", className: HERO_BUTTON, disabled: busy, onClick: run,
    title: "Copy this gallery's details to its images and move them into the gallery's folder (Settings → Extensions → Gallery Organizer)" },
    busy ? "Working…" : buttonLabel(options));
}

export default {
  components: { GalleryOrganizerPage, GalleryOrganizerButton },
};
