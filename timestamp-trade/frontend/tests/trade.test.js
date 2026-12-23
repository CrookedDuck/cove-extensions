import { test } from "node:test";
import assert from "node:assert/strict";
import { countLabel, pickedIds, plural } from "../src/trade.js";

test("only real ids are sent", () => {
  assert.deepEqual(pickedIds({ entityIds: [3, "4", 3, -1, "x"] }), [3, 4]);
  assert.deepEqual(pickedIds({}), []);
});

test("counts", () => {
  assert.equal(plural(1, "video"), "1 video");
  assert.equal(countLabel("galleries", 1200), "1,200 galleries");
  assert.equal(countLabel("groups", 1), "1 video");
});
