import test from "node:test";
import assert from "node:assert/strict";
import {
  CACHE_MS,
  DEFAULT_SETTINGS,
  backCoverUrl,
  caseRatio,
  createCaseStore,
  createSettingsStore,
  formatRuntime,
  normalizeSettings,
} from "../src/store.js";

function memoryStorage(initial = {}) {
  const data = new Map(Object.entries(initial));
  return { getItem: (k) => (data.has(k) ? data.get(k) : null), setItem: (k, v) => data.set(k, String(v)), data };
}

test("formatRuntime writes hours and minutes", () => {
  assert.equal(formatRuntime(6720), "1h 52m");
  assert.equal(formatRuntime(2700), "45m");
  assert.equal(formatRuntime(7200), "2h");
  assert.equal(formatRuntime(0), "");
  assert.equal(formatRuntime(null), "");
  assert.equal(formatRuntime(20), "");
});

test("backCoverUrl keeps the front cover's query", () => {
  assert.equal(
    backCoverUrl("/api/groups/5/image/front?max=640&v=2026&share_token=abc", 5),
    "/api/groups/5/image/back?max=640&v=2026&share_token=abc",
  );
  assert.equal(backCoverUrl("/api/groups/5/image/front", 5), "/api/groups/5/image/back");
  assert.equal(backCoverUrl(null, 9), "/api/groups/9/image/back");
  assert.equal(backCoverUrl("https://cdn.example/x.jpg", 9), "/api/groups/9/image/back");
});

test("normalizeSettings falls back to the defaults", () => {
  assert.deepEqual(normalizeSettings(null), { ...DEFAULT_SETTINGS });
  assert.deepEqual(normalizeSettings({ caseStyle: "vhs", flip: "yes", runtime: false, compact: 1 }), {
    ...DEFAULT_SETTINGS,
    runtime: false,
  });
  assert.equal(normalizeSettings({ caseStyle: "bluray" }).caseStyle, "bluray");
});

test("caseRatio gives Blu-ray its shorter case", () => {
  assert.ok(caseRatio("bluray") > caseRatio("dvd"));
  assert.equal(caseRatio("unknown"), caseRatio("dvd"));
});

test("settings store saves and tells subscribers", () => {
  const storage = memoryStorage();
  const store = createSettingsStore(storage);
  let calls = 0;
  store.subscribe(() => calls++);
  store.set({ caseStyle: "clear" });
  assert.equal(store.get().caseStyle, "clear");
  assert.equal(calls, 1);
  assert.equal(createSettingsStore(storage).get().caseStyle, "clear");
});

test("settings store survives broken storage", () => {
  const store = createSettingsStore({ getItem: () => "{nope", setItem: () => { throw new Error("full"); } });
  assert.deepEqual(store.get(), { ...DEFAULT_SETTINGS });
  store.set({ enabled: false });
  assert.equal(store.get().enabled, false);
});

test("case store batches the cards of a page into one request", async () => {
  const calls = [];
  const store = createCaseStore(async (ids) => {
    calls.push(ids);
    return [{ id: 1, back: true, duration: 6000 }];
  }, { delay: 0 });
  assert.equal(store.get(1), null);
  assert.equal(store.get(2), null);
  store.get(1);
  await new Promise((resolve) => setTimeout(resolve, 5));
  assert.deepEqual(calls, [[1, 2]]);
  assert.deepEqual(store.get(1), { id: 1, back: true, duration: 6000 });
  assert.deepEqual(store.get(2), { id: 2, back: false, duration: null });
  assert.equal(calls.length, 1);
});

test("case store asks again once the cache is old, and never for bad ids", async () => {
  let time = 0;
  const calls = [];
  const store = createCaseStore(async (ids) => { calls.push(ids); return []; }, { delay: 0, now: () => time });
  store.get(0);
  store.get(undefined);
  store.get(3);
  await store.flush();
  time = CACHE_MS + 1;
  store.get(3);
  await store.flush();
  assert.deepEqual(calls, [[3], [3]]);
});

test("case store notifies the card when its details arrive", async () => {
  const store = createCaseStore(async () => [{ id: 4, back: false, duration: 60 }], { delay: 0 });
  let notified = 0;
  store.subscribe(4, () => notified++);
  store.get(4);
  await store.flush();
  assert.equal(notified, 1);
});
