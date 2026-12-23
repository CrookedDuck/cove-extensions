import { test } from "node:test";
import assert from "node:assert/strict";
import { choiceOf, clock, firstPicks, losesOwn, markerNote, pickCount, pickable, setReplace, toggle } from "../src/pick.js";

const marker = (start, state, good = state === "new" || state === "have") => ({ start, end: null, tag: "Tag " + start, title: "", state, good, newTag: false });
const preview = {
  existing: 3, own: 2,
  markers: [marker(0, "noTime"), marker(10, "new"), marker(20, "have"), marker(30, "excluded"), marker(40.5, "have", false), marker(900, "late")],
  urls: [{ url: "https://a.example/", have: true, wanted: true }, { url: "https://b.example/", have: false, wanted: true }, { url: "https://c.example/", have: false, wanted: false }],
  groups: [{ id: "7", have: false, wanted: false }],
  galleries: [{ id: 3, have: false, wanted: true }],
  pictures: { count: 2, hasFolder: false, wanted: true },
};

test("new markers and what the settings want are ticked at first", () => {
  const picks = firstPicks(preview);
  assert.deepEqual(picks, { replace: false, markers: [1], urls: [1], groups: [], galleries: [0], pictures: false });
  assert.equal(pickCount(picks), 3);
  assert.equal(pickCount(undefined), 0);
});

test("what is there or has no proper time can't be ticked", () => {
  assert.deepEqual(pickable(preview, false), [1, 3]);
  assert.deepEqual(pickable(preview, true), [1, 2, 3, 4]);
});

test("replacing ticks the good ones that would be lost, and keeps what was unticked", () => {
  const without = { ...firstPicks(preview), markers: [3] };
  const replacing = setReplace(preview, without, true);
  assert.deepEqual(replacing.markers, [2, 3]);
  assert.equal(losesOwn(preview, replacing), 2);
  assert.equal(losesOwn(preview, { ...replacing, markers: [] }), 0);
  assert.deepEqual(setReplace(preview, replacing, false).markers, [3]);
  assert.equal(markerNote(preview.markers[2], false), "already there");
  assert.equal(markerNote(preview.markers[2], true), "");
});

test("the request names the ticked things", () => {
  const picks = { ...firstPicks(preview), markers: toggle(toggle([3], 1), 3), groups: [0] };
  assert.deepEqual(choiceOf(preview, picks), {
    markers: [{ start: 10, tag: "Tag 10" }], replace: false, urls: ["https://b.example/"], groups: ["7"], galleries: [3], pictures: false,
  });
});

test("times", () => {
  assert.equal(clock(65.9), "1:05");
  assert.equal(clock(3723), "1:02:03");
});
