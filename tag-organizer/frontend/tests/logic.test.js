import test from "node:test";
import assert from "node:assert/strict";
import { buildSteps, checks, splitParts, choose, choiceOf, breakLoops, describeSteps, finalTarget, fromSuggestion, matches, runStep, tabOf, undoRun } from "../src/logic.js";

const groups = [{ key: "acts", name: "Acts" }, { key: "location", name: "Location" }, { key: "traits", name: "Performer traits" }];
const T = (id, name, extra = {}) => ({ id, name, aliases: [], parentIds: [], videos: 1, segments: 0, performers: 0, images: 0, galleries: 0, groupId: null, ...extra });

test("tabs follow the suggestion until a decision is made", () => {
  assert.equal(tabOf(T(1, "a"), { action: "merge", confidence: "high" }, null, "merge"), "suggested");
  assert.equal(tabOf(T(1, "a"), { action: "rename", confidence: "high" }, null, "merge"), "renames");
  assert.equal(tabOf(T(1, "a"), null, { action: "keep", group: "acts" }, "merge"), null);
  assert.equal(tabOf(T(1, "a"), { action: "keep", confidence: "medium" }), "suggested");
  assert.equal(tabOf(T(1, "a"), { action: "keep", confidence: "low" }), "review");
  assert.equal(tabOf(T(1, "a"), { action: "keep", confidence: "low" }, { action: "keep" }), "decided");
});

test("filters by search, aliases and use", () => {
  const tag = T(1, "Doggystyle", { aliases: ["Doggy"], videos: 2 });
  assert.ok(matches(tag, null, null, { search: "dog" }));
  assert.ok(matches(tag, null, null, { uses: "1-3" }));
  assert.ok(!matches(tag, null, null, { uses: "0" }));
});

test("accepting a suggestion makes the decision", () => {
  assert.deepEqual(fromSuggestion({ action: "traits", group: "traits" }), { action: "traits", group: "traits", traitTarget: "one-female" });
  assert.deepEqual(fromSuggestion({ action: "merge", targetId: 3 }, null, "merge"), { action: "merge", targetId: 3 });
  // A StashDB name from Merge stays when the tag is grouped later, and the other way round.
  const renamed = fromSuggestion({ action: "rename", newName: "Cowgirl" }, null, "merge");
  assert.deepEqual(renamed, { action: "rename", newName: "Cowgirl" });
  const grouped = fromSuggestion({ action: "keep", group: "positions" }, renamed);
  assert.deepEqual(grouped, { action: "keep", group: "positions", newName: "Cowgirl" });
  assert.equal(choiceOf("merge", grouped), "rename");
  assert.deepEqual(choose("group", grouped, null), { action: "rename", newName: "Cowgirl" });
  assert.deepEqual(choose("merge", grouped, null), { action: "keep", group: "positions" });
  assert.deepEqual(choose("merge", grouped, "keep"), { action: "keep", group: "positions", skip: ["merge"] });
  assert.equal(choose("split", null, null), null);
});

test("merges follow chains and refuse loops", () => {
  assert.equal(finalTarget(1, { 1: { action: "merge", targetId: 2 }, 2: { action: "merge", targetId: 3 } }), 3);
  assert.equal(finalTarget(1, { 1: { action: "merge", targetId: 2 }, 2: { action: "merge", targetId: 1 } }), null);
});

test("checks catch taken names, parent loops, depth and missing groups", () => {
  const tags = [T(1, "Beach"), T(2, "Pool", { aliases: ["Swimming Pool"] }), T(3, "A"), T(4, "B", { parentIds: [5] }), T(5, "C", { parentIds: [6] }), T(6, "D")];
  const problems = checks(tags, {
    1: { action: "keep", group: "location", newName: "swimming pool" },
    3: { action: "keep", group: "acts", parentIds: [3] },
    4: { action: "keep" },
    6: { action: "keep", group: "acts", parentIds: [4] },
  }, groups);
  assert.match(problems[1][0], /Pool is already/);
  assert.ok(problems[3].some((p) => /circle/.test(p)));
  assert.ok(problems[4].some((p) => /Pick a group/.test(p)));
  assert.ok(problems[6].some((p) => /circle/.test(p)));
  // Renaming into a name a merged tag gives up is fine.
  assert.equal(checks(tags, { 1: { action: "keep", group: "location", newName: "Pool" }, 2: { action: "merge", targetId: 1 } }, groups)[1], undefined);
});

