// The cards on a page mount together, so their requests are gathered for a moment and sent as one.
export const BATCH_DELAY_MS = 25;
export const MAX_IDS_PER_REQUEST = 500;
// Kept this long, so going back to a page shows the cases at once and a new back cover shows up soon.
export const CACHE_MS = 60_000;

const SETTINGS_KEY = "dvd-shelf.settings";

/** The case each style draws: its colour comes from CSS, its shape from `ratio` (width / height of the case). */
export const CASE_STYLES = [
  { value: "dvd", label: "DVD", hint: "Black case, 135 × 190 mm", ratio: 135 / 190 },
  { value: "bluray", label: "Blu-ray", hint: "Blue case with a band on top, 128 × 160 mm", ratio: 128 / 160 },
  { value: "clear", label: "Clear", hint: "See-through case, 135 × 190 mm", ratio: 135 / 190 },
  { value: "accent", label: "Theme colour", hint: "A case in Cove's accent colour, 135 × 190 mm", ratio: 135 / 190 },
];

export const DEFAULT_SETTINGS = Object.freeze({
  enabled: true,
  caseStyle: "dvd",
  flip: true,
  runtime: true,
  compact: true,
});

export function normalizeSettings(raw) {
  const value = raw && typeof raw === "object" ? raw : {};
  const caseStyle = CASE_STYLES.some((style) => style.value === value.caseStyle)
    ? value.caseStyle
    : DEFAULT_SETTINGS.caseStyle;
  const flag = (key) => (typeof value[key] === "boolean" ? value[key] : DEFAULT_SETTINGS[key]);
  return {
    enabled: flag("enabled"),
    caseStyle,
    flip: flag("flip"),
    runtime: flag("runtime"),
    compact: flag("compact"),
  };
}

export function caseRatio(caseStyle) {
  return (CASE_STYLES.find((style) => style.value === caseStyle) ?? CASE_STYLES[0]).ratio;
}

/** The settings saved in this browser, with a subscription so every card follows a change at once. */
export function createSettingsStore(storage = globalThis.localStorage) {
  const listeners = new Set();
  let current = read();

  function read() {
    try {
      const raw = storage?.getItem(SETTINGS_KEY);
      return normalizeSettings(raw ? JSON.parse(raw) : null);
    } catch {
      return normalizeSettings(null);
    }
  }

  return {
    get: () => current,
    set(patch) {
      current = normalizeSettings({ ...current, ...patch });
      try {
        storage?.setItem(SETTINGS_KEY, JSON.stringify(current));
      } catch {
        // Private windows can refuse storage; the setting then lasts for this page only.
      }
      for (const listener of listeners) listener();
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}

/**
 * Keeps each group's case details ({ id, back, duration }) and asks the server for the missing ones in
 * batches. `fetchGroups(ids)` resolves to the server's `groups` array.
 */
export function createCaseStore(fetchGroups, { delay = BATCH_DELAY_MS, cacheMs = CACHE_MS, now = () => Date.now() } = {}) {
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
    for (let i = 0; i < ids.length; i += MAX_IDS_PER_REQUEST) {
      const chunk = ids.slice(i, i + MAX_IDS_PER_REQUEST);
      let groups = [];
      let failed = false;
      try {
        groups = await fetchGroups(chunk);
      } catch {
        failed = true;
      }
      const byId = new Map((groups ?? []).map((group) => [group.id, group]));
      const at = now();
      for (const id of chunk) {
        const value = byId.get(id) ?? { id, back: false, duration: null };
        // A failed request is kept briefly as "plain case" so a broken server isn't asked by every card.
        entries.set(id, { value, at: failed ? at - cacheMs + 5_000 : at, pending: false });
        notify(id);
      }
    }
  }

  function request(id) {
    if (!(id > 0)) return;
    const entry = entries.get(id);
    if (entry && (entry.pending || now() - entry.at < cacheMs)) return;
    entries.set(id, { value: entry?.value ?? null, at: entry?.at ?? 0, pending: true });
    queued.add(id);
    if (!timer) timer = setTimeout(flush, delay);
  }

  return {
    /** The last known details of the group, or null while none have arrived. Asks for them when stale. */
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
    flush,
  };
}

/** `6720` → `1h 52m`, `2700` → `45m`, nothing for no running time. */
export function formatRuntime(seconds) {
  const total = Math.round((Number(seconds) || 0) / 60);
  if (total <= 0) return "";
  const h = Math.floor(total / 60);
  const m = total % 60;
  if (!h) return `${m}m`;
  return m ? `${h}h ${m}m` : `${h}h`;
}

/**
 * The back cover's address, made from the front cover's so it keeps the size, cache version and share
 * token Cove put on it: `/api/groups/5/image/front?max=…` → `/api/groups/5/image/back?max=…`.
 */
export function backCoverUrl(frontUrl, groupId) {
  if (typeof frontUrl === "string" && /\/api\/groups\/\d+\/image\/front(?=[?#]|$)/.test(frontUrl)) {
    return frontUrl.replace(/\/image\/front(?=[?#]|$)/, "/image/back");
  }
  return groupId > 0 ? `/api/groups/${groupId}/image/back` : null;
}
