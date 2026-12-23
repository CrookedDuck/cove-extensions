import test from "node:test";
import assert from "node:assert/strict";
import { EXTENSION_ID, FILTER_ID, describe, insertAt, kindInList, nextOpen, queueQuery } from "../src/logic.js";

const ours = (value, modifier = "equals") => ({ extensionId: EXTENSION_ID, filterId: FILTER_ID, modifier, value });
const address = (filters, extra = {}) => "?" + new URLSearchParams({ filters: JSON.stringify(filters), ...extra });

test("the queue keeps the list's filters, search and order", () => {
  const search = address({ organizedCriterion: { value: false }, includeCompilationGroups: { value: true }, _filterExpression: { op: "OR", children: [] } });
  const query = queueQuery({ search, filter: { q: "beach", page: 4, perPage: 0, sort: "title", direction: "asc" }, kind: "needs" });
  assert.deepEqual(query.objectFilter, { organizedCriterion: { value: false }, extensionCriteria: [ours("needs")] });
  assert.deepEqual(query.filterExpression, { op: "OR", children: [] });
  assert.equal(query.findFilter.q, "beach");
  assert.equal(query.findFilter.sort, "title");
  assert.equal(query.findFilter.page, 1);
});

test("the list's own title filter is replaced, other extensions' filters stay", () => {
  const other = { extensionId: "x", filterId: "y", modifier: "equals", value: true };
  const search = address({ extensionCriteria: [ours("random"), other] });
  assert.deepEqual(queueQuery({ search, kind: "any" }).objectFilter.extensionCriteria, [other, ours("any")]);
  assert.equal(kindInList({ extensionCriteria: [other, ours("random")] }), "random");
  assert.equal(kindInList({ extensionCriteria: [ours("random", "notequals")] }), null);
  assert.equal(kindInList({}), null);
});

test("modifiers go out as Cove's requests spell them, nested ones too", () => {
  const search = address({
    tagsCriterion: { value: [1], modifier: "INCLUDES_ALL" },
    durationCriterion: { value: 5, modifier: "GREATER_THAN" },
    pathCriterion: { value: "IS_NULL", modifier: "NOT_MATCHES_REGEX" },
    organizedCriterion: { value: false },
    _filterExpression: { operator: "OR", children: [{ filter: { titleCriterion: { value: "", modifier: "IS_NULL" } } }] },
  });
  const query = queueQuery({ search, kind: "needs" });
  assert.deepEqual(query.objectFilter, {
    tagsCriterion: { value: [1], modifier: "includesAll" },
    durationCriterion: { value: 5, modifier: "greaterThan" },
    pathCriterion: { value: "IS_NULL", modifier: "notMatchesRegex" },
    organizedCriterion: { value: false },
    extensionCriteria: [ours("needs")],
  });
  assert.deepEqual(query.filterExpression, { operator: "OR", children: [{ filter: { titleCriterion: { value: "", modifier: "isNull" } } }] });
});

test("a visual search and a broken address don't end up in the query", () => {
  assert.equal(queueQuery({ search: address({}, { searchMode: "visual" }), filter: { q: "red" }, kind: "needs" }).findFilter.q, undefined);
  assert.deepEqual(queueQuery({ search: "?filters=%7Bbroken", kind: "needs" }).objectFilter, { extensionCriteria: [ours("needs")] });
});

test("next skips saved videos and wraps around", () => {
  assert.equal(nextOpen([1, 2, 3], {}, 0), 1);
  assert.equal(nextOpen([1, 2, 3], { 2: {} }, 0), 2);
  assert.equal(nextOpen([1, 2, 3], { 3: {} }, 2), 0);
  assert.equal(nextOpen([1, 2], { 1: {}, 2: {} }, 1), -1);
});

test("names go in at the cursor", () => {
  assert.deepEqual(insertAt("", "Susan Rose", 0, 0), { value: "Susan Rose", caret: 10 });
  assert.deepEqual(insertAt("Red Dress", "Susan Rose", 0, 0), { value: "Susan Rose Red Dress", caret: 10 });
  assert.deepEqual(insertAt("Red Dress", "Susan", 9, 9), { value: "Red Dress Susan", caret: 15 });
  assert.deepEqual(insertAt("Red x Dress", "and", 4, 5), { value: "Red and Dress", caret: 7 });
});

test("length and resolution", () => {
  assert.equal(describe({ duration: 65, width: 1080, height: 1920 }), "1:05 · 1080p");
  assert.equal(describe({ duration: 3725 }), "1:02:05");
});
