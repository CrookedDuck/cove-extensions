// Tag Organizer's page logic without React: how a row reads, the review tabs and filters, the checks,
// the steps a plan turns into, and running and undoing them through Cove's API. `api(method, path, body)`
// is passed in, so the tests can run it against a fake Cove.

/** The three stages, applied one after the other: merge (and take StashDB's names), split, group. */
export const STAGES = [
  ["merge", "1. Merge"],
  ["split", "2. Split"],
  ["group", "3. Group"],
  ["tidy", "4. Tidy"],
];

/** What can be chosen for a tag in each stage. "keep" in Merge and Split means: leave it as it is there. */
export const ACTIONS = {
  merge: [["merge", "Merge into"], ["rename", "Rename"], ["keep", "Keep as it is"]],
  split: [["split", "Split into"], ["keep", "Keep as it is"]],
  group: [["keep", "Put in a group"], ["traits", "Move to performers"], ["delete", "Delete"], ["leave", "Leave as it is"]],
  tidy: [["tidy", "Tidy"], ["keep", "Keep as it is"]],
};

const GROUP_ACTIONS = new Set(["keep", "traits", "delete", "leave"]);
const without = (list, x) => (list || []).filter((y) => y !== x);
const tidy = (d) => {
  const out = Object.fromEntries(Object.entries(d).filter(([k, v]) => v !== undefined && v !== null && !(k === "skip" && v.length === 0)));
  return Object.keys(out).length ? out : null;
};

/** The choice a decision makes in a stage, or null when the stage isn't decided for the tag. */
export function choiceOf(stage, d) {
  if (!d) return null;
  if (stage === "merge") return d.action === "merge" ? "merge" : d.newName ? "rename" : d.skip?.includes("merge") ? "keep" : null;
  if (stage === "split") return d.action === "split" ? "split" : d.skip?.includes("split") ? "keep" : null;
  if (stage === "tidy") return d.removeAliases || d.fixName ? "tidy" : d.skip?.includes("tidy") ? "keep" : null;
  return GROUP_ACTIONS.has(d.action) ? d.action : null;
}

/**
 * The decision after choosing `choice` in `stage` (with `extra` such as targetId, newName, partIds or group),
 * keeping what other stages decided. A null choice takes the stage's decision back. Returns null when nothing is left.
 */
export function choose(stage, d, choice, extra = {}) {
  const cur = { ...(d || {}) };
  if (stage === "merge") {
    const base = { ...cur, skip: without(cur.skip, "merge"), targetId: undefined, newName: undefined };
    if (base.action === "merge" || base.action === "rename") base.action = undefined;
    if (choice === "merge") return tidy({ ...base, action: "merge", targetId: extra.targetId ?? cur.targetId });
    if (choice === "rename") return tidy({ ...base, action: base.action ?? "rename", newName: extra.newName ?? cur.newName ?? "" });
    if (choice === "keep") return tidy({ ...base, skip: [...base.skip, "merge"] });
    return tidy(base);
  }
  if (stage === "split") {
    const base = { ...cur, skip: without(cur.skip, "split"), partIds: undefined };
    if (base.action === "split") base.action = undefined;
    if (choice === "split") return tidy({ ...base, action: "split", partIds: extra.partIds ?? cur.partIds ?? [] });
    if (choice === "keep") return tidy({ ...base, skip: [...base.skip, "split"] });
    return tidy(base);
  }
  if (stage === "tidy") {
    const base = { ...cur, skip: without(cur.skip, "tidy"), removeAliases: undefined, fixName: undefined };
    if (choice === "tidy") {
      const removeAliases = extra.removeAliases ?? cur.removeAliases ?? [];
      const fixName = (extra.fixName !== undefined ? extra.fixName : cur.fixName) || undefined;
      return tidy({ ...base, removeAliases: removeAliases.length || !fixName ? removeAliases : undefined, fixName });
    }
    if (choice === "keep") return tidy({ ...base, skip: [...base.skip, "tidy"] });
    return tidy(base);
  }
  const base = { ...cur, group: undefined, parentIds: undefined, traitTarget: undefined };
  if (GROUP_ACTIONS.has(base.action)) base.action = cur.newName ? "rename" : undefined;
  if (!choice) return tidy(base);
  const next = { ...base, action: choice, ...extra };
  if (choice === "keep" || choice === "traits") next.group = extra.group ?? cur.group;
  if (choice === "keep") next.parentIds = extra.parentIds ?? cur.parentIds;
  if (choice === "traits") next.traitTarget = extra.traitTarget ?? cur.traitTarget ?? "one-female";
  return tidy(next);
}

export const TRAIT_TARGETS = [
  ["one-female", "The woman, when there is one"],
  ["one-male", "The man, when there is one"],
  ["female", "Every female performer"],
  ["male", "Every male performer"],
  ["all", "Every performer"],
  ["single", "Only videos with one performer"],
];

export const SOURCES = [["stashdb", "StashDB"], ["scraper", "Scraper"], ["own", "Own"]];

export const USES = [
  ["0", "Unused", (n) => n === 0],
  ["1-3", "1–3", (n) => n >= 1 && n <= 3],
  ["4-20", "4–20", (n) => n >= 4 && n <= 20],
  ["21+", "More than 20", (n) => n > 20],
];