test("steps reuse Cove groups by name and only touch decided tags", () => {
  const tags = [T(1, "Kitchen", { groupId: 9 }), T(2, "Kissing"), T(3, "kitchen2"), T(4, "Unused", { videos: 0 }), T(5, "Tattoos", { videos: 3 })];
  const plan = {
    groups, segmentGroups: ["acts"], minSegmentSec: 20,
    decisions: {
      1: { action: "keep", group: "location" }, 2: { action: "keep", group: "acts", newName: "Making Out" },
      3: { action: "merge", targetId: 1 }, 4: { action: "delete" }, 5: { action: "traits", group: "traits", traitTarget: "female" },
    },
  };
  const steps = buildSteps(plan, tags, [{ id: 9, name: "location" }]);
  const by = Object.fromEntries(steps.map((s) => [s.kind, s.items]));
  assert.deepEqual(by.groups.map((g) => g.key), ["acts", "traits"]);
  assert.deepEqual(by.regroup.map((r) => r.tagId), [2, 5]);
  assert.equal(by.rename[0].newName, "Making Out");
  assert.deepEqual(by.merge[0].sources.map((s) => s.tagId), [3]);
  assert.deepEqual(by.length.map((l) => l.tagId), [2]);
  assert.deepEqual(by.traits.map((l) => l.tagId), [5]);
  assert.deepEqual(by.delete.map((l) => l.tagId), [4]);
  assert.match(describeSteps(steps), /^Merge 1 tag into 1, rename 1 tag, create 2 groups, set the group of 2 tags/);
  assert.deepEqual(buildSteps(plan, tags, [], "merge").map((s) => s.kind), ["merge", "rename"]);
  assert.match(describeSteps(buildSteps(plan, tags, [{ id: 9, name: "location" }], "group")), /^Create 2 groups/);
});

