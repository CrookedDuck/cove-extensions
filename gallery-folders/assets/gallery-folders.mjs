// Gallery Folders: the settings page (template, live sample, preview of every gallery, undo) and the
// button on a gallery's page. The bulk action on selected galleries calls the /move endpoint through Cove itself.
import React from "@cove/runtime/react";
import { useQueryClient } from "@cove/runtime/react-query";
import { extensionFetch } from "@cove/runtime/api";

const base = "/api/extensions/io.github.crookedduck.gallery-folders";
const h = React.createElement;

export const PRESETS = [
  ["Gallery", "$gallery"],
  ["Studio / Gallery", "$studio/$gallery"],
  ["Performer / Gallery", "$performer/$gallery"],
  ["Studio / Year / Gallery", "$studio/{$year/}$gallery"],
  ["Date Gallery", "{$date }$gallery"],
];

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

function Check({ label, hint, checked, disabled, onChange }) {
  return h("label", { style: { display: "flex", gap: "8px", alignItems: "baseline" } },
    h("input", { type: "checkbox", checked: !!checked, disabled, onChange: (e) => onChange(e.target.checked) }),
    h("span", null, label, hint ? h("small", { style: { ...muted, marginLeft: "6px" } }, hint) : null));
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

function Samples({ options }) {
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
  return h("div", { style: { display: "grid", gap: "4px" } },
    h("small", { style: muted }, "With your recent galleries:"),
    ...state.samples.map((s) => h("div", { key: s.id, style: { display: "flex", gap: "8px", flexWrap: "wrap" } },
      h("span", null, s.name || `Gallery ${s.id}`, " →"),
      s.problem ? h("span", { style: muted }, s.problem) : h("span", { style: mono }, s.folder))));
}

function describeRow(row) {
  if (row.problem) return `Left alone: ${row.problem}.`;
  const parts = [];
  if (row.moves) parts.push(row.zip ? (row.moves > 1 ? `the zip and ${row.moves - 1} files` : "the zip") : `${row.moves} file${row.moves === 1 ? "" : "s"}`);
  const text = row.moves ? `Moves ${parts.join("")}` : row.alreadyThere ? "Already in place" : "Nothing to move";
  const extra = [];
  if (row.moves && row.alreadyThere) extra.push(`${row.alreadyThere} already there`);
  if (row.skippedCount) extra.push(`${row.skippedCount} left where they are`);
  return text + (extra.length ? ` (${extra.join(", ")})` : "") + ".";
}

function PreviewRow({ row }) {
  const [open, setOpen] = React.useState(false);
  const details = (row.examples?.length || row.skipped?.length) > 0;
  return h("li", { style: { padding: "8px 0", borderTop: "1px solid var(--color-border, #333)" } },
    h("div", { style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "baseline" } },
      h("a", { href: `/gallery/${row.id}`, style: { fontWeight: 600 } }, row.name || `Gallery ${row.id}`),
      row.folder && !row.problem ? h("span", { style: mono }, "→ ", row.folder) : null),
    h("div", { style: { display: "flex", gap: "8px", alignItems: "baseline" } },
      h("small", { style: muted }, describeRow(row)),
      details ? h("button", { type: "button", onClick: () => setOpen(!open), style: { fontSize: "0.8em", textDecoration: "underline" } }, open ? "Hide" : "Details") : null),
    open ? h("ul", { style: { margin: "4px 0 0 16px", display: "grid", gap: "2px" } },
      ...(row.examples || []).map((m, i) => h("li", { key: "m" + i, style: mono }, m.from, " → ", m.to)),
      row.moves > (row.examples || []).length ? h("li", { key: "more", style: muted }, `… and ${row.moves - row.examples.length} more`) : null,
      ...(row.skipped || []).map((s, i) => h("li", { key: "s" + i }, h("span", { style: mono }, s.path), h("small", { style: muted }, ` stays: ${s.reason}`)))) : null);
}

