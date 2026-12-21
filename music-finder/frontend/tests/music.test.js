import { test } from "node:test";
import assert from "node:assert/strict";
import { createClock, formatTime, listenThrough, pickedIds, trackId } from "../src/music.js";

test("times and names", () => {
  assert.equal(formatTime(65.9), "1:05");
  assert.equal(formatTime(3725), "1:02:05");
  assert.equal(trackId({ artist: "A", title: "B" }), "A - B");
  assert.equal(trackId({ artist: "", title: "B" }), "B");
});

test("the clock keeps a position per video", () => {
  const clock = createClock();
  clock.set(7, 12.5);
  clock.set("7", NaN);
  assert.equal(clock.get("7"), 12.5);
  clock.clear(7);
  assert.equal(clock.get(7), undefined);
});

test("only real ids are sent", () => {
  assert.deepEqual(pickedIds({ entityIds: [3, "4", 3, -1, "x"] }), [3, 4]);
  assert.deepEqual(pickedIds({}), []);
});

test("listening stops when told to and keeps what was heard", async () => {
  let stop = false;
  const seen = [];
  const heard = await listenThrough([0, 30, 60], async at => { if (at === 30) stop = true; return { at }; }, now => seen.push(now.length), () => stop);
  assert.deepEqual(heard, [{ at: 0 }, { at: 30 }]);
  assert.deepEqual(seen, [1, 2]);
});
