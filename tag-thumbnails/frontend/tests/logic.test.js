import test from "node:test";
import assert from "node:assert/strict";
import { applyRequest, assign, candidateUrl, describe, normalizeSettings, runPool, setAll, undoable } from "../src/logic.js";

const seg = (id, videoId) => ({ kind: "segment", id, videoId, at: 12 });
const cover = (id) => ({ kind: "video", id, videoId: id });
const image = (id) => ({ kind: "image", id, videoId: 0 });

test("each tag takes its best candidate", () => {
  const picks = assign([{ id: 1, candidates: [cover(10), cover(11)] }], { distinct: true });
  assert.equal(picks[1].id, 10);
});

test("distinct gives two tags different videos, and the tag with fewer candidates chooses first", () => {
  const tags = [
    { id: 1, candidates: [cover(10), cover(11)] },
    { id: 2, candidates: [seg(5, 10)] },
  ];
  const picks = assign(tags, { distinct: true });
  assert.equal(picks[2].id, 5);
  assert.equal(picks[1].id, 11);
});

test("without distinct, tags share the best video", () => {
  const tags = [{ id: 1, candidates: [cover(10), cover(11)] }, { id: 2, candidates: [cover(10)] }];
  const picks = assign(tags, { distinct: false });
  assert.equal(picks[1].id, 10);
  assert.equal(picks[2].id, 10);
});

test("a tag whose candidates are all taken still gets its best one", () => {
  const tags = [{ id: 1, candidates: [cover(10)] }, { id: 2, candidates: [cover(10)] }];
  const picks = assign(tags, { distinct: true });
  assert.equal(picks[1].id, 10);
  assert.equal(picks[2].id, 10);
});

test("a choice by hand wins and reserves its video; skipped tags get nothing", () => {
  const tags = [{ id: 1, candidates: [cover(10), cover(11)] }, { id: 2, candidates: [cover(11), cover(12)] }, { id: 3, candidates: [cover(13)] }];
  const picks = assign(tags, { distinct: true, chosen: { 1: "video:11" }, skipped: { 3: true } });
  assert.equal(picks[1].id, 11);
  assert.equal(picks[2].id, 12);
  assert.equal(picks[3], undefined);
});

test("segment frames are uploaded, covers and images set by source", () => {
  assert.deepEqual(applyRequest(7, seg(5, 10)), { kind: "upload", from: "/api/extensions/io.github.crookedduck.tag-thumbnails/frame/5", fallback: "/api/segments/5/image", to: "/api/tags/7/image" });
  assert.deepEqual(applyRequest(7, cover(10)).body, { videoId: 10 });
  assert.deepEqual(applyRequest(7, image(3)).body, { imageId: 3 });
  assert.equal(candidateUrl(image(3), 160), "/api/stream/image/3/thumbnail?max=160");
});

test("undo takes back only pictures that are still the ones the run set", () => {
  const run = { items: [{ tagId: 1, blobId: "a" }, { tagId: 2, blobId: "b" }, { tagId: 3, blobId: "c", undone: true }] };
  assert.deepEqual(undoable(run, { 1: "a", 2: "other", 3: "c" }).map((i) => i.tagId), [1]);
});

test("settings fall back to the defaults", () => {
  assert.deepEqual(normalizeSettings({ rank: "nope", picture: "cover", images: false }),
    { rank: "best", picture: "cover", images: false, children: true, which: "missing", distinct: true, minResolution: 0 });
});

test("describe names rating, plays and likes", () => {
  assert.equal(describe({ rating: 80, plays: 3, likes: 1, watched: 3700 }), "4★ · 3 plays · 1 like · 1h 1m watched");
  assert.equal(describe({ resolution: 1080, rating: 100 }), "1080p · 5★");
  assert.equal(describe({ resolution: 2160 }), "4K");
});

test("runPool runs every item and reports failures", async () => {
  const results = await runPool([1, 2, 3], 2, async (n) => { if (n === 2) throw new Error("x"); return n * 2; });
  assert.deepEqual(results.map((r) => r.ok), [true, false, true]);
});

test("select all and deselect all change only the listed tags", () => {
  const tags = [{ id: 1, candidates: [cover(10)] }, { id: 2, candidates: [cover(11)] }, { id: 3, candidates: [cover(12)] }];
  const none = setAll({ 3: true }, tags.slice(0, 2), true);
  assert.deepEqual(Object.keys(assign(tags, { skipped: none })), []);
  const back = setAll(none, tags.slice(0, 1), false);
  assert.deepEqual(Object.keys(assign(tags, { skipped: back })), ["1"]);
});

test("minResolution keeps known steps only", () => {
  assert.equal(normalizeSettings({ minResolution: "720" }).minResolution, 720);
  assert.equal(normalizeSettings({ minResolution: 999 }).minResolution, 0);
});
