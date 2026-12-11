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

/**
 * Reads preview pages until `wanted` rows with changes are found or the library ends.
 * `post(path, body)` is the extension API call. Returns rows, totals and the cursor to continue from.
 */
export async function collectPreview(post, kind, cursor, wanted, onProgress, signal) {
  const result = { rows: [], scanned: 0, skippedNoScan: 0, skippedOrganized: 0, unchanged: 0, unknownPerformers: [], nextCursor: cursor };
  let next = cursor;
  do {
    if (signal?.aborted) throw new DOMException("Preview cancelled", "AbortError");
    const page = await post("/preview", { kind, cursor: next, limit: 200 });
    result.rows.push(...page.rows);
    result.scanned += page.scanned;
    result.skippedNoScan += page.skippedNoScan;
    result.skippedOrganized += page.skippedOrganized;
    result.unchanged += page.unchanged;
    result.unknownPerformers = mergeUnknown(result.unknownPerformers, page.unknownPerformers);
    next = page.nextCursor ?? null;
    onProgress?.(result);
  } while (next != null && result.rows.length < wanted);
  result.nextCursor = next;
  return result;
}

/** Applies the selected ids in chunks the server accepts. */
export async function applySelected(post, kind, ids, onProgress) {
  let updated = 0;
  for (let index = 0; index < ids.length; index += 500) {
    const result = await post("/apply", { kind, ids: ids.slice(index, index + 500) });
    updated += result.updated;
    onProgress?.(updated);
  }
  return updated;
}

/** Applies every page of the library, from the start. */
export async function applyAll(post, kind, onProgress, signal) {
  let cursor = 0, updated = 0, scanned = 0;
  while (cursor != null) {
    if (signal?.aborted) throw new DOMException("Cancelled", "AbortError");
    const result = await post("/apply-page", { kind, cursor, limit: 200 });
    updated += result.updated;
    scanned += result.scanned;
    cursor = result.nextCursor ?? null;
    onProgress?.({ updated, scanned });
  }
  return { updated, scanned };
}

/** "anna-maria", "AnnaMaria" or "zoe_unknown" → "Anna Maria", the name a new performer gets from its folder. */
export function performerName(folder) {
  return String(folder ?? "").replace(/(\p{Ll})(\p{Lu})/gu, "$1 $2").split(/[-_.\s]+/).filter(Boolean)
    .map(word => word.charAt(0).toLocaleUpperCase() + word.slice(1)).join(" ");
}
