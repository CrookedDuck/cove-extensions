import { test } from "node:test";
import assert from "node:assert/strict";
import { actionVideoIds, eachLimited, filterVideos, formatBytes, formatDuration, keepPresent, plural, shortPath, tick, totalSize } from "../src/check.js";

const videos = [
  { id: 1, fix: "remux", path: "/lib/a/one.mkv", videoCodec: "H.264", audioCodec: "AAC", size: 100 },
  { id: 2, fix: "video", path: "/lib/b/two.avi", title: "Holiday", videoCodec: "MPEG-4 Part 2 (DivX/Xvid)", audioCodec: "MP3", size: 200 },
  { id: 3, fix: "audio", path: "/lib/b/three.mp4", videoCodec: "H.264", audioCodec: "Dolby Digital (AC-3)", size: 300 },
];

test("filters by fix and by text", () => {
  assert.deepEqual(filterVideos(videos, { fix: "video" }).map(v => v.id), [2]);
  assert.deepEqual(filterVideos(videos, { text: "/lib/b" }).map(v => v.id), [2, 3]);
  assert.deepEqual(filterVideos(videos, { text: "holiday" }).map(v => v.id), [2]);
  assert.deepEqual(filterVideos(videos, { text: "ac-3" }).map(v => v.id), [3]);
  assert.equal(filterVideos(videos).length, 3);
});

test("selection helpers", () => {
  let selection = tick(new Set(), [1, 2, 3], true);
  selection = tick(selection, [2], false);
  assert.deepEqual([...selection], [1, 3]);
  assert.equal(totalSize(videos, selection), 400);
  assert.deepEqual([...keepPresent(selection, videos.slice(0, 2))], [1]);
});

test("formatting", () => {
  assert.equal(plural(1, "video"), "1 video");
  assert.equal(plural(1200, "video"), "1,200 videos");
  assert.equal(formatBytes(1536), "1.5 KB");
  assert.equal(formatBytes(5 * 1024 ** 3), "5.0 GB");
  assert.equal(formatDuration(3725), "1:02:05");
  assert.equal(formatDuration(65), "1:05");
  assert.equal(shortPath("/media/videos/2020/summer/clip.mp4"), "…/2020/summer/clip.mp4");
});

test("eachLimited runs everything and stops on an error", async () => {
  const seen = [];
  assert.equal(await eachLimited([1, 2, 3, 4], 2, async n => { seen.push(n); }), 4);
  assert.deepEqual(seen.sort(), [1, 2, 3, 4]);
  await assert.rejects(eachLimited([1, 2], 1, async n => { if (n === 1) throw new Error("no"); }), /no/);
});

test("actionVideoIds reads the page's video or the selection", () => {
  assert.deepEqual(actionVideoIds({ entityIds: ["4"] }), [4]);
  assert.deepEqual(actionVideoIds({ selectedIds: [3, "3", 9, "x", -1] }), [3, 9]);
  assert.deepEqual(actionVideoIds({ entityId: 7 }), [7]);
  assert.deepEqual(actionVideoIds(undefined), []);
});
