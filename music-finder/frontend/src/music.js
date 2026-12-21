export function formatTime(seconds) {
  const safe = Math.max(0, Math.floor(seconds || 0));
  const hours = Math.floor(safe / 3600);
  const minutes = Math.floor(safe / 60) % 60;
  const rest = String(safe % 60).padStart(2, "0");
  return hours ? `${hours}:${String(minutes).padStart(2, "0")}:${rest}` : `${minutes}:${rest}`;
}

export const trackId = song => song.artist ? `${song.artist} - ${song.title}` : song.title;
export const plural = (n, word) => `${n.toLocaleString("en-US")} ${word}${n === 1 ? "" : "s"}`;

/** Where each video's player is, in seconds of the whole video. */
export function createClock() {
  const times = new Map();
  return {
    set: (id, time) => { if (Number.isFinite(time)) times.set(String(id), time); },
    get: id => times.get(String(id)),
    clear: id => times.delete(String(id)),
  };
}

export function pickedIds(payload) {
  const ids = payload?.entityIds ?? payload?.selectedIds ?? [];
  return [...new Set(ids.map(Number).filter(id => Number.isSafeInteger(id) && id > 0))];
}

/** Listens at each position in turn. Stops when told to; what was heard until then still counts. */
export async function listenThrough(positions, listen, onHeard, stopped) {
  const heard = [];
  for (const at of positions) {
    if (stopped()) break;
    heard.push(await listen(at));
    onHeard([...heard]);
  }
  return heard;
}
