// Tag Organizer's page logic without React: how a row reads, the review tabs and filters, the checks,
// the steps a plan turns into, and running and undoing them through Cove's API. `api(method, path, body)`
// is passed in, so the tests can run it against a fake Cove.

export const ACTIONS = [
  ["keep", "Keep"],
  ["merge", "Merge into"],
  ["split", "Split into"],
  ["traits", "Move to performers"],
  ["delete", "Delete"],
  ["leave", "Leave as it is"],
];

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

export const TABS = [
  ["review", "Needs a decision"],
  ["suggested", "Suggested"],
  ["merges", "Merges"],
  ["splits", "Splits"],
  ["traits", "Performer traits"],
  ["delete", "Delete"],
  ["decided", "Decided"],
  ["all", "All"],
];

export const MAX_DEPTH = 3;

const API = "/api/extensions/io.github.crookedduck.tag-organizer";

export const plural = (n, word, many) => `${Number(n).toLocaleString("en-US")} ${n === 1 ? word : many || word + "s"}`;

export const uses = (tag) => (tag.videos || 0) + (tag.segments || 0) + (tag.performers || 0) + (tag.images || 0) + (tag.galleries || 0);

/** The decision a suggestion stands for, as Accept saves it. */
export function fromSuggestion(suggestion, tag) {
  if (!suggestion) return { action: "leave" };
  const decision = { action: suggestion.action };
  if (suggestion.group) decision.group = suggestion.group;
  if (suggestion.targetId != null) decision.targetId = suggestion.targetId;
  if (suggestion.partIds) decision.partIds = [...suggestion.partIds];
  if (suggestion.action === "traits") decision.traitTarget = "one-female";
  if (tag && suggestion.action === "keep" && !suggestion.group) decision.action = "leave";
  return decision;
}

/** Which review tab a tag is in. A tag with a decision is only in Decided (and All). */
export function tabOf(tag, suggestion, decision) {
  if (decision) return "decided";
  const s = suggestion || { action: "leave", confidence: "none" };
  if (s.action === "merge") return "merges";
  if (s.action === "split") return "splits";
  if (s.action === "traits") return "traits";
  if (s.action === "delete") return "delete";
  if (s.confidence === "high" || s.confidence === "medium") return "suggested";
  return "review";
}

export function tabCounts(tags, suggestions, decisions) {
  const counts = Object.fromEntries(TABS.map(([key]) => [key, 0]));
  for (const tag of tags) {
    counts[tabOf(tag, suggestions[tag.id], decisions[tag.id])] += 1;
    counts.all += 1;
  }
  return counts;
}

