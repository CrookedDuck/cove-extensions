// Browser-side helpers for the Image Duplicates settings page. Kept free of React so they can be tested.

export const plural = (n, word, many) => `${n.toLocaleString("en-US")} ${n === 1 ? word : many || word + "s"}`;

/** "1.4 MB", "820 KB", "12 bytes". */
export function formatBytes(bytes) {
  const n = Number(bytes) || 0;
  if (n < 1024) return plural(n, "byte");
  const units = ["KB", "MB", "GB", "TB"];
  let value = n / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${value >= 100 ? Math.round(value) : value.toFixed(1).replace(/\.0$/, "")} ${units[unit]}`;
}

/** The distance presets, as in Cove's video Duplicate Finder. */
export const PRESETS = [
  [0, "Exact", "Same hash: the same picture, perhaps resized or saved again"],
  [4, "Very close", "Recompressed, resized or slightly cropped copies"],
  [8, "Close", "Also edited copies, such as watermarks or colour changes. Check these"],
  [12, "Loose", "Also similar shots from the same set. Expect pictures that aren't copies"],
];

/** The image each group keeps: the one picked on the page, else the one the rules picked. */
export const keeperOf = (group, picks) => picks.get(groupKey(group)) ?? group.keeper;

/** A group's identity on the page: its images, which stay the same while the page shows it. */
export const groupKey = group => group.images.map(image => image.id).join("-");

/** What resolving each ticked group sends: the image to keep and the ones to remove. */
export function choices(groups, picks, excluded) {
  return groups
    .filter(group => !excluded.has(groupKey(group)))
    .map(group => {
      const keep = keeperOf(group, picks);
      return { keep, remove: group.images.map(image => image.id).filter(id => id !== keep) };
    })
    .filter(choice => choice.remove.length > 0);
}

/** The bytes removing every image but the kept one frees. */
export function freed(group, keep) {
  return group.images.filter(image => image.id !== keep).reduce((sum, image) => sum + (image.size || 0), 0);
}

/** Which images in a group hold the best value of each column, so the page can mark them. */
export function bests(group) {
  const pixels = image => (image.width || 0) * (image.height || 0);
  const metadata = image => (image.tags || 0) + (image.performers || 0) + (image.galleries || 0);
  const top = value => {
    const max = Math.max(...group.images.map(value));
    const holders = group.images.filter(image => value(image) === max);
    // A value every copy shares marks nothing.
    return max > 0 && holders.length < group.images.length ? new Set(holders.map(image => image.id)) : new Set();
  };
  return { pixels: top(pixels), size: top(image => image.size || 0), metadata: top(metadata) };
}

/** Groups whose path or title holds every word of the filter. */
export function filterGroups(groups, text) {
  const words = String(text ?? "").toLowerCase().split(/\s+/).filter(Boolean);
  if (!words.length) return groups;
  return groups.filter(group => {
    const haystack = group.images.map(image => `${image.path ?? ""} ${image.title ?? ""}`).join(" ").toLowerCase();
    return words.every(word => haystack.includes(word));
  });
}

/** The file name and the folder above it, which is usually enough to tell copies apart. */
export function shortPath(path) {
  const parts = String(path ?? "").replace(/\\/g, "/").split("/").filter(Boolean);
  return parts.slice(-3).join("/");
}

/** Splits a list into pieces of at most `size`. */
export function chunk(list, size) {
  const result = [];
  for (let index = 0; index < list.length; index += size) result.push(list.slice(index, index + size));
  return result;
}

/**
 * Resolves the chosen groups a batch at a time: the extension merges each copy into the kept image, then Cove
 * deletes the copies, with their files unless they were moved onto the kept image.
 */
export async function resolve(post, removeImages, list, attachFiles, onProgress) {
  let done = 0;
  let removed = 0;
  const problems = [];
  for (const batch of chunk(list, 100)) {
    const result = await post("/merge", { groups: batch, attachFiles });
    problems.push(...(result.problems ?? []));
    if (result.remove?.length) {
      await removeImages(result.remove, !attachFiles);
      removed += result.remove.length;
    }
    done += batch.length;
    onProgress?.(done, list.length);
  }
  return { removed, problems };
}
