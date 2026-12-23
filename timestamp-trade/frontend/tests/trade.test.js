import { test } from "node:test";
import assert from "node:assert/strict";
import { countLabel, pickedIds, plural, shareQuestion } from "../src/trade.js";

test("only real ids are sent", () => {
  assert.deepEqual(pickedIds({ entityIds: [3, "4", 3, -1, "x"] }), [3, 4]);
  assert.deepEqual(pickedIds({}), []);
});

test("counts", () => {
  assert.equal(plural(1, "video"), "1 video");
  assert.equal(countLabel("galleries", 1200), "1,200 galleries");
  assert.equal(countLabel("groups", 1), "1 video");
});

test("the question before sharing names what is sent", () => {
  const none = shareQuestion("1 video", {}, "markers");
  assert.match(none, /and your own markers\.$/);
  assert.doesNotMatch(none, /performers|groups|file names/);
  assert.match(shareQuestion("1 video", { sharePerformers: true }, "groups"), /performers and groups with a URL\./);
  const galleries = shareQuestion("1 gallery", { shareGroups: true }, "galleries");
  assert.match(galleries, /file names/);
  assert.doesNotMatch(galleries, /groups|markers/);
});