// A small Cove: tags, groups, and tag links on videos and performers, with the calls the page makes.
function fakeCove() {
  const db = { tags: new Map(), groups: new Map(), videos: new Map(), performers: new Map(), images: new Map(), galleries: new Map(), segments: new Map(), next: 100 };
  const tag = (id, name, extra = {}) => db.tags.set(id, { id, name, aliases: [], parentIds: [], childIds: [], groupId: null, remoteIds: [], minOccurrenceSec: null, description: null, ...extra });
  const link = (kind, host, tagId) => { if (!db[kind].has(host)) db[kind].set(host, new Set()); db[kind].get(host).add(tagId); };
  const linked = (kind, tagId) => [...db[kind]].filter(([, s]) => s.has(tagId)).map(([h]) => h);
  const api = async (method, path, body) => {
    let m;
    if (method === "POST" && path === "/api/taggroups") { const id = db.next++; db.groups.set(id, { id, ...body }); return { id }; }
    if (method === "DELETE" && (m = path.match(/^\/api\/taggroups\/(\d+)$/))) { db.groups.delete(+m[1]); for (const t of db.tags.values()) if (t.groupId === +m[1]) t.groupId = null; return {}; }
    if (method === "POST" && path === "/api/tags/bulk") {
      for (const id of body.ids) { const t = db.tags.get(id); if (body.tagGroupId != null) t.groupId = body.tagGroupId; if (body.clearFields?.includes("tagGroupId")) t.groupId = null; if (body.minOccurrenceSec != null) t.minOccurrenceSec = body.minOccurrenceSec; }
      return {};
    }
    if ((m = path.match(/^\/api\/tags\/(\d+)$/))) {
      const t = db.tags.get(+m[1]);
      if (method === "GET") return { ...t };
      if (method === "DELETE") { db.tags.delete(+m[1]); return {}; }
      if (method === "PUT") {
        if (body.name) {
          for (const o of db.tags.values()) if (o.id !== t.id && [o.name, ...o.aliases].some((n) => n.toLowerCase() === body.name.toLowerCase())) throw new Error("taken");
          t.name = body.name;
        }
        if (body.aliases) t.aliases = body.aliases;
        if (body.parentIds) t.parentIds = body.parentIds;
        if (body.childIds) t.childIds = body.childIds;
        if (body.remoteIds) t.remoteIds = body.remoteIds;
        if (body.clearFields?.includes("minOccurrenceSec")) t.minOccurrenceSec = null;
        return { ...t };
      }
    }
    if (method === "POST" && path === "/api/tags") {
      for (const o of db.tags.values()) for (const n of [o.name, ...o.aliases]) for (const mine of [body.name, ...body.aliases]) if (n.toLowerCase() === mine.toLowerCase()) throw new Error(`name taken: ${mine}`);
      const id = db.next++; tag(id, body.name, { aliases: body.aliases, parentIds: body.parentIds, groupId: body.tagGroupId, remoteIds: body.remoteIds, minOccurrenceSec: body.minOccurrenceSec }); return { id };
    }
    if (method === "POST" && path === "/api/tags/merge") {
      const target = db.tags.get(body.targetId);
      for (const sid of body.sourceIds) {
        const s = db.tags.get(sid);
        target.aliases.push(s.name, ...s.aliases);
        target.remoteIds.push(...s.remoteIds);
        for (const kind of ["videos", "performers", "images", "galleries"]) for (const h of linked(kind, sid)) { db[kind].get(h).delete(sid); db[kind].get(h).add(body.targetId); }
        for (const seg of db.segments.values()) {
          if (seg.tagId === sid) seg.tagId = body.targetId;
          if (seg.payload?.secondaryTagIds) seg.payload.secondaryTagIds = seg.payload.secondaryTagIds.map((x) => (x === sid ? body.targetId : x));
        }
        db.tags.delete(sid);
      }
      return {};
    }
    if ((m = path.match(/^\/api\/(videos|performers|images|galleries)\/bulk$/))) {
      for (const h of body.ids) for (const t of body.tagIds) body.tagMode === "remove" ? db[m[1]].get(h)?.delete(t) : link(m[1], h, t);
      return {};
    }
    if (path.endsWith("/snapshot")) {
      return { tags: body.ids.filter((id) => db.tags.has(id)).map((id) => { const t = db.tags.get(id); return { ...t, aliases: [...t.aliases], remoteIds: [...t.remoteIds], videos: linked("videos", id), performers: linked("performers", id), images: [], galleries: [], segments: [...db.segments.values()].filter((g) => g.tagId === id).map((g) => g.id) }; }) };
    }
    if (path.endsWith("/segments") && method === "POST") {
      const ids = new Set(body.ids);
      return { segments: [...db.segments.values()].filter((g) => ids.has(g.tagId) || (g.payload?.secondaryTagIds || []).some((x) => ids.has(x))).map((g) => structuredClone(g)) };
    }
    if (method === "PUT" && (m = path.match(/^\/api\/videos\/(\d+)\/segments\/(\d+)$/))) {
      const seg = db.segments.get(+m[2]);
      if (!seg || seg.videoId !== +m[1]) throw new Error("no such segment");
      Object.assign(seg, { tagId: body.tagId, payload: body.payload == null ? null : structuredClone(body.payload), startSec: body.startSec, sourceKey: body.sourceKey });
      return {};
    }
    if (path.endsWith("/traits")) {
      const videos = linked("videos", body.tagId);
      return { addPerformers: [50], removeVideos: videos, skippedVideos: 0 };
    }
    throw new Error(`fake Cove has no ${method} ${path}`);
  };
  return { db, tag, link, linked, api };
}

