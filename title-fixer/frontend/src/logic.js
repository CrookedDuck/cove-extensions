// Pure helpers for Title Fixer: the list query, the queue and the labels.
export const EXTENSION_ID = "io.github.crookedduck.title-fixer";
export const FILTER_ID = "filename-title";

export const KINDS = [
  ["needs", "Any problem"],
  ["random", "Random characters"],
  ["untidy", "Untidy file name"],
  ["any", "Same as file name"],
];

export const SOURCES = {
  inside: "Stored in the video file",
  file: "File name, tidied",
  url: "Web address",
  folder: "Folder",
  people: "Performers",
};

/** Cove keeps modifiers as INCLUDES_ALL in the address and takes them as includesAll in requests. */
export function toRequest(value) {
  if (Array.isArray(value)) return value.map(toRequest);
  if (!value || typeof value !== "object") return value;
  return Object.fromEntries(Object.entries(value).map(([key, entry]) => [
    key,
    key === "modifier" && typeof entry === "string" && /^[A-Z_]+$/.test(entry)
      ? entry.toLowerCase().replace(/_([a-z])/g, (_, letter) => letter.toUpperCase())
      : toRequest(entry),
  ]));
}

/** The Videos page's own filters from its address, as the list request takes them. */
export function readListFilters(search) {
  let filters = {};
  try {
    const parsed = JSON.parse(new URLSearchParams(search).get("filters") || "{}");
    if (parsed && typeof parsed === "object" && !Array.isArray(parsed)) filters = parsed;
  } catch { /* no filters */ }
  const { _filterExpression: filterExpression, includeCompilationGroups: _compilations, ...objectFilter } = toRequest(filters);
  return { objectFilter, filterExpression };
}

function isOurs(criterion) {
  return criterion?.extensionId === EXTENSION_ID && criterion?.filterId === FILTER_ID;
}

/** Which videos the list's own title filter asks for, or null when it has none (or an "is not" one). */
export function kindInList(objectFilter) {
  const ours = (objectFilter?.extensionCriteria ?? []).find(isOurs);
  return ours && ours.modifier === "equals" && KINDS.some(([key]) => key === ours.value) ? ours.value : null;
}

/** The request for the ids to work through: what the list shows, narrowed to the kind of title to fix. */
export function queueQuery({ search = "", filter = {}, kind }) {
  const { objectFilter, filterExpression } = readListFilters(search);
  const visual = new URLSearchParams(search).get("searchMode") === "visual";
  const { q, sort, direction, sorts, seed } = filter;
  const others = (objectFilter.extensionCriteria ?? []).filter((c) => !isOurs(c) || c.modifier !== "equals");
  return {
    findFilter: { ...(q && !visual ? { q } : {}), sort, direction, sorts, seed, page: 1, perPage: 40 },
    objectFilter: {
      ...objectFilter,
      extensionCriteria: [...others, { extensionId: EXTENSION_ID, filterId: FILTER_ID, modifier: "equals", value: kind }],
    },
    ...(filterExpression ? { filterExpression } : {}),
  };
}

/** The next video that isn't saved yet, after `index`, then from the start; -1 when all are done. */
export function nextOpen(ids, saved, index) {
  for (let step = 1; step <= ids.length; step++) {
    const i = (index + step) % ids.length;
    if (!saved[ids[i]]) return i;
  }
  return -1;
}

/** Puts `text` into `value` at the selection, with single spaces around it. */
export function insertAt(value, text, start, end) {
  const before = value.slice(0, start ?? value.length).replace(/\s+$/, "");
  const after = value.slice(end ?? value.length).replace(/^\s+/, "");
  const head = before ? `${before} ${text}` : text;
  return { value: after ? `${head} ${after}` : head, caret: head.length };
}

export function plural(n, one, many = one + "s") {
  return `${n.toLocaleString()} ${n === 1 ? one : many}`;
}

export function describe(video) {
  const parts = [];
  if (video.duration > 0) {
    const s = Math.round(video.duration);
    const mm = String(Math.floor(s / 60) % 60);
    parts.push(s >= 3600 ? `${Math.floor(s / 3600)}:${mm.padStart(2, "0")}:${String(s % 60).padStart(2, "0")}` : `${mm}:${String(s % 60).padStart(2, "0")}`);
  }
  if (video.width > 0 && video.height > 0) parts.push(`${Math.min(video.width, video.height)}p`);
  return parts.join(" · ");
}
