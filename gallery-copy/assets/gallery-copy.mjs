// Copy Gallery to Images: the button on a gallery's page and the settings page.
// The bulk action on selected galleries calls the /copy endpoint through Cove itself.
import React from "@cove/runtime/react";
import { useQueryClient } from "@cove/runtime/react-query";
import { extensionFetch } from "@cove/runtime/api";

const base = "/api/extensions/io.github.crookedduck.gallery-copy";
const h = React.createElement;

export const FIELDS = [
  ["performers", "Performers", "added; the image keeps its own"],
  ["tags", "Tags", "added; the image keeps its own"],
  ["studio", "Studio"],
  ["date", "Date"],
  ["photographer", "Photographer"],
  ["code", "Code"],
  ["details", "Details"],
];

async function call(method, data, path = "/options") {
  const response = await extensionFetch(base + path, {
    method,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    const message = (await response.text()).trim();
    throw new Error(`Cove answered HTTP ${response.status}${message ? ` (${message.slice(0, 200)})` : ""}`);
  }
  return response.json();
}

function Check({ label, hint, checked, disabled, onChange }) {
  return h("label", { style: { display: "flex", gap: "8px", alignItems: "baseline" } },
    h("input", { type: "checkbox", checked: !!checked, disabled, onChange: (e) => onChange(e.target.checked) }),
    h("span", null, label, hint ? h("small", { style: { opacity: 0.7, marginLeft: "6px" } }, hint) : null));
}

// Cove's primary button look (HERO_PRIMARY_ACTION_BUTTON_CLASS), a little smaller.
const SAVE_BUTTON = "inline-flex h-9 items-center rounded-lg bg-accent px-4 text-sm text-white transition-colors "
  + "hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-60";

function GalleryCopySettings() {
  const [options, setOptions] = React.useState(null);
  const [status, setStatus] = React.useState("");
  const [busy, setBusy] = React.useState(false);

  React.useEffect(() => {
    call("GET").then(setOptions, (error) => setStatus(error.message));
  }, []);

  if (!options) return h("p", { role: "status" }, status || "Loading…");

  const set = (key) => (value) => { setOptions({ ...options, [key]: value }); setStatus(""); };
  const save = async () => {
    setBusy(true);
    setStatus("Saving…");
    try {
      setOptions(await call("PUT", options));
      setStatus("Saved.");
    } catch (error) {
      setStatus(error.message);
    } finally {
      setBusy(false);
    }
  };

  return h("div", { style: { display: "grid", gap: "12px", maxWidth: "40rem" } },
    h("p", null, "On a gallery's page, or with galleries selected in a list, ",
      h("b", null, "Copy to images"),
      " puts the fields below on every image in the gallery. It runs only when you press it. ",
      "Turn on ", h("b", null, "Dry run"), " to see what it would change first."),
    h("fieldset", { style: { display: "grid", gap: "6px", border: "none", padding: 0 } },
      h("legend", { style: { fontWeight: 600, marginBottom: "4px" } }, "Fields to copy"),
      ...FIELDS.map(([key, label, hint]) =>
        h(Check, { key, label, hint, checked: options[key], disabled: busy, onChange: set(key) }))),
    h("fieldset", { style: { display: "grid", gap: "6px", border: "none", padding: 0 } },
      h("legend", { style: { fontWeight: 600, marginBottom: "4px" } }, "How"),
      h(Check, { label: "Replace values the image already has", hint: "studio, date, photographer, code and details; otherwise only empty fields are filled",
        checked: options.overwrite, disabled: busy, onChange: set("overwrite") }),
      h(Check, { label: "Only copy from galleries marked organized", hint: "other galleries are skipped",
        checked: options.onlyOrganizedGalleries, disabled: busy, onChange: set("onlyOrganizedGalleries") }),
      h(Check, { label: "Skip images marked organized", checked: options.skipOrganized, disabled: busy, onChange: set("skipOrganized") }),
      h(Check, { label: "Dry run", hint: "Copy to images only reports what it would change and saves nothing",
        checked: options.dryRun, disabled: busy, onChange: set("dryRun") })),
    h("div", null, h("button", { type: "button", className: SAVE_BUTTON, disabled: busy, onClick: save }, "Save")),
    h("p", { role: "status" }, status));
}

// Matches Cove's secondary hero buttons (HERO_ACTION_BUTTON_CLASS), with room for a label.
const HERO_BUTTON = "inline-flex h-10 items-center gap-1.5 rounded-lg border border-border bg-card px-3 text-sm "
  + "transition-colors hover:border-accent hover:text-foreground disabled:cursor-not-allowed disabled:opacity-60";

export function confirmText(gallery) {
  const count = gallery?.imageCount;
  const images = count == null ? "its images" : count === 1 ? "its 1 image" : `its ${count} images`;
  return `Copy this gallery's details to ${images}? The fields are chosen under Settings → Extensions → Copy Gallery to Images.`;
}

function GalleryCopyButton({ gallery }) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = React.useState(false);
  const [dryRun, setDryRun] = React.useState(false);
  // Re-read on every gallery so a changed setting shows without reloading the page.
  React.useEffect(() => {
    call("GET").then((options) => setDryRun(!!options.dryRun), () => {});
  }, [gallery?.id]);
  if (!gallery?.id) return null;

  const run = async () => {
    // A dry run saves nothing, so it needs no confirmation.
    if (!dryRun && !window.confirm(confirmText(gallery))) return;
    setBusy(true);
    try {
      const result = await call("POST", { entityIds: [gallery.id] }, "/copy");
      setDryRun(!!result.dryRun);
      window.alert(result.message);
      // After the alert: Cove caches reads for a second, so an immediate refetch can return the old values.
      if (!result.dryRun) queryClient.invalidateQueries();
    } catch (error) {
      window.alert(error.message || "Copying to images failed.");
    } finally {
      setBusy(false);
    }
  };

  return h("button", { type: "button", className: HERO_BUTTON, disabled: busy, onClick: run,
    title: "Copy this gallery's performers, tags, studio and other details to its images" },
    busy ? "Copying…" : dryRun ? "Copy to images (dry run)" : "Copy to images");
}

export default {
  components: { GalleryCopySettings, GalleryCopyButton },
};