function Preview({ saveFirst, busy, setBusy }) {
  const [rows, setRows] = React.useState(null);
  const [cursor, setCursor] = React.useState(null);
  const [onlyMoves, setOnlyMoves] = React.useState(true);
  const [status, setStatus] = React.useState("");
  const queryClient = useQueryClient();

  const load = async (from) => {
    setBusy(true);
    setStatus("Previewing…");
    try {
      if (from == null && !(await saveFirst())) return;
      const page = await call("POST", "/preview", { cursor: from, limit: 50 });
      setRows(from == null ? page.galleries : [...(rows || []), ...page.galleries]);
      setCursor(page.nextCursor);
      setStatus("");
    } catch (error) {
      setStatus(error.message);
    } finally {
      setBusy(false);
    }
  };

  const movable = (rows || []).filter((r) => !r.problem && r.moves > 0);
  const quiet = (r) => r.missing || /not marked organized/.test(r.problem || "");
  const shown = (rows || []).filter((r) => !onlyMoves || !r.problem && r.moves > 0 || r.problem && !quiet(r) || r.skippedCount);
  const hiddenMissing = onlyMoves ? (rows || []).filter((r) => r.missing).length : 0;
  const files = movable.reduce((sum, r) => sum + r.moves, 0);

  const apply = async () => {
    if (!window.confirm(`Move ${files} file${files === 1 ? "" : "s"} of ${movable.length} galler${movable.length === 1 ? "y" : "ies"} into their folders? File names stay the same. You can undo this below.`)) return;
    setBusy(true);
    setStatus("Moving…");
    try {
      const result = await call("POST", "/move", { entityIds: movable.map((r) => r.id), apply: true });
      setStatus(result.message);
      setRows(null);
      setCursor(null);
      queryClient.invalidateQueries();
    } catch (error) {
      setStatus(error.message);
    } finally {
      setBusy(false);
    }
  };

  return h(Section, { title: "Preview and move" }, [
    h("p", { key: "p", style: muted }, "Lists every gallery with the saved settings and what would move. Nothing is moved until you press Move."),
    h("div", { key: "b", style: { display: "flex", gap: "8px", flexWrap: "wrap", alignItems: "center" } },
      h("button", { type: "button", className: SECONDARY, disabled: busy, onClick: () => load(null) }, rows ? "Preview again" : "Save and preview"),
      rows && movable.length ? h("button", { type: "button", className: PRIMARY, disabled: busy, onClick: apply },
        `Move ${files} file${files === 1 ? "" : "s"} of ${movable.length} galler${movable.length === 1 ? "y" : "ies"}`) : null,
      rows ? h(Check, { label: "Hide galleries with nothing to move", checked: onlyMoves, onChange: setOnlyMoves }) : null),
    h("p", { key: "s", role: "status" }, status),
    hiddenMissing ? h("p", { key: "hm", style: muted }, `${hiddenMissing} galler${hiddenMissing === 1 ? "y is" : "ies are"} hidden because a value the template needs is missing, such as a studio.`) : null,
    rows ? h("ul", { key: "l", style: { listStyle: "none", padding: 0, margin: 0 } },
      ...shown.map((row) => h(PreviewRow, { key: row.id, row })),
      shown.length === 0 ? h("li", { key: "none", style: muted }, rows.length ? "Every gallery on this page is already in place." : "There are no galleries.") : null) : null,
    rows && cursor != null ? h("div", { key: "m" }, h("button", { type: "button", className: SECONDARY, disabled: busy, onClick: () => load(cursor) },
      `Show more (${rows.length} galleries checked so far)`)) : null,
  ]);
}

