import test from "node:test";
import assert from "node:assert/strict";
import { performerName, applyAll, applySelected, collectPreview, describeChange, mergeUnknown, shortPath, splitList } from "../src/pathparser.js";

test("splitList trims and drops empties", () => {
  assert.deepEqual(splitList(" performers, models ,,\nstars"), ["performers", "models", "stars"]);
});

test("shortPath starts at the performers folder", () => {
  assert.equal(shortPath("/mnt/pics/Performers/Anna/Set/1.jpg", ["performers"]), "Performers/Anna/Set/1.jpg");
  assert.equal(shortPath("C:\\pics\\performers\\Anna", ["performers"]), "performers/Anna");
  assert.equal(shortPath("/other/1.jpg", ["performers"]), "/other/1.jpg");
});

test("describeChange", () => {
  assert.equal(describeChange({ field: "title", from: null, to: "Beach" }), 'Title: empty → "Beach"');
  assert.equal(describeChange({ field: "date", from: "2020", to: "2021-05-03" }), 'Date: "2020" → "2021-05-03"');
  assert.equal(describeChange({ field: "performer", to: "Anna" }), "Performer: + Anna");
});

test("mergeUnknown adds counts without case", () => {
  assert.deepEqual(mergeUnknown([{ name: "Zoe", count: 2 }], [{ name: "zoe", count: 3 }, { name: "Amy", count: 1 }]),
    [{ name: "Amy", count: 1 }, { name: "Zoe", count: 5 }]);
});

const page = (rows, nextCursor, extra = {}) => ({ rows, nextCursor, scanned: 10, skippedNoScan: 1, skippedOrganized: 0, unchanged: 9 - rows.length, unknownPerformers: [], ...extra });

test("collectPreview reads pages until enough rows", async () => {
  const calls = [];
  const pages = [page([{ id: 1 }], 10), page([], 20, { unknownPerformers: [{ name: "Zoe", count: 1 }] }), page([{ id: 21 }, { id: 22 }], 30), page([{ id: 31 }], null)];
  const post = async (path, body) => { calls.push([path, body.cursor]); return pages.shift(); };
  const result = await collectPreview(post, "gallery", 0, 3);
  assert.deepEqual(calls, [["/preview", 0], ["/preview", 10], ["/preview", 20]]);
  assert.deepEqual(result.rows.map(row => row.id), [1, 21, 22]);
  assert.equal(result.nextCursor, 30);
  assert.equal(result.scanned, 30);
  assert.equal(result.skippedNoScan, 3);
  assert.deepEqual(result.unknownPerformers, [{ name: "Zoe", count: 1 }]);
});

test("applySelected sends chunks of 500", async () => {
  const sizes = [];
  const post = async (path, body) => { sizes.push(body.ids.length); return { updated: body.ids.length }; };
  const ids = Array.from({ length: 1201 }, (_, index) => index + 1);
  assert.equal(await applySelected(post, "image", ids), 1201);
  assert.deepEqual(sizes, [500, 500, 201]);
});

test("applyAll follows the cursor to the end", async () => {
  const results = [{ updated: 2, scanned: 200, nextCursor: 200 }, { updated: 1, scanned: 50, nextCursor: null }];
  const cursors = [];
  const post = async (path, body) => { cursors.push(body.cursor); return results.shift(); };
  assert.deepEqual(await applyAll(post, "gallery"), { updated: 3, scanned: 250 });
  assert.deepEqual(cursors, [0, 200]);
});

test("performerName turns folder names into names", () => {
  assert.equal(performerName("anna-maria"), "Anna Maria");
  assert.equal(performerName("zoe_de-la-cruz"), "Zoe De La Cruz");
  assert.equal(performerName("Bella"), "Bella");
  assert.equal(performerName("AnnaMaria"), "Anna Maria");
});