export const TABS = {
  merge: [["suggested", "Suggested"], ["renames", "StashDB names"], ["decided", "Decided"], ["all", "All"]],
  split: [["suggested", "Suggested"], ["decided", "Decided"], ["all", "All"]],
  tidy: [["aliases", "Aliases"], ["names", "Names"], ["decided", "Decided"], ["all", "All"]],
  group: [["review", "Needs a decision"], ["suggested", "Suggested"], ["traits", "Performer traits"], ["delete", "Delete"], ["decided", "Decided"], ["all", "All"]],
};

export const MAX_DEPTH = 3;

const API = "/api/extensions/io.github.crookedduck.tag-organizer";

export const plural = (n, word, many) => `${Number(n).toLocaleString("en-US")} ${n === 1 ? word : many || word + "s"}`;

export const uses = (tag) => (tag.videos || 0) + (tag.segments || 0) + (tag.performers || 0) + (tag.images || 0) + (tag.galleries || 0);

/** The decision Accept makes from a stage's suggestion, keeping what other stages decided. */
export function fromSuggestion(suggestion, decision, stage = "group") {
  if (stage === "merge") {
    if (suggestion?.action === "merge") return choose("merge", decision, "merge", { targetId: suggestion.targetId });
    if (suggestion?.action === "rename") return choose("merge", decision, "rename", { newName: suggestion.newName });
    return choose("merge", decision, "keep");
  }
  if (stage === "tidy") {
    return suggestion?.action === "tidy"
      ? choose("tidy", decision, "tidy", { removeAliases: Object.keys(suggestion.removeAliases || {}), fixName: suggestion.fixName ?? undefined })
      : choose("tidy", decision, "keep");
  }
  if (stage === "split") {
    return suggestion?.action === "split" ? choose("split", decision, "split", { partIds: [...suggestion.partIds] }) : choose("split", decision, "keep");
  }
  if (!suggestion || suggestion.action === "leave" || (suggestion.action === "keep" && !suggestion.group)) return choose("group", decision, "leave");
  return choose("group", decision, suggestion.action, suggestion.group ? { group: suggestion.group } : {});
}

/** Whether a tag shows in a stage at all: the Group stage leaves out tags that merge or split away. */
export function inStage(stage, decision) {
  if (stage === "tidy") return !["merge", "split", "delete"].includes(decision?.action);
  return stage !== "group" || (decision?.action !== "merge" && decision?.action !== "split");
}

/** Which tab of its stage a tag is in. A tag decided in the stage is only in Decided (and All). */
export function tabOf(tag, suggestion, decision, stage = "group") {
  if (choiceOf(stage, decision)) return "decided";
  const s = suggestion || { action: "leave", confidence: "none" };
  if (stage === "merge") return s.action === "rename" ? "renames" : s.action === "merge" ? "suggested" : null;
  if (stage === "split") return s.action === "split" ? "suggested" : null;
  if (stage === "tidy") return s.action !== "tidy" ? null : s.removeAliases ? "aliases" : "names";
  if (s.action === "traits") return "traits";
  if (s.action === "delete") return "delete";
  if (s.confidence === "high" || s.confidence === "medium") return "suggested";
  return "review";
}

export function tabCounts(tags, suggestions, decisions, stage = "group") {
  const counts = Object.fromEntries(TABS[stage].map(([key]) => [key, 0]));
  for (const tag of tags) {
    if (!inStage(stage, decisions[tag.id])) continue;
    const tab = tabOf(tag, suggestions[tag.id], decisions[tag.id], stage);
    if (tab) counts[tab] += 1;
    counts.all += 1;
  }
  return counts;
}