const fold = (text) => String(text || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase();

export function matches(tag, suggestion, decision, filter) {
  if (filter.tab && filter.tab !== "all" && tabOf(tag, suggestion, decision) !== filter.tab) return false;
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

/** A split's parts as they end up: a part that merges stands for the tag it merges into. */
export function splitParts(id, decisions) {
  const out = [];
  for (const p of decisions[id]?.partIds || []) {
    const end = decisions[p]?.action === "merge" ? finalTarget(p, decisions) : p;
    if (end != null && !out.includes(end)) out.push(end);
  }
  return out;
}

const key = (name) => fold(name).replace(/[^\p{L}\p{N}]+/gu, "");

/**
 * The problems that block Apply, by tag ID: a name or alias another tag has, a loop in the parents,
 * more than three levels, a merge into a tag that is deleted or loops, a group the plan lacks.
 */
export function checks(tags, decisions, groups) {
  const problems = {};
  const add = (id, text) => (problems[id] ||= []).push(text);
  const byId = new Map(tags.map((t) => [t.id, t]));
  const groupKeys = new Set(groups.map((g) => g.key));
  const merged = (id) => ["merge", "delete", "split"].includes(decisions[id]?.action);

  // A new name may not be a name or alias of another tag that stays (merged and deleted tags give theirs up).
  const taken = new Map();
  for (const tag of tags) {
    if (merged(tag.id)) continue;
    for (const n of [tag.name, ...(tag.aliases || [])]) taken.set(fold(n).trim(), tag.id);
  }
  for (const tag of tags) {
    const name = decisions[tag.id]?.action === "keep" ? decisions[tag.id]?.newName?.trim() : "";
    if (!name) continue;
    const other = taken.get(fold(name));
    if (other != null && other !== tag.id) add(tag.id, `${byId.get(other)?.name} is already called or aliased “${name}”.`);
  }

  const parentsOf = (id) => decisions[id]?.parentIds ?? byId.get(id)?.parentIds ?? [];
  for (const [rawId, decision] of Object.entries(decisions)) {
    const id = Number(rawId);
    if (!byId.has(id)) continue;
    if (decision.group && !groupKeys.has(decision.group)) add(id, "Its group isn't in the plan any more.");
    if ((decision.action === "keep" || decision.action === "traits") && !decision.group) add(id, "Pick a group.");
    if (decision.action === "merge") {
      if (decision.targetId == null || !byId.has(decision.targetId)) add(id, "Pick the tag to merge into.");
      else if (decision.targetId === id) add(id, "A tag can't merge into itself.");
      else {
        const end = finalTarget(id, decisions);
        if (end == null) add(id, "These merges go round in a circle.");
        else if (decisions[end]?.action === "delete") add(id, `It merges into ${byId.get(end)?.name}, which is deleted.`);
        else if (decisions[end]?.action === "split") add(id, `It merges into ${byId.get(end)?.name}, which is split. Split it too, or merge it elsewhere.`);
      }
    }
    if (decision.action === "split") {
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
    if (decision.parentIds) {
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
export function buildSteps(plan, tags, coveGroups) {
  const decisions = plan.decisions || {};
  const byId = new Map(tags.map((t) => [t.id, t]));
  const decided = Object.entries(decisions)
    .map(([id, d]) => [byId.get(Number(id)), d])
    .filter(([tag, d]) => tag && d.action !== "leave");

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

  const renames = decided
    .filter(([tag, d]) => d.action === "keep" && d.newName?.trim() && d.newName.trim() !== tag.name)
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

  const deletes = decided.filter(([, d]) => d.action === "delete").map(([tag]) => ({ tagId: tag.id, name: tag.name, uses: uses(tag) }));
  steps.push({ kind: "delete", title: "Delete unused tags", items: deletes });

  return steps;
}

export function describeSteps(steps) {
  const n = Object.fromEntries(steps.map((s) => [s.kind, s.items]));
  const parts = [];
  if (n.groups.length) parts.push(`Create ${plural(n.groups.length, "group")}`);
  if (n.regroup.length) parts.push(`set the group of ${plural(n.regroup.length, "tag")}`);
  if (n.reparent.length) parts.push(`set the parents of ${plural(n.reparent.length, "tag")}`);
  if (n.rename.length) parts.push(`rename ${plural(n.rename.length, "tag")}`);
  if (n.merge.length) parts.push(`merge ${plural(n.merge.reduce((a, m) => a + m.sources.length, 0), "tag")} into ${n.merge.length}`);
  if (n.split.length) parts.push(`split ${plural(n.split.length, "tag")} into their parts`);
  if (n.length.length) parts.push(`set a minimum segment length on ${plural(n.length.length, "tag")}`);
  if (n.traits.length) parts.push(`move ${plural(n.traits.length, "trait")} to performers`);
  if (n.delete.length) parts.push(`delete ${plural(n.delete.length, "tag")}`);
  if (!parts.length) return "Nothing to apply yet. Decide some tags in Review first.";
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
      const caseOnly = key(item.name) === key(item.newName) && fold(item.name) === fold(item.newName);
      const aliases = caseOnly ? item.aliases : [...item.aliases.filter((a) => fold(a) !== fold(item.newName)), item.name];
      try {
        await api("PUT", `/api/tags/${item.tagId}`, { name: item.newName, aliases });
        out.done.push({ tagId: item.tagId, name: item.name, aliases: item.aliases });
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