function Undo({ busy, setBusy }) {
  const [runs, setRuns] = React.useState(null);
  const [status, setStatus] = React.useState("");
  const queryClient = useQueryClient();
  const refresh = () => call("GET", "/runs").then(setRuns, (error) => setStatus(error.message));
  React.useEffect(() => { refresh(); }, []);

  const undo = async () => {
    const last = runs[0];
    if (!window.confirm(`Move the ${last.files} files of the last run back where they were?`)) return;
    setBusy(true);
    setStatus("Moving back…");
    try {
      const result = await call("POST", "/undo");
      setStatus(result.message);
      queryClient.invalidateQueries();
      await refresh();
    } catch (error) {
      setStatus(error.message);
    } finally {
      setBusy(false);
    }
  };

  return h(Section, { title: "Undo" }, [
    !runs ? h("p", { key: "l" }, "Loading…")
      : runs.length === 0 ? h("p", { key: "n", style: muted }, "Nothing to undo yet. The last 20 runs are kept, newest first.")
      : h("ul", { key: "r", style: { margin: 0, paddingLeft: "18px" } }, ...runs.slice(0, 5).map((run, i) =>
        h("li", { key: i }, `${new Date(run.at).toLocaleString()}: ${run.files} file${run.files === 1 ? "" : "s"} of ${run.galleries} galler${run.galleries === 1 ? "y" : "ies"}`))),
    runs && runs.length ? h("div", { key: "b" }, h("button", { type: "button", className: SECONDARY, disabled: busy, onClick: undo }, "Undo the last run")) : null,
    h("p", { key: "s", role: "status" }, status),
  ]);
}

function GalleryFoldersPage() {
  const [options, setOptions] = React.useState(null);
  const [saved, setSaved] = React.useState(null);
  const [info, setInfo] = React.useState({ libraries: [], tokens: [] });
  const [status, setStatus] = React.useState("");
  const [busy, setBusy] = React.useState(false);

  React.useEffect(() => {
    call("GET", "/options").then((o) => { setOptions(o); setSaved(o); }, (error) => setStatus(error.message));
    call("GET", "/info").then(setInfo, () => {});
  }, []);

  if (!options) return h("p", { role: "status" }, status || "Loading…");

  const set = (key) => (value) => { setOptions({ ...options, [key]: value }); setStatus(""); };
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
  const number = (key) => (e) => set(key)(Math.max(0, parseInt(e.target.value, 10) || 0));

  return h("div", { style: { display: "grid", gap: "20px", maxWidth: "52rem" } },
    h("p", null, "Moves each gallery's images into a folder named after the gallery. Every file keeps its name. ",
      "A zip gallery moves as one zip. Use ", h("b", null, "Move to folder"), " on a gallery's page, ",
      h("b", null, "Move to gallery folders"), " with galleries selected, or the preview below."),

    h(Section, { title: "Folder" }, [
      h("div", { key: "p", style: { display: "flex", gap: "6px", flexWrap: "wrap" } },
        ...PRESETS.map(([label, template]) => h("button", { key: template, type: "button", className: SECONDARY, disabled: busy,
          onClick: () => set("template")(template) }, label))),
      h("input", { key: "t", className: INPUT, style: { ...mono, fontSize: "0.95em" }, value: options.template, disabled: busy,
        "aria-label": "Folder template", spellCheck: false, onChange: (e) => set("template")(e.target.value) }),
      h("small", { key: "h", style: muted }, "Use / between folders. Text in { } only appears when a token in it has a value, ",
        "and a gallery missing any other token is skipped (see below). Write $$ for a dollar sign."),
      h(Samples, { key: "s", options }),
      h("details", { key: "d" }, h("summary", null, "Tokens"),
        h("table", { style: { marginTop: "6px", borderSpacing: "12px 2px" } }, h("tbody", null,
          ...info.tokens.map((t) => h("tr", { key: t.name }, h("td", { style: mono }, t.name), h("td", null, t.help)))))),
      h("label", { key: "u", style: { display: "grid", gap: "4px" } }, h("span", null, "Under"),
        h("select", { className: INPUT, value: options.under, disabled: busy, onChange: (e) => set("under")(e.target.value) },
          h("option", { value: "" }, "The library folder the files are in now"),
          ...info.libraries.map((path) => h("option", { key: path, value: path }, path)))),
      h("label", { key: "k", style: { display: "flex", gap: "8px", alignItems: "center", flexWrap: "wrap" } },
        h("span", null, "Keep the first"),
        h("input", { className: INPUT, style: { width: "5rem" }, type: "number", min: 0, max: 10, value: options.keepFolders ?? 0,
          disabled: busy, "aria-label": "Folders to keep", onChange: number("keepFolders") }),
        h("span", null, "folders below the library folder")),
      h("small", { key: "kh", style: muted }, "The template starts below them. With 1, files in LIBRARY/Anna/old/set go to ",
        "LIBRARY/Anna/ plus the template, so each performer folder keeps its own galleries. 0 starts at the library folder."),
    ]),

    h(Section, { title: "Performers and tags" }, [
      h("div", { key: "n", style: { display: "flex", gap: "16px", flexWrap: "wrap", alignItems: "end" } },
        h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Between names"),
          h("input", { className: INPUT, style: { width: "6rem" }, value: options.separator, disabled: busy, onChange: (e) => set("separator")(e.target.value) })),
        h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Most performers"),
          h("input", { className: INPUT, style: { width: "6rem" }, type: "number", min: 0, value: options.performerLimit, disabled: busy, onChange: number("performerLimit") })),
        h("label", { style: { display: "grid", gap: "4px" } }, h("span", null, "Most tags"),
          h("input", { className: INPUT, style: { width: "6rem" }, type: "number", min: 0, value: options.tagLimit, disabled: busy, onChange: number("tagLimit") }))),
      h("small", { key: "h", style: muted }, "Names are sorted alphabetically; 0 uses all of them."),
    ]),

    h(Section, { title: "How" }, [
      h(Check, { key: "l", label: "Link galleries without a folder to their new folder", hint: "so a scan doesn't make a second gallery there",
        checked: options.linkGalleryFolder, disabled: busy, onChange: set("linkGalleryFolder") }),
      h(Check, { key: "m", label: "Skip galleries missing a value the template needs",
        hint: "e.g. no studio for $studio; tokens inside { } stay optional",
        checked: options.skipMissingTokens, disabled: busy, onChange: set("skipMissingTokens") }),
      h(Check, { key: "r", label: "Delete folders the move leaves empty", hint: "only completely empty ones, never a library folder",
        checked: options.removeEmptyFolders, disabled: busy, onChange: set("removeEmptyFolders") }),
      h(Check, { key: "o", label: "Only move galleries marked organized",
        checked: options.onlyOrganizedGalleries, disabled: busy, onChange: set("onlyOrganizedGalleries") }),
      h(Check, { key: "d", label: "Dry run", hint: "the gallery button and the bulk action only report what they would move",
        checked: options.dryRun, disabled: busy, onChange: set("dryRun") }),
    ]),

    h("div", { style: { display: "flex", gap: "12px", alignItems: "center" } },
      h("button", { type: "button", className: PRIMARY, disabled: busy || !dirty, onClick: save }, "Save"),
      h("span", { role: "status" }, status || (dirty ? "Unsaved changes." : ""))),

    h(Preview, { saveFirst, busy, setBusy }),
    h(Undo, { busy, setBusy }));
}