const fold = (text) => String(text || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase();

export function matches(tag, suggestion, decision, filter, stage = "group") {
  if (!inStage(stage, decision)) return false;
  if (filter.tab && filter.tab !== "all" && tabOf(tag, suggestion, decision, stage) !== filter.tab) return false;
  if (filter.source && tag.source !== filter.source) return false;
  if (filter.uses) {
    const bucket = USES.find(([key]) => key === filter.uses);
    if (bucket && !bucket[2](uses(tag))) return false;
  }
  if (filter.confidence && (suggestion?.confidence || "none") !== filter.confidence) return false;
  if (filter.group) {
    const group = decision?.group ?? suggestion?.group ?? null;
    if (filter.group === "-" ? group != null : group !== filter.group) return false;
  }
  if (filter.search) {
    const q = fold(filter.search.trim());
    if (q && !fold(tag.name).includes(q) && !(tag.aliases || []).some((a) => fold(a).includes(q))) return false;
  }
  return true;
}

/** The tag a merge really ends in, following merges into tags that merge further. Null on a loop. */
export function finalTarget(id, decisions) {
  const seen = new Set([id]);
  let current = decisions[id]?.targetId;
  while (current != null) {
    if (seen.has(current)) return null;
    seen.add(current);
    const next = decisions[current];
    if (next?.action !== "merge") return current;
    current = next.targetId;
  }
  return null;
}

/**
 * Takes back merges that go round in a circle (A into B and B into A, often a decision saved before the
 * suggestions changed): in each circle, the merge that differs from today's suggestion goes, never `keepIds`'.
 */
export function breakLoops(decisions, mergeSuggestions = {}, keepIds = []) {
  const next = { ...decisions };
  const keep = new Set(keepIds);
  for (let round = 0; round < 1000; round++) {
    let fixed = false;
    for (const id of Object.keys(next).map(Number)) {
      if (next[id]?.action !== "merge" || next[id].targetId == null || finalTarget(id, next) != null) continue;
      const path = [];
      let cur = id;
      while (next[cur]?.action === "merge" && next[cur].targetId != null && !path.includes(cur)) { path.push(cur); cur = next[cur].targetId; }
      if (!path.includes(cur)) continue;
      const circle = path.slice(path.indexOf(cur));
      const victim = circle.find((m) => !keep.has(m) && mergeSuggestions[m]?.targetId !== next[m].targetId)
        ?? circle.find((m) => !keep.has(m)) ?? circle[0];
      const left = choose("merge", next[victim], null);
      if (left) next[victim] = left; else delete next[victim];
      fixed = true;
      break;
    }
    if (!fixed) break;
  }
  return next;
}

/** A split's parts as they end up: a part that merges stands for the tag it merges into. */
export function splitParts(id, decisions) {
  const out = [];
  for (const p of decisions[id]?.partIds || []) {
    const end = decisions[p]?.action === "merge" ? finalTarget(p, decisions) : p;
    if (end != null && !out.includes(end)) out.push(end);
  }
  return out;
}


/**
 * The problems that block Apply, by tag ID: a name or alias another tag has, a loop in the parents,
 * more than three levels, a merge into a tag that is deleted or loops, a group the plan lacks.
 */
export function checks(tags, decisions, groups, stage) {
  const here = (s) => !stage || stage === s;
  const problems = {};
  const add = (id, text) => (problems[id] ||= []).push(text);
  const byId = new Map(tags.map((t) => [t.id, t]));
  const groupKeys = new Set(groups.map((g) => g.key));
  // Tags that give up their names: in the Merge step only merged tags, since splits and deletes come later.
  const merged = (id) => (stage === "merge" ? ["merge"] : ["merge", "delete", "split"]).includes(decisions[id]?.action);

  // A new name may not be a name or alias of another tag that stays (merged and deleted tags give theirs up).
  const taken = new Map();
  for (const tag of tags) {
    if (merged(tag.id)) continue;
    for (const n of [tag.name, ...(tag.aliases || [])]) taken.set(fold(n).trim(), tag.id);
  }
  for (const tag of tags) {
    if (!here("merge")) break;
    const d = decisions[tag.id];
    const name = d && !merged(tag.id) ? d.newName?.trim() : "";
    if (d?.newName !== undefined && !merged(tag.id) && !name) add(tag.id, "Type the new name.");
    if (!name) continue;
    const other = taken.get(fold(name));
    if (other != null && other !== tag.id) add(tag.id, `${byId.get(other)?.name} is already called or aliased “${name}”.`);
  }

  const parentsOf = (id) => decisions[id]?.parentIds ?? byId.get(id)?.parentIds ?? [];
  for (const [rawId, decision] of Object.entries(decisions)) {
    const id = Number(rawId);
    if (!byId.has(id)) continue;
    if (here("group") && decision.group && !groupKeys.has(decision.group)) add(id, "Its group isn't in the plan any more.");
    if (here("group") && (decision.action === "keep" || decision.action === "traits") && !decision.group) add(id, "Pick a group.");
    if (here("merge") && decision.action === "merge") {
      if (decision.targetId == null || !byId.has(decision.targetId)) add(id, "Pick the tag to merge into.");
      else if (decision.targetId === id) add(id, "A tag can't merge into itself.");
      else {
        const end = finalTarget(id, decisions);
        // Merging into a tag that is split or deleted later is fine: the split moves the links on, and a
        // tag in use isn't deleted.
        if (end == null) add(id, "These merges go round in a circle.");
      }
    }
    if (here("tidy") && decision.fixName !== undefined && !merged(id)) {
      const name = String(decision.fixName || "").trim();
      const other = name ? tags.find((t) => t.id !== id && !merged(t.id) && [t.name, ...(t.aliases || [])].some((n) => fold(n).trim() === fold(name))) : null;
      if (!name) add(id, "Type the name.");
      else if (other) add(id, `${other.name} is already called or aliased “${name}”.`);
    }
    if (here("split") && decision.action === "split") {
      const raw = decision.partIds || [];
      const parts = splitParts(id, decisions);
      if (raw.some((p) => !byId.has(p))) add(id, "One of its parts no longer exists.");
      else if (raw.length < 2 || parts.length < 2) add(id, "Pick at least two tags to split it into.");
      else if (parts.includes(id)) add(id, "A tag can't be split into itself.");
      else if (raw.some((p) => decisions[p]?.action === "merge" && finalTarget(p, decisions) == null)) add(id, "One of its parts merges in a circle.");
      for (const p of parts) {
        if (p === id) continue;
        const a = decisions[p]?.action;
        if (a === "delete") add(id, `Its part ${byId.get(p)?.name} is deleted.`);
        if (a === "split") add(id, `Its part ${byId.get(p)?.name} is split too; pick its parts instead.`);
      }
    }
    if (here("group") && decision.parentIds && !merged(id)) {
      for (const p of decision.parentIds) if (merged(p)) add(id, `Its parent ${byId.get(p)?.name ?? p} is merged or deleted.`);
      // Walk up: a loop, or too many levels.
      const depth = (start) => {
        let level = 0;
        let frontier = [start];
        const seen = new Set();
        while (frontier.length && level <= 10) {
          const next = [];
          for (const t of frontier) for (const p of parentsOf(t)) {
            if (p === start) return Infinity;
            if (!seen.has(p)) { seen.add(p); next.push(p); }
          }
          if (!next.length) break;
          level += 1;
          frontier = next;
        }
        return level;
      };
      const d = depth(id);
      if (d === Infinity) add(id, "Its parents go round in a circle.");
      else if (d >= MAX_DEPTH) add(id, `It sits ${d + 1} levels deep; keep it to ${MAX_DEPTH}.`);
    }
  }
  return problems;
}

const sameSet = (a, b) => a.length === b.length && [...a].sort().join() === [...b].sort().join();

/**
 * The steps Apply runs, in order, each with the rows it changes. `coveGroups` are Cove's tag groups
 * ({id, name}); a plan group reuses its ExistingGroupId, else a Cove group of the same name, else it is created.
 */
export const STAGE_STEPS = {
  merge: ["merge", "rename"],
  split: ["split"],
  group: ["groups", "regroup", "reparent", "length", "traits", "delete"],
  tidy: ["fixname", "aliases"],
};

export function buildSteps(plan, tags, coveGroups, stage) {
  const all = allSteps(plan, tags, coveGroups);
  const order = stage ? STAGE_STEPS[stage] : [...STAGE_STEPS.merge, ...STAGE_STEPS.split, ...STAGE_STEPS.group, ...STAGE_STEPS.tidy];
  return order.map((kind) => all.find((s) => s.kind === kind));
}

function allSteps(plan, tags, coveGroups) {
  const decisions = plan.decisions || {};
  const byId = new Map(tags.map((t) => [t.id, t]));
  const decided = Object.entries(decisions)
    .map(([id, d]) => [byId.get(Number(id)), d])
    .filter(([tag, d]) => tag && d.action && d.action !== "leave");

  const coveByName = new Map(coveGroups.map((g) => [fold(g.name), g]));
  const usedGroups = new Set(decided.filter(([, d]) => d.group && (d.action === "keep" || d.action === "traits")).map(([, d]) => d.group));
  const groupTarget = {};
  const create = [];
  for (const group of plan.groups) {
    if (!usedGroups.has(group.key)) continue;
    const existing = group.existingGroupId != null ? coveGroups.find((g) => g.id === group.existingGroupId) : coveByName.get(fold(group.name));
    if (existing) groupTarget[group.key] = existing.id;
    else create.push(group);
  }

  const steps = [];
  steps.push({ kind: "groups", title: "Create the groups", items: create.map((g) => ({ key: g.key, name: g.name, color: g.color, description: g.description, sortOrder: plan.groups.indexOf(g) })) });

  const regroup = [];
  const reparent = [];
  for (const [tag, d] of decided) {
    if ((d.action === "keep" || d.action === "traits") && d.group) {
      const target = groupTarget[d.group];
      if (target == null || target !== tag.groupId) regroup.push({ tagId: tag.id, name: tag.name, group: d.group, groupId: target ?? null, before: tag.groupId ?? null });
    }
    if (d.action === "keep" && d.parentIds && !sameSet(d.parentIds, tag.parentIds || [])) {
      reparent.push({ tagId: tag.id, name: tag.name, parentIds: d.parentIds, before: tag.parentIds || [] });
    }
  }
  steps.push({ kind: "regroup", title: "Set groups", items: regroup });
  steps.push({ kind: "reparent", title: "Set parents", items: reparent });

  // After the merges, so a tag can take the name of one merged into it (StashDB's spelling).
  const renames = Object.entries(decisions)
    .map(([id, d]) => [byId.get(Number(id)), d])
    .filter(([tag, d]) => tag && d.action !== "merge" && d.action !== "split" && d.action !== "delete" && d.newName?.trim() && d.newName.trim() !== tag.name)
    .map(([tag, d]) => ({ tagId: tag.id, name: tag.name, newName: d.newName.trim(), aliases: tag.aliases || [] }));
  steps.push({ kind: "rename", title: "Rename, keeping the old name as an alias", items: renames });

  const merges = new Map();
  for (const [tag, d] of decided) {
    if (d.action !== "merge") continue;
    const end = finalTarget(tag.id, decisions);
    if (end == null) continue;
    if (!merges.has(end)) merges.set(end, { targetId: end, name: byId.get(end)?.name, sources: [] });
    merges.get(end).sources.push({ tagId: tag.id, name: tag.name, videos: tag.videos });
  }
  steps.push({ kind: "merge", title: "Merge", items: [...merges.values()] });

  // A split puts its parts where the tag was, then merges the tag into its main part, which a segment keeps
  // as its tag (the first part in Acts, then Positions); the other parts go on the segment as extra tags.
  const segmentOrder = plan.segmentGroups || [];
  const splits = [];
  for (const [tag, d] of decided) {
    if (d.action !== "split") continue;
    const parts = splitParts(tag.id, decisions).filter((p) => p !== tag.id && byId.has(p));
    if (parts.length < 2) continue;
    const rank = (p) => {
      const g = decisions[p]?.group;
      const i = g ? segmentOrder.indexOf(g) : -1;
      return i < 0 ? segmentOrder.length : i;
    };
    const primaryId = [...parts].sort((a, b) => rank(a) - rank(b) || parts.indexOf(a) - parts.indexOf(b))[0];
    splits.push({ tagId: tag.id, name: tag.name, primaryId, otherIds: parts.filter((p) => p !== primaryId), parts: parts.map((p) => byId.get(p).name), videos: tag.videos, segments: tag.segments });
  }
  steps.push({ kind: "split", title: "Split combined tags", items: splits });

  const segmentGroups = new Set(plan.segmentGroups || []);
  const lengths = decided
    .filter(([tag, d]) => d.action === "keep" && segmentGroups.has(d.group) && tag.minOccurrenceSec == null && plan.minSegmentSec > 0)
    .map(([tag]) => ({ tagId: tag.id, name: tag.name, seconds: plan.minSegmentSec }));
  steps.push({ kind: "length", title: `Minimum segment length (${plan.minSegmentSec} s)`, items: lengths });

  const traits = decided.filter(([tag, d]) => d.action === "traits" && tag.videos > 0)
    .map(([tag, d]) => ({ tagId: tag.id, name: tag.name, target: d.traitTarget || "one-female", videos: tag.videos }));
  steps.push({ kind: "traits", title: "Move performer traits", items: traits });

  // Tidy: fixed names (spacing and capitals, so the old name isn't kept as an alias) and aliases to remove.
  const stays = Object.entries(decisions).map(([id, d]) => [byId.get(Number(id)), d])
    .filter(([tag, d]) => tag && !["merge", "split", "delete"].includes(d.action));
  steps.push({ kind: "fixname", title: "Fix names", items: stays
    .filter(([tag, d]) => d.fixName?.trim() && d.fixName.trim() !== tag.name)
    .map(([tag, d]) => ({ tagId: tag.id, name: tag.name, newName: d.fixName.trim() })) });
  steps.push({ kind: "aliases", title: "Remove aliases", items: stays
    .map(([tag, d]) => [tag, (d.removeAliases || []).filter((a) => (tag.aliases || []).includes(a))])
    .filter(([, remove]) => remove.length)
    .map(([tag, remove]) => ({ tagId: tag.id, name: tag.name, remove })) });

  const deletes = decided.filter(([, d]) => d.action === "delete").map(([tag]) => ({ tagId: tag.id, name: tag.name, uses: uses(tag) }));
  steps.push({ kind: "delete", title: "Delete unused tags", items: deletes });

  return steps;
}

export function describeSteps(steps) {
  const n = Object.fromEntries(["groups", "regroup", "reparent", "rename", "merge", "split", "length", "traits", "delete", "fixname", "aliases"].map((k) => [k, []]));
  for (const s of steps) n[s.kind] = s.items;
  const parts = [];
  if (n.merge.length) parts.push(`merge ${plural(n.merge.reduce((a, m) => a + m.sources.length, 0), "tag")} into ${n.merge.length}`);
  if (n.rename.length) parts.push(`rename ${plural(n.rename.length, "tag")}`);
  if (n.split.length) parts.push(`split ${plural(n.split.length, "tag")} into their parts`);
  if (n.groups.length) parts.push(`create ${plural(n.groups.length, "group")}`);
  if (n.regroup.length) parts.push(`set the group of ${plural(n.regroup.length, "tag")}`);
  if (n.reparent.length) parts.push(`set the parents of ${plural(n.reparent.length, "tag")}`);
  if (n.length.length) parts.push(`set a minimum segment length on ${plural(n.length.length, "tag")}`);
  if (n.traits.length) parts.push(`move ${plural(n.traits.length, "trait")} to performers`);
  if (n.delete.length) parts.push(`delete ${plural(n.delete.length, "tag")}`);
  if (n.fixname.length) parts.push(`fix the name of ${plural(n.fixname.length, "tag")}`);
  if (n.aliases.length) parts.push(`remove ${plural(n.aliases.reduce((a, i) => a + i.remove.length, 0), "alias", "aliases")} from ${plural(n.aliases.length, "tag")}`);
  if (!parts.length) return "Nothing to apply yet. Decide some tags above first.";
  const text = parts.join(", ");
  return text[0].toUpperCase() + text.slice(1) + ".";
}

const BATCH = 100;
const chunks = (list, size = BATCH) => {
  const out = [];
  for (let i = 0; i < list.length; i += size) out.push(list.slice(i, i + size));
  return out;
};

async function bulk(api, entity, ids, tagId, mode) {
  for (const part of chunks(ids, 500)) {
    if (part.length) await api("POST", `/api/${entity}/bulk`, { ids: part, tagIds: [tagId], tagMode: mode });
  }
}

/**
 * Runs one step. Every change is written into `record` before the next one starts, and `save(record)` is
 * called after each batch, so a stop or an error still leaves an Undo for what was done.
 * `progress(done, total)` reports the step's progress; `stopped()` ends it early.
 */
export async function runStep(step, { api, record, save, progress = () => {}, stopped = () => false, groupIds = {} }) {
  const total = step.items.length;
  const out = { kind: step.kind, title: step.title, done: [], problems: [] };
  record.steps.push(out);
  let done = 0;
  const tick = async () => { done += 1; progress(done, total); };

  if (step.kind === "groups") {
    for (const g of step.items) {
      if (stopped()) break;
      try {
        const created = await api("POST", "/api/taggroups", { name: g.name, color: g.color || null, description: g.description || null, sortOrder: g.sortOrder });
        groupIds[g.key] = created.id;
        out.done.push({ key: g.key, groupId: created.id, name: g.name });
      } catch (e) { out.problems.push(`${g.name}: ${e.message}`); }
      await tick();
    }
  } else if (step.kind === "regroup") {
    // One bulk call per group and batch of 100 tags.
    const byGroup = new Map();
    for (const item of step.items) {
      const id = item.groupId ?? groupIds[item.group];
      if (id == null) { out.problems.push(`${item.name}: its group wasn't created.`); await tick(); continue; }
      if (!byGroup.has(id)) byGroup.set(id, []);
      byGroup.get(id).push(item);
    }
    for (const [groupId, items] of byGroup) for (const part of chunks(items)) {
      if (stopped()) break;
      try {
        await api("POST", "/api/tags/bulk", { ids: part.map((i) => i.tagId), tagGroupId: groupId });
        out.done.push(...part.map((i) => ({ tagId: i.tagId, groupId, before: i.before })));
      } catch (e) { out.problems.push(`${part.length} tags: ${e.message}`); }
      for (let i = 0; i < part.length; i++) await tick();
      await save(record);
    }
  } else if (step.kind === "reparent") {
    for (const item of step.items) {
      if (stopped()) break;
      try {
        await api("PUT", `/api/tags/${item.tagId}`, { parentIds: item.parentIds });
        out.done.push({ tagId: item.tagId, before: item.before });
      } catch (e) { out.problems.push(`${item.name}: ${e.message}`); }
      await tick();
      if (done % 20 === 0) await save(record);
    }
  } else if (step.kind === "rename") {
    for (const item of step.items) {
      if (stopped()) break;
      try {
        // Read the tag first: a merge just before may have given it aliases, one of them perhaps the new name.
        const current = await api("GET", `/api/tags/${item.tagId}`);
        const had = current.aliases || item.aliases;
        const caseOnly = fold(item.name) === fold(item.newName);
        const aliases = [...had.filter((a) => fold(a) !== fold(item.newName)), ...(caseOnly ? [] : [item.name])];
        await api("PUT", `/api/tags/${item.tagId}`, { name: item.newName, aliases });
        out.done.push({ tagId: item.tagId, name: item.name, aliases: had });
      } catch (e) { out.problems.push(`${item.name}: ${e.message}`); }
      await tick();
      if (done % 20 === 0) await save(record);
    }
  } else if (step.kind === "merge") {
    for (const item of step.items) {
      if (stopped()) break;
      const ids = item.sources.map((s) => s.tagId);
      try {
        const { tags: snaps } = await api("POST", `${API}/snapshot`, { ids: [...ids, item.targetId] });
        const target = snaps.find((s) => s.id === item.targetId);
        const sources = snaps.filter((s) => s.id !== item.targetId);
        // Saved before the merge, so Undo can make the merged tags again even if the merge is the last thing that happens.
        const entry = { targetId: item.targetId, target, sources, merged: false };
        out.done.push(entry);
        await save(record);
        await api("POST", "/api/tags/merge", { targetId: item.targetId, sourceIds: ids });
        entry.merged = true;
      } catch (e) { out.problems.push(`${item.sources.map((s) => s.name).join(", ")} into ${item.name}: ${e.message}`); }
      await tick();
      await save(record);
    }
  } else if (step.kind === "split") {
    for (const item of step.items) {
      if (stopped()) break;
      const partIds = [item.primaryId, ...item.otherIds];
      try {
        const { tags: snaps } = await api("POST", `${API}/snapshot`, { ids: [item.tagId, ...partIds] });
        const source = snaps.find((s) => s.id === item.tagId);
        const primary = snaps.find((s) => s.id === item.primaryId);
        if (!source) throw new Error("it no longer exists");
        if (!primary || snaps.length < partIds.length + 1) throw new Error("one of its parts no longer exists");
        const { segments } = await api("POST", `${API}/segments`, { ids: [item.tagId] });
        // Saved before anything changes, so Undo can take back whatever part of the split was done.
        const entry = { tagId: item.tagId, name: item.name, primaryId: item.primaryId, otherIds: item.otherIds, source, primary, segments, added: {}, segmentsDone: [], merged: false };
        out.done.push(entry);
        await save(record);

        for (const other of item.otherIds) {
          const had = snaps.find((s) => s.id === other);
          entry.added[other] = {};
          for (const kind of ["videos", "performers", "images", "galleries"]) {
            const have = new Set(had[kind]);
            const ids = source[kind].filter((x) => !have.has(x));
            entry.added[other][kind] = ids;
            await bulk(api, kind, ids, other, "add");
          }
          await save(record);
        }

        for (const segment of segments) {
          const tagId = segment.tagId === item.tagId ? item.primaryId : segment.tagId;
          const extra = segmentExtras(segment.payload).filter((t) => t !== item.tagId);
          if (segment.tagId !== item.tagId) extra.push(item.primaryId);
          extra.push(...item.otherIds);
          await putSegment(api, segment, tagId, [...new Set(extra)].filter((t) => t !== tagId));
          entry.segmentsDone.push(segment.id);
          if (entry.segmentsDone.length % 50 === 0) await save(record);
        }
        const other = source.segments.length - segments.filter((s) => s.tagId === item.tagId).length;
        if (other > 0) out.problems.push(`${item.name}: ${plural(other, "image or audio segment")} get only ${byId(snaps, item.primaryId)}.`);
        await save(record);

        await api("POST", "/api/tags/merge", { targetId: item.primaryId, sourceIds: [item.tagId] });
        entry.merged = true;
        await save(record);
        // A merge gives the main part the combined tag's names, remote IDs, parents and children; a split doesn't.
        await api("PUT", `/api/tags/${item.primaryId}`, {
          aliases: primary.aliases, remoteIds: primary.remoteIds.map((r) => ({ endpoint: r.endpoint, remoteId: r.remoteId })),
          parentIds: primary.parentIds, childIds: primary.childIds,
        });
      } catch (e) { out.problems.push(`${item.name} into ${item.parts.join(", ")}: ${e.message}`); }
      await tick();
      await save(record);
    }
  } else if (step.kind === "fixname") {
    for (const item of step.items) {
      if (stopped()) break;
      try {
        const current = await api("GET", `/api/tags/${item.tagId}`);
        const had = current.aliases || [];
        // Only spacing or capitals changed: Cove ignores case, so the old name needn't stay as an alias.
        const same = fold(item.name).replace(/\s+/g, " ").trim() === fold(item.newName).replace(/\s+/g, " ").trim();
        const aliases = same ? had.filter((a) => fold(a) !== fold(item.newName)) : [...had.filter((a) => fold(a) !== fold(item.newName)), item.name];
        await api("PUT", `/api/tags/${item.tagId}`, { name: item.newName, aliases });
        out.done.push({ tagId: item.tagId, name: current.name ?? item.name, aliases: had });
      } catch (e) { out.problems.push(`${item.name}: ${e.message}`); }
      await tick();
      if (done % 20 === 0) await save(record);
    }
  } else if (step.kind === "aliases") {
    for (const item of step.items) {
      if (stopped()) break;
      try {
        const current = await api("GET", `/api/tags/${item.tagId}`);
        const had = current.aliases || [];
        const drop = new Set(item.remove.map(fold));
        await api("PUT", `/api/tags/${item.tagId}`, { aliases: had.filter((a) => !drop.has(fold(a))) });
        out.done.push({ tagId: item.tagId, name: item.name, aliases: had });
      } catch (e) { out.problems.push(`${item.name}: ${e.message}`); }
      await tick();
      if (done % 20 === 0) await save(record);
    }
  } else if (step.kind === "length") {
    for (const part of chunks(step.items)) {
      if (stopped()) break;
      try {
        await api("POST", "/api/tags/bulk", { ids: part.map((i) => i.tagId), minOccurrenceSec: part[0].seconds });
        out.done.push(...part.map((i) => ({ tagId: i.tagId })));
      } catch (e) { out.problems.push(`${part.length} tags: ${e.message}`); }
      for (let i = 0; i < part.length; i++) await tick();
      await save(record);
    }
  } else if (step.kind === "traits") {
    for (const item of step.items) {
      if (stopped()) break;
      try {
        const move = await api("POST", `${API}/traits`, { tagId: item.tagId, target: item.target });
        const entry = { tagId: item.tagId, name: item.name, addPerformers: move.addPerformers, removeVideos: [], skippedVideos: move.skippedVideos };
        out.done.push(entry);
        await bulk(api, "performers", move.addPerformers, item.tagId, "add");
        await save(record);
        await bulk(api, "videos", move.removeVideos, item.tagId, "remove");
        entry.removeVideos = move.removeVideos;
        if (move.skippedVideos) out.problems.push(`${item.name}: stays on ${plural(move.skippedVideos, "video")} where no performer fits.`);
      } catch (e) { out.problems.push(`${item.name}: ${e.message}`); }
      await tick();
      await save(record);
    }
  } else if (step.kind === "delete") {
    for (const part of chunks(step.items, 50)) {
      if (stopped()) break;
      try {
        const { tags: snaps } = await api("POST", `${API}/snapshot`, { ids: part.map((i) => i.tagId) });
        for (const snap of snaps) {
          const used = snap.videos.length + snap.performers.length + snap.images.length + snap.galleries.length + snap.segments.length;
          if (used > 0) { out.problems.push(`${snap.name} is in use again, so it was kept.`); continue; }
          try {
            await api("DELETE", `/api/tags/${snap.id}`);
            out.done.push({ snapshot: snap });
          } catch (e) { out.problems.push(`${snap.name}: ${e.message}`); }
        }
      } catch (e) { out.problems.push(`${part.length} tags: ${e.message}`); }
      for (let i = 0; i < part.length; i++) await tick();
      await save(record);
    }
  }
  return out;
}

const byId = (snaps, id) => snaps.find((s) => s.id === id)?.name ?? id;

/** The extra tags a segment carries in payload.secondaryTagIds. */
export function segmentExtras(payload) {
  const list = payload && typeof payload === "object" ? payload.secondaryTagIds : null;
  return Array.isArray(list) ? list.filter((x) => Number.isInteger(x)) : [];
}

/** Saves a segment through Cove's segment update, which takes every field, with a new tag and extra tags. */
async function putSegment(api, segment, tagId, extras) {
  const payload = { ...(segment.payload && typeof segment.payload === "object" ? segment.payload : {}) };
  if (extras.length) payload.secondaryTagIds = extras;
  else delete payload.secondaryTagIds;
  await api("PUT", `/api/videos/${segment.videoId}/segments/${segment.id}`, {
    startSec: segment.startSec, endSec: segment.endSec ?? null, tagId, kind: segment.kind ?? null, refId: segment.refId ?? null,
    payload: Object.keys(payload).length ? payload : null, sourceKey: segment.sourceKey, sourceRunId: segment.sourceRunId ?? null,
    confidence: segment.confidence ?? null, title: segment.title ?? null, colorHint: segment.colorHint ?? null,
  });
}

/** Makes a merged or deleted tag again from its snapshot. Returns the new tag's ID. */
async function recreate(api, snap) {
  const created = await api("POST", "/api/tags", {
    name: snap.name,
    description: snap.description || null,
    favorite: false,
    aliases: snap.aliases,
    parentIds: snap.parentIds,
    childIds: snap.childIds,
    tagGroupId: snap.groupId ?? null,
    minOccurrenceSec: snap.minOccurrenceSec ?? null,
    remoteIds: (snap.remoteIds || []).map((r) => ({ endpoint: r.endpoint, remoteId: r.remoteId })),
  });
  return created.id;
}

/**
 * Takes a run back, newest step first. Returns problems that couldn't be undone (a tag deleted since,
 * a name taken since). Links made after the run, and segments that moved in a merge, stay as they are.
 */
export async function undoRun(record, { api, progress = () => {} }) {
  const problems = [];
  const steps = [...record.steps].reverse();
  const total = steps.reduce((a, s) => a + s.done.length, 0);
  let done = 0;
  const tick = () => progress(++done, total);
  const attempt = async (what, fn) => { try { await fn(); } catch (e) { problems.push(`${what}: ${e.message}`); } };

  for (const step of steps) {
    const items = [...step.done].reverse();
    if (step.kind === "delete") {
      for (const { snapshot } of items) { await attempt(snapshot.name, () => recreate(api, snapshot)); tick(); }
    } else if (step.kind === "traits") {
      for (const item of items) {
        await attempt(item.name, async () => {
          await bulk(api, "videos", item.removeVideos, item.tagId, "add");
          await bulk(api, "performers", item.addPerformers, item.tagId, "remove");
        });
        tick();
      }
    } else if (step.kind === "split") {
      for (const entry of items) {
        await attempt(entry.name, async () => {
          let sourceId = entry.tagId;
          if (entry.merged) {
            sourceId = await recreate(api, entry.source);
            for (const kind of ["videos", "performers", "images", "galleries"]) {
              const before = new Set(entry.primary[kind]);
              await bulk(api, kind, entry.source[kind], sourceId, "add");
              await bulk(api, kind, entry.source[kind].filter((x) => !before.has(x)), entry.primaryId, "remove");
            }
          }
          for (const [other, kinds] of Object.entries(entry.added)) {
            for (const [kind, ids] of Object.entries(kinds)) await bulk(api, kind, ids, Number(other), "remove");
          }
          const done = new Set(entry.segmentsDone);
          const map = (t) => (t === entry.tagId ? sourceId : t);
          for (const segment of entry.segments) {
            if (!done.has(segment.id)) continue;
            await putSegment(api, segment, segment.tagId == null ? null : map(segment.tagId), segmentExtras(segment.payload).map(map));
          }
        });
        tick();
      }
    } else if (step.kind === "length") {
      for (const item of items) { await attempt(`Tag ${item.tagId}`, () => api("PUT", `/api/tags/${item.tagId}`, { clearFields: ["minOccurrenceSec"] })); tick(); }
    } else if (step.kind === "merge") {
      for (const entry of items) {
        if (!entry.merged) { tick(); continue; }
        await attempt(`${entry.sources.map((s) => s.name).join(", ")}`, async () => {
          // The surviving tag took the merged names as aliases, and their remote IDs: give those back first.
          const current = await api("GET", `/api/tags/${entry.targetId}`);
          const give = new Set(entry.sources.flatMap((s) => [s.name, ...s.aliases]).map(fold));
          const keepAliases = (current.aliases || []).filter((a) => !give.has(fold(a)) || entry.target.aliases.some((t) => fold(t) === fold(a)));
          const sourceRemote = new Set(entry.sources.flatMap((s) => s.remoteIds.map((r) => `${r.endpoint}|${r.remoteId}`)));
          const remoteIds = (current.remoteIds || []).filter((r) => !sourceRemote.has(`${r.endpoint}|${r.remoteId}`));
          await api("PUT", `/api/tags/${entry.targetId}`, { aliases: keepAliases, remoteIds });
          const had = {
            videos: new Set(entry.target.videos), performers: new Set(entry.target.performers),
            images: new Set(entry.target.images), galleries: new Set(entry.target.galleries),
          };
          for (const snap of entry.sources) {
            const id = await recreate(api, snap);
            for (const kind of ["videos", "performers", "images", "galleries"]) {
              await bulk(api, kind, snap[kind], id, "add");
              await bulk(api, kind, snap[kind].filter((x) => !had[kind].has(x)), entry.targetId, "remove");
            }
            if (snap.segments.length) problems.push(`${plural(snap.segments.length, "segment")} of ${snap.name} stay on ${entry.target.name}.`);
          }
        });
        tick();
      }
    } else if (step.kind === "fixname") {
      for (const item of items) { await attempt(item.name, () => api("PUT", `/api/tags/${item.tagId}`, { name: item.name, aliases: item.aliases })); tick(); }
    } else if (step.kind === "aliases") {
      for (const item of items) { await attempt(item.name, () => api("PUT", `/api/tags/${item.tagId}`, { aliases: item.aliases })); tick(); }
    } else if (step.kind === "rename") {
      for (const item of items) { await attempt(item.name, () => api("PUT", `/api/tags/${item.tagId}`, { name: item.name, aliases: item.aliases })); tick(); }
    } else if (step.kind === "reparent") {
      for (const item of items) { await attempt(`Tag ${item.tagId}`, () => api("PUT", `/api/tags/${item.tagId}`, { parentIds: item.before })); tick(); }
    } else if (step.kind === "regroup") {
      const byBefore = new Map();
      for (const item of items) {
        const k = item.before ?? "none";
        if (!byBefore.has(k)) byBefore.set(k, []);
        byBefore.get(k).push(item.tagId);
      }
      for (const [before, ids] of byBefore) for (const part of chunks(ids)) {
        await attempt(plural(part.length, "tag"), () => api("POST", "/api/tags/bulk",
          before === "none" ? { ids: part, clearFields: ["tagGroupId"] } : { ids: part, tagGroupId: before }));
        for (let i = 0; i < part.length; i++) tick();
      }
    } else if (step.kind === "groups") {
      for (const item of items) { await attempt(item.name, () => api("DELETE", `/api/taggroups/${item.groupId}`)); tick(); }
    }
  }
  return problems;
}
