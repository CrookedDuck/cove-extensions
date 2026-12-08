export const shortDuration = 1;
const updateFields = [
  "startSec", "tagId", "kind", "refId", "payload", "sourceKey",
  "sourceRunId", "confidence", "title", "colorHint",
];

export function previewVideo(video, segments) {
  const { id, title, primaryFileId } = video;
  const file = [...(video.files ?? [])].sort((a, b) =>
    Number(b.id === primaryFileId) - Number(a.id === primaryFileId) ||
    b.width * b.height - a.width * a.height)[0];
  const duration = file?.duration;
  const preview = { id, title: title || `Video ${id}`, duration, segments, invalid: [], repairs: [] };
  if (!Number.isFinite(duration) || duration <= 0) return { ...preview, missingDuration: true };

  preview.invalid = segments.filter(segment => {
    const { startSec, endSec } = segment;
    return startSec < 0 || startSec > duration ||
      (endSec != null && (endSec < 0 || endSec > duration));
  });
  if (preview.invalid.length) return preview;

  const starts = [...new Set(segments.map(segment => segment.startSec))].sort((a, b) => a - b);
  const nextByStart = new Map(starts.map((start, index) => [start, starts[index + 1] ?? Infinity]));
  for (const segment of segments) {
    const { startSec } = segment;
    const previousEnd = segment.endSec ?? startSec;
    if (previousEnd < startSec || previousEnd - startSec >= shortDuration) continue;
    const endSec = Math.min(startSec + 60, nextByStart.get(startSec), duration);
    if (endSec - previousEnd > 1e-6) preview.repairs.push({ segment, endSec });
  }
  return preview;
}

export async function collectVideoIds(api) {
  const ids = new Set();
  for (let page = 1; ; page++) {
    const result = await api(`/api/segments?perPage=250&sort=created_at&direction=asc&page=${page}`);
    for (const segment of result.items) ids.add(segment.hostId);
    if (!result.items.length || page * result.perPage >= result.totalCount) return [...ids];
  }
}

export async function loadPreview(api, id) {
  const path = `/api/videos/${id}`;
  const [video, segments] = await Promise.all([api(path), api(`${path}/segments`)]);
  return previewVideo(video, segments);
}

function snapshot(segments) {
  return JSON.stringify([...segments].sort((a, b) => a.id - b.id)
    .map(({ id, startSec, endSec, updatedAt }) => [id, startSec, endSec, updatedAt]));
}

export async function applyCleanup(api, previews, action, report) {
  if (action !== "delete" && action !== "repair") throw new Error("Choose a cleanup action.");
  for (const preview of previews) {
    const current = await loadPreview(api, preview.id);
    if (current.duration !== preview.duration || current.missingDuration ||
        snapshot(current.segments) !== snapshot(preview.segments))
      throw new Error(`${preview.title} changed. Preview it again before applying changes.`);

    const base = `/api/videos/${preview.id}/segments`;
    if (action === "delete") {
      if (!current.invalid.length) throw new Error(`${preview.title} has no out-of-bounds segments.`);
      const invalid = new Set(current.invalid.map(segment => segment.id));
      // Leave the evidence for the cleanup until last so a failed deletion can be retried.
      const order = [...current.segments].sort((a, b) => Number(invalid.has(a.id)) - Number(invalid.has(b.id)));
      for (const segment of order) {
        await api(`${base}/${segment.id}`, "DELETE");
        report();
      }
    } else {
      for (const { segment, endSec } of current.repairs) {
        const body = Object.fromEntries(updateFields.map(key => [key, segment[key]]));
        await api(`${base}/${segment.id}`, "PUT", { ...body, endSec });
        report();
      }
    }
  }
}