test("apply then undo puts the library back", async () => {
  const cove = fakeCove();
  cove.tag(1, "Doggystyle", { remoteIds: [{ endpoint: "https://stashdb.org/graphql", remoteId: "x" }] });
  cove.tag(2, "Doggy-Style", { aliases: ["doggy style"] });
  cove.tag(3, "Tattoos");
  cove.tag(4, "Unused");
  cove.tag(5, "Kissing");
  cove.link("videos", 10, 1); cove.link("videos", 11, 2); cove.link("videos", 12, 1); cove.link("videos", 12, 2); cove.link("videos", 13, 3);
  const tags = [...cove.db.tags.values()].map((t) => ({ ...t, videos: cove.linked("videos", t.id).length, segments: 0, performers: 0, images: 0, galleries: 0 }));
  const plan = {
    groups: [{ key: "positions", name: "Positions" }, { key: "traits", name: "Performer traits" }, { key: "acts", name: "Acts" }],
    segmentGroups: ["positions"], minSegmentSec: 20,
    decisions: {
      1: { action: "keep", group: "positions" }, 2: { action: "merge", targetId: 1 }, 3: { action: "traits", group: "traits", traitTarget: "female" },
      4: { action: "delete" }, 5: { action: "keep", group: "acts", newName: "Making Out" },
    },
  };
  // The library by names only, since merged and deleted tags come back with new IDs.
  const picture = () => {
    const name = (id) => cove.db.tags.get(id)?.name;
    return JSON.stringify([
      [...cove.db.tags.values()].map((t) => [t.name, t.groupId, t.aliases, t.minOccurrenceSec]).sort(),
      [...cove.db.videos].map(([h, s]) => [h, [...s].map(name).sort()]).sort(),
      [...cove.db.performers].map(([h, s]) => [h, [...s].map(name).sort()]).sort(),
    ]);
  };
  const before = picture();
  const record = { id: "r1", steps: [] };
  const groupIds = {};
  for (const step of buildSteps(plan, tags, [])) await runStep(step, { api: cove.api, record, save: async () => {}, groupIds });
  assert.equal(record.steps.flatMap((s) => s.problems).length, 0, JSON.stringify(record.steps.flatMap((s) => s.problems)));

  assert.equal(cove.db.tags.has(2), false);
  assert.equal(cove.db.tags.has(4), false);
  assert.ok(cove.db.tags.get(1).aliases.includes("Doggy-Style"));
  assert.equal(cove.db.tags.get(1).minOccurrenceSec, 20);
  assert.equal(cove.db.tags.get(5).name, "Making Out");
  assert.ok(cove.db.tags.get(5).aliases.includes("Kissing"));
  assert.deepEqual(cove.linked("videos", 3), []);
  assert.deepEqual(cove.linked("performers", 3), [50]);
  assert.equal(cove.db.groups.size, 3);

  const problems = await undoRun(record, { api: cove.api });
  assert.deepEqual(problems, []);
  assert.equal(cove.db.groups.size, 0);
  // The merged and deleted tags come back with new IDs, so compare by name.
  const byName = (name) => [...cove.db.tags.values()].find((t) => t.name === name);
  assert.ok(byName("Doggy-Style"));
  assert.ok(byName("Unused"));
  assert.deepEqual(byName("Doggy-Style").aliases, ["doggy style"]);
  assert.deepEqual(cove.db.tags.get(1).aliases, []);
  assert.deepEqual(cove.linked("videos", byName("Doggy-Style").id).sort(), [11, 12]);
  assert.deepEqual(cove.linked("videos", 1).sort(), [10, 12]);
  assert.deepEqual(cove.linked("videos", 3), [13]);
  assert.deepEqual(cove.linked("performers", 3), []);
  assert.equal(cove.db.tags.get(5).name, "Kissing");
  assert.equal(cove.db.tags.get(1).minOccurrenceSec, null);
  assert.equal(picture().replace('[50,[]]', '').replace(/,\]/g, ']'), before);
});

