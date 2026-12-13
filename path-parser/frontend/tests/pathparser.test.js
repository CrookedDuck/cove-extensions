import test from "node:test";
import assert from "node:assert/strict";
import { performerName, applySelected, chosen, classify, describeChange, fieldSummary, filterRows, mergeUnknown, previewAll, shortPath, splitList, totals } from "../src/pathparser.js";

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

const page = (items, nextCursor, extra = {}) => ({ items, nextCursor, total: null, unknownPerformers: [], ...extra });

test("previewAll reads every page and keeps the total from the first", async () => {
  const calls = [];
  const pages = [page([{ id: 1 }], 10, { total: 4 }), page([], 20, { unknownPerformers: [{ name: "Zoe", count: 1 }] }), page([{ id: 21 }, { id: 22 }], null)];
  const post = async (path, body) => { calls.push([path, body.cursor]); return pages.shift(); };
  const seen = [];
  const rows = await previewAll(post, "gallery", state => seen.push(state));
  assert.deepEqual(calls, [["/preview", 0], ["/preview", 10], ["/preview", 20]]);
  assert.deepEqual(rows.map(row => row.id), [1, 21, 22]);
  assert.deepEqual(seen.map(state => [state.rows.length, state.total, state.done]), [[1, 4, false], [1, 4, false], [3, 4, true]]);
  assert.deepEqual(seen.at(-1).unknownPerformers, [{ name: "Zoe", count: 1 }]);
});

test("previewAll stops when no longer live", async () => {
  let live = true;
  const post = async () => { live = false; return page([{ id: 1 }], 10); };
  assert.equal(await previewAll(post, "image", () => {}, () => live), null);
});

const rows = [
  { id: 1, path: "/p/performers/anna/Beach Day", title: "Beach", status: "change", changes: [{ field: "title", from: "Beach", to: "Beach Day" }, { field: "performer", to: "Bella" }, { field: "performer", to: "Eve" }] },
  { id: 2, path: "/p/performers/zoe/Set", title: null, status: "change", unknownPerformer: "zoe", changes: [{ field: "date", from: null, to: "2021" }] },
  { id: 3, path: "/p/performers/anna/old", title: "old", status: "noscan", changes: [] },
  { id: 4, path: "/p/performers/anna/done", title: "done", status: "organized", changes: [] },
  { id: 5, path: "/p/performers/zoe/same", title: "same", status: "unchanged", unknownPerformer: "zoe", changes: [] },
];

test("classify and totals sort rows into tabs", () => {
  assert.deepEqual(classify(rows[1]), { change: true, unknown: true, skipped: false, unchanged: false });
  const t = totals(rows);
  assert.deepEqual([t.all, t.change, t.unknown, t.skipped, t.unchanged, t.noscan, t.organized], [5, 2, 2, 2, 1, 1, 1]);
  assert.deepEqual(t.fields, { title: 1, performer: 1, date: 1 });
  assert.equal(fieldSummary(t.fields), "titles on 1, dates on 1, performers added on 1");
});

test("filterRows narrows by tab and text", () => {
  assert.deepEqual(filterRows(rows, "change", "").map(row => row.id), [1, 2]);
  assert.deepEqual(filterRows(rows, "all", "BEACH DAY").map(row => row.id), [1]);
  assert.deepEqual(filterRows(rows, "all", "eve").map(row => row.id), [1]);
  assert.deepEqual(filterRows(rows, "unknown", "same").map(row => row.id), [5]);
});

test("applySelected sends chunks of 500", async () => {
  const sizes = [];
  const post = async (path, body) => { sizes.push(body.ids.length); return { updated: body.ids.length }; };
  const ids = Array.from({ length: 1201 }, (_, index) => index + 1);
  assert.equal(await applySelected(post, "image", ids), 1201);
  assert.deepEqual(sizes, [500, 500, 201]);
});

test("performerName turns folder names into names", () => {
  assert.equal(performerName("anna-maria"), "Anna Maria");
  assert.equal(performerName("zoe_de-la-cruz"), "Zoe De La Cruz");
  assert.equal(performerName("Bella"), "Bella");
  assert.equal(performerName("AnnaMaria"), "Anna Maria");
});

test("chosen leaves out unticked rows", () => {
  assert.deepEqual(chosen(rows, new Set([2, 3])).map(row => row.id), [1, 4, 5]);
  assert.equal(chosen(rows, new Set()).length, 5);
});