function GalleryFoldersButton({ gallery }) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = React.useState(false);
  const [dryRun, setDryRun] = React.useState(true);
  React.useEffect(() => {
    call("GET", "/options").then((options) => setDryRun(!!options.dryRun), () => {});
  }, [gallery?.id]);
  if (!gallery?.id) return null;

  const run = async () => {
    setBusy(true);
    try {
      if (!dryRun) {
        // Show where the files go before moving them.
        const preview = await call("POST", "/preview", { ids: [gallery.id], limit: 1 });
        const row = preview.galleries[0];
        if (!row || row.problem || !row.moves) {
          const result = await call("POST", "/move", { entityIds: [gallery.id] });
          window.alert(result.message);
          return;
        }
        const what = row.zip ? "the zip" : `${row.moves} file${row.moves === 1 ? "" : "s"}`;
        if (!window.confirm(`Move ${what} of this gallery to ${row.folder}? File names stay the same.`)) return;
      }
      const result = await call("POST", "/move", { entityIds: [gallery.id] });
      setDryRun(!!result.dryRun);
      window.alert(result.message);
      if (!result.dryRun) queryClient.invalidateQueries();
    } catch (error) {
      window.alert(error.message || "Moving the gallery failed.");
    } finally {
      setBusy(false);
    }
  };

  return h("button", { type: "button", className: HERO_BUTTON, disabled: busy, onClick: run,
    title: "Move this gallery's images into the folder Gallery Folders names for it" },
    busy ? "Moving…" : dryRun ? "Move to folder (dry run)" : "Move to folder");
}

export default {
  components: { GalleryFoldersPage, GalleryFoldersButton },
};