test("a split puts the parts on the tag's videos and segments, and undo takes it back", async () => {
  const cove = fakeCove();
  cove.tag(1, "Reverse Cowgirl Anal", { aliases: ["RCA"], remoteIds: [{ endpoint: "https://stashdb.org/graphql", remoteId: "rca" }] });
  cove.tag(2, "Reverse Cowgirl");
  cove.tag(3, "Anal");
  cove.tag(4, "Shower");
  cove.link("videos", 10, 1); cove.link("videos", 11, 1); cove.link("videos", 11, 3); cove.link("videos", 12, 2);
  cove.db.segments.set(500, { id: 500, videoId: 10, startSec: 5, tagId: 1, payload: null, sourceKey: "user" });
  cove.db.segments.set(501, { id: 501, videoId: 11, startSec: 9, tagId: 4, payload: { secondaryTagIds: [1], note: "x" }, sourceKey: "cadence" });
  const tags = [...cove.db.tags.values()].map((t) => ({ ...t, videos: cove.linked("videos", t.id).length, segments: 0, performers: 0, images: 0, galleries: 0 }));
  // Anal is listed first, but Reverse Cowgirl is in Positions, a segment group, so segments keep it as their tag.
  const plan = {
    groups: [{ key: "acts", name: "Acts" }, { key: "positions", name: "Positions" }], segmentGroups: ["positions"], minSegmentSec: 0,
    decisions: { 1: { action: "split", partIds: [3, 2] }, 2: { action: "keep", group: "positions" } },
  };
  assert.deepEqual(checks(tags, plan.decisions, plan.groups), {});
  const steps = buildSteps(plan, tags, []);
  const split = steps.find((s) => s.kind === "split").items;
  assert.deepEqual(split.map((i) => [i.tagId, i.primaryId, i.otherIds]), [[1, 2, [3]]]);
  assert.match(describeSteps(steps), /split 1 tag into their parts/i);

  const snapshot = JSON.stringify([[...cove.db.videos].map(([h, s]) => [h, [...s].sort()]), [...cove.db.segments.values()]]);
  const record = { id: "r2", steps: [] };
  const groupIds = {};
  for (const step of steps) await runStep(step, { api: cove.api, record, save: async () => {}, groupIds });
  assert.deepEqual(record.steps.flatMap((s) => s.problems), []);
  assert.equal(cove.db.tags.has(1), false);
  assert.deepEqual(cove.linked("videos", 2).sort(), [10, 11, 12]);
  assert.deepEqual(cove.linked("videos", 3).sort(), [10, 11]);
  assert.deepEqual(cove.db.segments.get(500), { id: 500, videoId: 10, startSec: 5, tagId: 2, payload: { secondaryTagIds: [3] }, sourceKey: "user" });
  assert.deepEqual(cove.db.segments.get(501).payload, { secondaryTagIds: [2, 3], note: "x" });
  // The combined name and its StashDB ID don't stay on Reverse Cowgirl.
  assert.deepEqual(cove.db.tags.get(2).aliases, []);
  assert.deepEqual(cove.db.tags.get(2).remoteIds, []);

  assert.deepEqual(await undoRun(record, { api: cove.api }), []);
  const back = [...cove.db.tags.values()].find((t) => t.name === "Reverse Cowgirl Anal");
  assert.deepEqual(back.aliases, ["RCA"]);
  assert.deepEqual(back.remoteIds, [{ endpoint: "https://stashdb.org/graphql", remoteId: "rca" }]);
  const again = JSON.stringify([[...cove.db.videos].map(([h, s]) => [h, [...s].map((t) => (t === back.id ? 1 : t)).sort()]), [...cove.db.segments.values()].map((g) => ({
    ...g, tagId: g.tagId === back.id ? 1 : g.tagId, payload: g.payload && { ...g.payload, secondaryTagIds: g.payload.secondaryTagIds?.map((t) => (t === back.id ? 1 : t)) },
  }))]);
  assert.equal(again, snapshot);
});

