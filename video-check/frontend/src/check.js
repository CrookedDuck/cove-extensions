// Pure helpers for the Video Check page, kept apart from React so they can be tested with node --test.

export const FIXES = {
  remux: { label: "Copy into MP4", hint: "Lossless and quick: the picture and sound are kept, only the container changes." },
  audio: { label: "Convert the sound", hint: "The picture is kept; the sound becomes AAC." },
  video: { label: "Re-encode", hint: "The picture is re-encoded to H.264. Takes about as long as the video, or less with a GPU encoder." },
};

export const ENCODERS = [
  ["libx264", "Software (x264)", "Best quality per size. Uses the CPU."],
  ["h264_nvenc", "NVIDIA (NVENC)", "Several times faster on an NVIDIA GPU."],
  ["h264_qsv", "Intel Quick Sync", "Fast on Intel graphics."],
  ["h264_amf", "AMD (AMF)", "Fast on AMD graphics, on Windows."],
  ["h264_videotoolbox", "Apple VideoToolbox", "Fast on a Mac."],
];

export const PRESETS = ["veryfast", "faster", "fast", "medium", "slow", "slower"];

export function plural(count, one, many = `${one}s`) {
  return `${Number(count).toLocaleString("en-US")} ${count === 1 ? one : many}`;
}

export function formatBytes(bytes) {
  if (!bytes) return "0 B";
  const units = ["B", "KB", "MB", "GB", "TB"];
  const exponent = Math.min(units.length - 1, Math.floor(Math.log(bytes) / Math.log(1024)));
  const value = bytes / 1024 ** exponent;
  return `${value >= 100 || exponent === 0 ? Math.round(value) : value.toFixed(1)} ${units[exponent]}`;
}

export function formatDuration(seconds) {
  const s = Math.max(0, Math.round(Number(seconds) || 0));
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), r = s % 60;
  const pad = n => String(n).padStart(2, "0");
  return h ? `${h}:${pad(m)}:${pad(r)}` : `${m}:${pad(r)}`;
}

export function resolution(video) {
  return video.width && video.height ? `${video.width} × ${video.height}` : "no picture";
}

/** The part of the path a person recognises: the last folders and the file name. */
export function shortPath(path, keep = 3) {
  const parts = String(path || "").split(/[\\/]/).filter(Boolean);
  return parts.length > keep ? `…/${parts.slice(-keep).join("/")}` : parts.join("/");
}

/** Videos matching the fix kind ("all" for every one) and a filter on the path, title and codecs. */
export function filterVideos(videos, { fix = "all", text = "" } = {}) {
  const needle = text.trim().toLowerCase();
  return videos.filter(video => (fix === "all" || video.fix === fix) && (!needle
    || [video.path, video.title, video.videoCodec, video.audioCodec, video.format, video.problem]
      .some(value => String(value || "").toLowerCase().includes(needle))));
}

export function countBy(videos, key) {
  const counts = {};
  for (const video of videos) counts[video[key]] = (counts[video[key]] || 0) + 1;
  return counts;
}

/** Ticks or unticks ids in a selection, returning a new Set. */
export function tick(selection, ids, on) {
  const next = new Set(selection);
  for (const id of ids) on ? next.add(id) : next.delete(id);
  return next;
}

/** Keeps only selected ids still on the list after a fresh check. */
export function keepPresent(selection, videos) {
  const present = new Set(videos.map(video => video.id));
  return new Set([...selection].filter(id => present.has(id)));
}

export function totalSize(videos, ids) {
  const set = ids instanceof Set ? ids : new Set(ids);
  return videos.reduce((sum, video) => sum + (set.has(video.id) ? video.size || 0 : 0), 0);
}

/** Runs work over items with a few at a time, reporting each one done. Stops at the first error. */
export async function eachLimited(items, limit, work, onDone) {
  const queue = [...items];
  let done = 0;
  const worker = async () => {
    while (queue.length) {
      const item = queue.shift();
      await work(item);
      done++;
      onDone?.(done);
    }
  };
  await Promise.all(Array.from({ length: Math.min(limit, queue.length) }, worker));
  return done;
}

/** The video ids an action was invoked on: the page's video, or the selection in a list. */
export function actionVideoIds(payload) {
  const ids = payload?.entityIds ?? payload?.selectedIds ?? (payload?.entityId != null ? [payload.entityId] : []);
  return [...new Set(ids.map(Number).filter(id => Number.isInteger(id) && id > 0))];
}
