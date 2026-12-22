// Tag Thumbnails: the parts of the page that need no browser, so they can be tested with node --test.

export const FRAME_BASE = "/api/extensions/io.github.crookedduck.tag-thumbnails/frame";

export const RANKS = [
  ["best", "Best overall", "Rating first, then likes, plays and watch time"],
  ["rating", "Best rated", "Your rating; unrated videos come after rated ones"],
  ["plays", "Most played", "How often you played it"],
  ["likes", "Most liked", "Your likes (O count)"],
  ["watched", "Most watched", "Total time you watched it"],
  ["recent", "Recently played", "The video you played last"],
  ["newest", "Newest", "The video or image added last"],
  ["random", "Random", "A different pick every time you shuffle"],
];

export const PICTURES = [
  ["frame", "Frame of the tag, else the cover"],
  ["cover", "Cover"],
  ["frame-only", "Only frames of the tag"],
];

export const RESOLUTIONS = [
  [0, "Any resolution"],
  [360, "360p or more"],
  [480, "480p or more"],
  [720, "720p or more"],
  [1080, "1080p or more"],
  [1440, "1440p or more"],
  [2160, "4K (2160p) or more"],
];

export const DEFAULT_SETTINGS = {
  rank: "best",
  picture: "frame",
  images: true,
  children: true,
  which: "missing",
  distinct: true,
  minResolution: 0,
};

export function normalizeSettings(raw) {
  const s = { ...DEFAULT_SETTINGS, ...(raw && typeof raw === "object" ? raw : {}) };
  if (!RANKS.some(([k]) => k === s.rank)) s.rank = DEFAULT_SETTINGS.rank;
  if (!PICTURES.some(([k]) => k === s.picture)) s.picture = DEFAULT_SETTINGS.picture;
  if (s.which !== "scraped") s.which = "missing";
  for (const key of ["images", "children", "distinct"]) s[key] = s[key] !== false;
  s.minResolution = Number(s.minResolution);
  if (!RESOLUTIONS.some(([k]) => k === s.minResolution)) s.minResolution = 0;
  return s;
}

export function candidateKey(c) {
  return `${c.kind}:${c.id}`;
}

/** The video or image a candidate shows, so two tags don't get the same video when that can be avoided. */
export function sourceKey(c) {
  return c.kind === "image" ? `image:${c.id}` : `video:${c.videoId}`;
}

/** The preview's big picture: for a segment, the frame from the video file, since Cove's own segment picture can be a
 * small sprite tile until Generate makes segment covers. */
export function previewUrl(c, max = 480) {
  return c.kind === "segment" ? `${FRAME_BASE}/${c.id}?max=${max}` : candidateUrl(c, max);
}

export function candidateUrl(c, max = 360) {
  const q = max ? `?max=${max}` : "";
  if (c.kind === "segment") return `/api/segments/${c.id}/image${q}`;
  if (c.kind === "image") return `/api/stream/image/${c.id}/thumbnail${q}`;
  return `/api/videos/${c.id}/image${q}`;
}

/**
 * Picks one candidate per tag. A choice made by hand wins. Otherwise each tag takes its best candidate, and with
 * distinct on, the best one whose video or image no other tag has taken yet; tags with the fewest candidates choose
 * first, so a tag with one video still gets it. A tag with only taken candidates falls back to its best one.
 */
export function assign(tags, { distinct = true, chosen = {}, skipped = {} } = {}) {
  const picks = {};
  const used = new Set();
  for (const tag of tags) {
    if (skipped[tag.id]) continue;
    const manual = chosen[tag.id] && tag.candidates.find((c) => candidateKey(c) === chosen[tag.id]);
    if (manual) {
      picks[tag.id] = manual;
      used.add(sourceKey(manual));
    }
  }
  const rest = tags
    .filter((t) => !skipped[t.id] && !picks[t.id] && t.candidates.length > 0)
    .sort((a, b) => a.candidates.length - b.candidates.length || a.id - b.id);
  for (const tag of rest) {
    const pick = (distinct && tag.candidates.find((c) => !used.has(sourceKey(c)))) || tag.candidates[0];
    picks[tag.id] = pick;
    used.add(sourceKey(pick));
  }
  return picks;
}

/** Marks every tag in the list as skipped (true) or selected (false), keeping the other tags as they are. */
export function setAll(skipped, tags, value) {
  const next = { ...skipped };
  for (const t of tags) next[t.id] = value;
  return next;
}

/** What Cove is asked to do for one pick. Segment frames are uploaded; covers and images are set by source. */
export function applyRequest(tagId, c) {
  if (c.kind === "segment") {
    // The full-resolution frame from the video file first; Cove's own segment picture if that can't be made.
    return { kind: "upload", from: `${FRAME_BASE}/${c.id}`, fallback: candidateUrl(c, 0), to: `/api/tags/${tagId}/image` };
  }
  return {
    kind: "source",
    to: `/api/tags/${tagId}/image/source`,
    body: c.kind === "image" ? { imageId: c.id } : { videoId: c.id },
  };
}

/** The items of a run that Undo can take back: those it set whose picture is still the one it set. */
export function undoable(run, current) {
  return (run?.items ?? []).filter((i) => i.blobId && !i.undone && current[String(i.tagId)] === i.blobId);
}

export function describe(c) {
  const bits = [];
  if (c.resolution > 0) bits.push(resolutionLabel(c.resolution));
  if (c.rating != null) bits.push(`${Math.round(c.rating / 20 * 10) / 10}★`);
  if (c.plays) bits.push(`${c.plays} ${c.plays === 1 ? "play" : "plays"}`);
  if (c.likes) bits.push(`${c.likes} ${c.likes === 1 ? "like" : "likes"}`);
  if (c.watched >= 60) bits.push(`${formatDuration(c.watched)} watched`);
  return bits.join(" · ");
}

/** 1080 → "1080p", 2160 → "4K". */
export function resolutionLabel(shortSide) {
  if (shortSide >= 4320) return "8K";
  if (shortSide >= 2160) return "4K";
  return `${shortSide}p`;
}

export function formatDuration(seconds) {
  const s = Math.max(0, Math.round(seconds));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  if (h) return `${h}h ${m}m`;
  if (m) return `${m}m`;
  return `${s}s`;
}

export function formatAt(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  const h = Math.floor(s / 3600);
  const m = Math.floor((s % 3600) / 60);
  const sec = String(s % 60).padStart(2, "0");
  return h ? `${h}:${String(m).padStart(2, "0")}:${sec}` : `${m}:${sec}`;
}

export function kindLabel(c) {
  if (c.kind === "segment") return `Frame at ${formatAt(c.at ?? 0)}`;
  if (c.kind === "image") return "Image";
  return "Cover";
}

export function plural(n, one, many = one + "s") {
  return `${n.toLocaleString()} ${n === 1 ? one : many}`;
}

/** Runs fn over items, a few at a time, calling onProgress after each. Stops early when shouldStop() turns true. */
export async function runPool(items, limit, fn, { onProgress, shouldStop } = {}) {
  const results = new Array(items.length);
  let next = 0;
  let done = 0;
  async function worker() {
    while (next < items.length) {
      if (shouldStop?.()) return;
      const index = next++;
      try {
        results[index] = { ok: true, value: await fn(items[index], index) };
      } catch (error) {
        results[index] = { ok: false, error };
      }
      done++;
      onProgress?.(done, items.length);
    }
  }
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, worker));
  return results;
}
