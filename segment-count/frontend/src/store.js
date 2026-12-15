// The cards on a page mount together, so their requests are gathered for a moment and sent as one.
export const BATCH_DELAY_MS = 25;
export const MAX_IDS_PER_REQUEST = 500;
// Counts are kept this long, so going back to a page shows them at once and a new segment shows up soon.
export const CACHE_MS = 60_000;

const FACES_KEY = "segment-count.faces";

export function readFacesSetting(storage = globalThis.localStorage) {
  try {
    return storage?.getItem(FACES_KEY) === "1";
  } catch {
    return false;
  }
}

export function writeFacesSetting(on, storage = globalThis.localStorage) {
  try {
    storage?.setItem(FACES_KEY, on ? "1" : "0");
  } catch {
    // Private windows can refuse storage; the setting then lasts for this page only.
  }
}

/**
 * Keeps each video's segment summary ({ id, count, segments }) and asks the server for the missing ones in
 * batches. `fetchVideos(ids, faces)` resolves to the server's `videos` array.
 */
export function createSegmentStore(fetchVideos, {
  delay = BATCH_DELAY_MS,
  cacheMs = CACHE_MS,
  now = () => Date.now(),
  faces = () => readFacesSetting(),
} = {}) {
  const entries = new Map(); // id -> { value, at, pending }
  const listeners = new Map(); // id -> Set<fn>
  let queued = new Set();
  let timer = null;

  function notify(id) {
    for (const listener of listeners.get(id) ?? []) listener();
  }

  async function flush() {
    timer = null;
    const ids = [...queued];
    queued = new Set();
    const includeFaces = faces();
    for (let i = 0; i < ids.length; i += MAX_IDS_PER_REQUEST) {
      const chunk = ids.slice(i, i + MAX_IDS_PER_REQUEST);
      let videos = [];
      let failed = false;
      try {
        videos = await fetchVideos(chunk, includeFaces);
      } catch {
        failed = true;
      }
      const byId = new Map((videos ?? []).map((video) => [video.id, video]));
      const at = now();
      for (const id of chunk) {
        const value = byId.get(id) ?? (failed ? null : { id, count: 0, segments: [] });
        // A failed request is kept briefly as "nothing to show" so a broken server isn't asked by every card.
        entries.set(id, { value, at: failed ? at - cacheMs + 5_000 : at, pending: false });
        notify(id);
      }
    }
  }

  function request(id) {
    const entry = entries.get(id);
    if (entry && (entry.pending || now() - entry.at < cacheMs)) return;
    entries.set(id, { value: entry?.value ?? null, at: entry?.at ?? 0, pending: true });
    queued.add(id);
    if (!timer) timer = setTimeout(flush, delay);
  }

  return {
    /** The last known summary of the video, or null while none has arrived. Asks for it when it is stale. */
    get(id) {
      request(id);
      return entries.get(id)?.value ?? null;
    },
    subscribe(id, listener) {
      if (!listeners.has(id)) listeners.set(id, new Set());
      listeners.get(id).add(listener);
      return () => {
        const set = listeners.get(id);
        set?.delete(listener);
        if (set && !set.size) listeners.delete(id);
      };
    },
    /** Forgets every summary, so the cards on screen ask again (after the settings change). */
    clear() {
      const ids = [...entries.keys()];
      entries.clear();
      for (const id of ids) notify(id);
    },
    flush,
  };
}

/** `83.4` → `1:23`, `3725` → `1:02:05`. */
export function formatTime(seconds) {
  const total = Math.max(0, Math.floor(Number(seconds) || 0));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = String(total % 60).padStart(2, "0");
  return h ? `${h}:${String(m).padStart(2, "0")}:${s}` : `${m}:${s}`;
}

/** The video page, playing from the segment's start. */
export function segmentHref(videoId, startSec) {
  const t = Math.max(0, Math.round(Number(startSec) * 1000) / 1000);
  return `/video/${videoId}?t=${t}`;
}
