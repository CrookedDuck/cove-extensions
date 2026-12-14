import test from "node:test";
import assert from "node:assert/strict";
import { bests, choices, chunk, filterGroups, formatBytes, freed, groupKey, keeperOf, resolve, shortPath } from "../src/dupes.js";

const group = (keeper, ...images) => ({ keeper, maxDistance: 2, images: images.map(([id, width, size, extra]) => ({ id, width, height: width, size, path: `/pics/set/${id}.jpg`, ...extra })) });

test("formatBytes", () => {
  assert.equal(formatBytes(12), "12 bytes");
  assert.equal(formatBytes(2048), "2 KB");
  assert.equal(formatBytes(1.5 * 1024 * 1024), "1.5 MB");
  assert.equal(formatBytes(300 * 1024 * 1024), "300 MB");
});

test("choices keep the picked image and skip unticked groups", () => {
  const a = group(1, [1, 100, 10], [2, 50, 5]);
  const b = group(3, [3, 100, 10], [4, 100, 9], [5, 10, 1]);
  const picks = new Map([[groupKey(b), 4]]);
  assert.deepEqual(choices([a, b], picks, new Set()), [{ keep: 1, remove: [2] }, { keep: 4, remove: [3, 5] }]);
  assert.deepEqual(choices([a, b], picks, new Set([groupKey(a)])), [{ keep: 4, remove: [3, 5] }]);
  assert.equal(keeperOf(a, picks), 1);
  assert.equal(freed(b, 4), 11);
});

test("bests marks only values that stand out", () => {
  const g = group(1, [1, 100, 10, { tags: 2 }], [2, 100, 5]);
  const best = bests(g);
  assert.deepEqual([...best.pixels], []);
  assert.deepEqual([...best.size], [1]);
  assert.deepEqual([...best.metadata], [1]);
});

test("filterGroups matches every word against paths and titles", () => {
  const a = group(1, [1, 1, 1, { path: "/pics/anna/beach/1.jpg" }], [2, 1, 1]);
  const b = group(3, [3, 1, 1, { title: "Red Dress" }], [4, 1, 1]);
  assert.deepEqual(filterGroups([a, b], "anna beach"), [a]);
  assert.deepEqual(filterGroups([a, b], "red"), [b]);
  assert.deepEqual(filterGroups([a, b], " "), [a, b]);
});

test("shortPath and chunk", () => {
  assert.equal(shortPath("C:\\pics\\anna\\beach\\1.jpg"), "anna/beach/1.jpg");
  assert.deepEqual(chunk([1, 2, 3], 2), [[1, 2], [3]]);
});

test("resolve merges, then deletes the copies Cove still holds", async () => {
  const calls = [];
  const post = async (path, body) => { calls.push([path, body]); return { remove: body.groups.flatMap(g => g.remove), problems: [] }; };
  const removed = [];
  const remove = async (ids, deleteFiles) => { removed.push([ids, deleteFiles]); };
  const outcome = await resolve(post, remove, [{ keep: 1, remove: [2, 3] }], false);
  assert.equal(outcome.removed, 2);
  assert.deepEqual(calls, [["/merge", { groups: [{ keep: 1, remove: [2, 3] }], attachFiles: false }]]);
  assert.deepEqual(removed, [[[2, 3], true]]);
  await resolve(post, remove, [{ keep: 1, remove: [2] }], true);
  assert.deepEqual(removed[1], [[2], false]);
});