test("split checks: parts follow merges, and a merge into a split tag is allowed", () => {
  const tags = [T(1, "Doggy Anal"), T(2, "Doggy"), T(3, "Doggystyle"), T(4, "Anal"), T(5, "doggy anal")];
  const decisions = { 1: { action: "split", partIds: [2, 4] }, 2: { action: "merge", targetId: 3 }, 5: { action: "merge", targetId: 1 } };
  assert.deepEqual(splitParts(1, decisions), [3, 4]);
  const problems = checks(tags, decisions, groups);
  assert.equal(problems[1], undefined);
  // Merging into a tag that is split later is fine: the split moves the links on.
  assert.equal(problems[5], undefined);
  assert.match(checks(tags, { 1: { action: "split", partIds: [4] } }, groups)[1][0], /at least two/);
  assert.match(checks(tags, { 1: { action: "split", partIds: [2, 4] }, 4: { action: "delete" } }, groups)[1][0], /Anal is deleted/);
});

test("the Merge step ignores later splits and deletes, and circles can be taken back", () => {
  const tags = [T(1, "Cowgirl"), T(2, "Riding"), T(3, "Reverse Cowgirl Anal"), T(4, "rca"), T(5, "Unused")];
  // 3 is split later and 5 deleted later; merging into them is fine in this step.
  const decisions = { 3: { action: "split", partIds: [1, 2] }, 4: { action: "merge", targetId: 3 }, 5: { action: "delete" } };
  assert.deepEqual(checks(tags, decisions, groups, "merge"), {});
  // An old 1 → 2 and today's 2 → 1 go round; the old one goes, and the one just made stays.
  const loop = { 1: { action: "merge", targetId: 2, group: "positions" }, 2: { action: "merge", targetId: 1 } };
  assert.match(checks(tags, loop, groups, "merge")[1][0], /circle/);
  const fixed = breakLoops(loop, { 2: { action: "merge", targetId: 1 } });
  assert.deepEqual(fixed, { 1: { group: "positions" }, 2: { action: "merge", targetId: 1 } });
  assert.deepEqual(breakLoops(loop, {}, [1]), { 1: { action: "merge", targetId: 2, group: "positions" } });
});

test("tidy removes aliases and fixes names, and undo puts them back", async () => {
  const cove = fakeCove();
  cove.tag(1, "big  tits", { aliases: ["Big-Tits", "big_tits", "Busty"] });
  cove.tag(2, "Kissing", { aliases: ["kisses"] });
  const tags = [...cove.db.tags.values()].map((t) => ({ ...t, videos: 1, segments: 0, performers: 0, images: 0, galleries: 0 }));
  const suggestion = { action: "tidy", confidence: "high", removeAliases: { "Big-Tits": "x", big_tits: "x" }, fixName: "Big Tits" };
  const d = fromSuggestion(suggestion, null, "tidy");
  assert.deepEqual(d, { removeAliases: ["Big-Tits", "big_tits"], fixName: "Big Tits" });
  assert.equal(tabOf(tags[0], suggestion, null, "tidy"), "aliases");
  const plan = { groups, decisions: { 1: d, 2: choose("tidy", null, "tidy", { fixName: "Busty" }) } };
  assert.match(checks(tags, plan.decisions, groups, "tidy")[2][0], /already called/);
  plan.decisions[2] = choose("tidy", null, "keep");
  assert.deepEqual(checks(tags, plan.decisions, groups, "tidy"), {});
  const steps = buildSteps(plan, tags, [], "tidy");
  assert.match(describeSteps(steps), /Fix the name of 1 tag, remove 2 aliases from 1 tag/);
  const record = { id: "t", steps: [] };
  for (const step of steps) await runStep(step, { api: cove.api, record, save: async () => {}, groupIds: {} });
  assert.deepEqual(record.steps.flatMap((s) => s.problems), []);
  assert.equal(cove.db.tags.get(1).name, "Big Tits");
  assert.deepEqual(cove.db.tags.get(1).aliases, ["Busty"]);
  assert.deepEqual(await undoRun(record, { api: cove.api }), []);
  assert.equal(cove.db.tags.get(1).name, "big  tits");
  assert.deepEqual(cove.db.tags.get(1).aliases, ["Big-Tits", "big_tits", "Busty"]);
});
