import test from "node:test";
import assert from "node:assert/strict";
import { createSegmentStore, formatTime, segmentHref } from "../src/store.js";

const tick = () => new Promise((resolve) => setTimeout(resolve, 5));

test("cards mounted together share one request", async () => {
  const calls = [];
  const store = createSegmentStore(async (ids, faces) => {
    calls.push({ ids, faces });
    return ids.filter((id) => id !== 2).map((id) => ({ id, count: id * 10, segments: [] }));
  }, { delay: 1, faces: () => false });
  const seen = [];
  for (const id of [1, 2, 3]) {
    store.subscribe(id, () => seen.push(id));
    assert.equal(store.get(id), null);
  }
  store.get(1);
  await tick();
  assert.deepEqual(calls, [{ ids: [1, 2, 3], faces: false }]);
  assert.deepEqual(seen.sort(), [1, 2, 3]);
  assert.equal(store.get(1).count, 10);
  assert.equal(store.get(2).count, 0, "a video the server left out has no segments");
  assert.equal(store.get(3).count, 30);
  assert.equal(calls.length, 1, "fresh values are not asked for again");
});

test("stale values are asked for again, and clear() forgets them", async () => {
  let time = 0;
  let calls = 0;
  const store = createSegmentStore(async (ids) => {
    calls++;
    return ids.map((id) => ({ id, count: calls, segments: [] }));
  }, { delay: 1, cacheMs: 100, now: () => time, faces: () => true });
  store.get(7);
  await tick();
  assert.equal(store.get(7).count, 1);
  time = 150;
  assert.equal(store.get(7).count, 1, "the old value stays on screen while the new one loads");
  await tick();
  assert.equal(store.get(7).count, 2);
  store.clear();
  assert.equal(store.get(7), null);
  await tick();
  assert.equal(store.get(7).count, 3);
});

test("a failed request shows nothing and does not throw", async () => {
  const store = createSegmentStore(async () => { throw new Error("403"); }, { delay: 1, faces: () => false });
  store.get(1);
  await tick();
  assert.equal(store.get(1), null);
});

test("large pages are split into requests of 500", async () => {
  const sizes = [];
  const store = createSegmentStore(async (ids) => { sizes.push(ids.length); return []; }, { delay: 1, faces: () => false });
  for (let id = 1; id <= 1200; id++) store.get(id);
  await tick();
  assert.deepEqual(sizes, [500, 500, 200]);
});

test("times and links", () => {
  assert.equal(formatTime(0), "0:00");
  assert.equal(formatTime(83.4), "1:23");
  assert.equal(formatTime(3725), "1:02:05");
  assert.equal(segmentHref(5, 12.34567), "/video/5?t=12.346");
});
