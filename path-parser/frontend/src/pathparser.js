// Browser-side helpers for the Path Parser settings page. Kept free of React so they can be tested.

export const fieldLabels = { title: "Title", date: "Date", studio: "Studio", performer: "Performer" };

/** "a, b ,, c" → ["a", "b", "c"] */
export function splitList(text) {
  return String(text ?? "").split(/[,\n]/).map(part => part.trim()).filter(Boolean);
}

/** The part of a path from the performers folder on, which is what the rules read. */
export function shortPath(path, roots) {
  const normalized = String(path ?? "").replace(/\\/g, "/");
  const parts = normalized.split("/");
  const wanted = (roots ?? []).map(root => root.toLowerCase());
  for (let index = parts.length - 2; index >= 0; index--)
    if (wanted.includes(parts[index].toLowerCase())) return parts.slice(index).join("/");
  return normalized;
}

/** One line per change, e.g. 'Title: "IMG_1" → "Beach Day"' or 'Performer: + Anna'. */
export function describeChange(change) {
  const label = fieldLabels[change.field] ?? change.field;
  if (change.field === "performer") return `${label}: + ${change.to}`;
  const from = change.from == null || change.from === "" ? "empty" : `"${change.from}"`;
  return `${label}: ${from} → "${change.to}"`;
}

/** Adds one preview page's unknown performer folders to the running totals. */
export function mergeUnknown(totals, page) {
  const next = new Map(totals.map(entry => [entry.name.toLowerCase(), { ...entry }]));
  for (const entry of page ?? []) {
    const key = entry.name.toLowerCase();
    const existing = next.get(key);
    if (existing) existing.count += entry.count;
    else next.set(key, { ...entry });
  }
  return [...next.values()].sort((a, b) => a.name.localeCompare(b.name));
}

export const plural = (n, word, many) => `${n.toLocaleString("en-US")} ${n === 1 ? word : many || word + "s"}`;

/** The preview's tabs, in order. "all" always shows; the rest only when they hold something. */
export const TABS = [
  ["all", "All"],
  ["change", "Will change"],
  ["unknown", "Unknown performer folder"],
  ["skipped", "Skipped"],
  ["unchanged", "Nothing to do"],
];

/** Which tabs a preview row belongs to. A row that changes can still sit in an unknown performer folder. */
export function classify(row) {
  return {
    change: row.status === "change",
    unknown: !!row.unknownPerformer,
    skipped: row.status === "noscan" || row.status === "organized",
    unchanged: row.status === "unchanged",
  };
}

/** Counts per tab, and how many items change each field. */
export function totals(rows) {
  const t = { all: rows.length, change: 0, unknown: 0, skipped: 0, unchanged: 0, noscan: 0, organized: 0, fields: {} };
  for (const row of rows) {
    const c = classify(row);
    for (const key of ["change", "unknown", "skipped", "unchanged"]) if (c[key]) t[key]++;
    if (row.status === "noscan") t.noscan++;
    if (row.status === "organized") t.organized++;
    for (const field of new Set((row.changes ?? []).map(change => change.field))) t.fields[field] = (t.fields[field] ?? 0) + 1;
  }
  return t;
}

/** The rows in a tab whose path, title or new values contain the filter text (case ignored). */
export function filterRows(rows, tab, search) {
  const needle = String(search ?? "").trim().toLowerCase();
  return rows.filter(row => (tab === "all" || classify(row)[tab])
    && (!needle || [row.path, row.title, String(row.id), ...(row.changes ?? []).map(change => change.to)]
      .some(value => value && value.toLowerCase().includes(needle))));
}

/** "titles on 3, performers added on 2" for the preview's summary line. */
export function fieldSummary(fields) {
  return Object.keys(fieldLabels).filter(field => fields[field])
    .map(field => `${field === "performer" ? "performers added" : fieldLabels[field].toLowerCase() + "s"} on ${fields[field].toLocaleString("en-US")}`)
    .join(", ");
}

/** The rows still ticked: those whose id is not in `excluded` (a Set of unticked ids). */
export function chosen(rows, excluded) {
  return rows.filter(row => !excluded.has(row.id));
}

/**
 * Reads every preview page from the start. `post(path, body)` is the extension API call.
 * `onPage({ rows, total, done, unknownPerformers })` runs after each page. When `isLive()` turns
 * false (a newer preview started, or Stop was pressed) it stops and returns null.
 */
export async function previewAll(post, kind, onPage, isLive = () => true) {
  let rows = [], total = null, unknown = [], cursor = 0;
  do {
    const page = await post("/preview", { kind, cursor, limit: 200 });
    if (!isLive()) return null;
    if (page.total != null) total = page.total;
    rows = rows.concat(page.items);
    unknown = mergeUnknown(unknown, page.unknownPerformers);
    cursor = page.nextCursor ?? null;
    onPage?.({ rows, total, done: cursor == null, unknownPerformers: unknown });
  } while (cursor != null);
  return rows;
}

/** Applies the given ids in chunks the server accepts. `onProgress(updated, sent)` runs before and after each chunk. */
export async function applySelected(post, kind, ids, onProgress) {
  let updated = 0;
  for (let index = 0; index < ids.length; index += 500) {
    onProgress?.(updated, index);
    const result = await post("/apply", { kind, ids: ids.slice(index, index + 500) });
    updated += result.updated;
  }
  onProgress?.(updated, ids.length);
  return updated;
}

/** "anna-maria", "AnnaMaria" or "zoe_unknown" → "Anna Maria", the name a new performer gets from its folder. */
export function performerName(folder) {
  return String(folder ?? "").replace(/(\p{Ll})(\p{Lu})/gu, "$1 $2").split(/[-_.\s]+/).filter(Boolean)
    .map(word => word.charAt(0).toLocaleUpperCase() + word.slice(1)).join(" ");
}
