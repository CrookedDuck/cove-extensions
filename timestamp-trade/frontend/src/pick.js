// What is ticked in the browser. Kept apart from the page so it can be tested.

/** The times and lengths of videos: 1:05 or 1:02:03. */
export function clock(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  const rest = String(s % 60).padStart(2, "0");
  const minutes = Math.floor(s / 60);
  return minutes < 60 ? `${minutes}:${rest}` : `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, "0")}:${rest}`;
}

const notes = {
  have: "already there",
  noTag: "tag not in Cove",
  excluded: "left out by your words",
  repeat: "same tag just before",
  noTime: "no time",
  late: "after the end",
};

export function markerNote(marker, replace) {
  if (marker.state === "have" && replace) return "";
  return notes[marker.state] ?? (marker.newTag ? "new tag" : "");
}

/** Whether a marker can be ticked: not without a proper time, and not when it is there already, unless that one is deleted. */
export const canPick = (marker, replace) => !["noTime", "late"].includes(marker.state) && (replace || marker.state !== "have");

const suggested = (marker, replace) => marker.state === "new" || (replace && marker.state === "have" && marker.good);

const indexes = (items, test) => items.flatMap((item, i) => test(item) ? [i] : []);

/** What is ticked at first: the new markers, and the rest as the settings say. */
export const firstPicks = (preview) => ({
  replace: false,
  markers: indexes(preview.markers, m => suggested(m, false)),
  urls: indexes(preview.urls, u => u.wanted && !u.have),
  groups: indexes(preview.groups, g => g.wanted && !g.have),
  galleries: indexes(preview.galleries, g => g.wanted && !g.have),
  pictures: !!preview.pictures && preview.pictures.wanted && preview.pictures.hasFolder && preview.pictures.count > 0,
});

/** Replacing deletes the video's markers, so those that the site has too are ticked along. */
export function setReplace(preview, picks, replace) {
  const markers = indexes(preview.markers, m => m).filter(i => {
    const marker = preview.markers[i];
    return canPick(marker, replace) && (picks.markers.includes(i) || (replace && marker.state === "have" && suggested(marker, true)));
  });
  return { ...picks, replace, markers };
}

export const toggle = (list, i) => list.includes(i) ? list.filter(x => x !== i) : [...list, i].sort((a, b) => a - b);

export const pickable = (preview, replace) => indexes(preview.markers, m => canPick(m, replace));

export const pickCount = (picks) => picks ? picks.markers.length + picks.urls.length + picks.groups.length + picks.galleries.length + (picks.pictures ? 1 : 0) : 0;

/** The request that saves the picks. */
export const choiceOf = (preview, picks) => ({
  markers: picks.markers.map(i => ({ start: preview.markers[i].start, tag: preview.markers[i].tag })),
  replace: picks.replace,
  urls: picks.urls.map(i => preview.urls[i].url),
  groups: picks.groups.map(i => preview.groups[i].id),
  galleries: picks.galleries.map(i => preview.galleries[i].id),
  pictures: picks.pictures,
});

/** Markers that saving would delete and that didn't come from the site. */
export const losesOwn = (preview, picks) => picks.replace && picks.markers.length ? preview.own : 0;
