import { test } from "node:test";
import assert from "node:assert/strict";
import { applyCleanup, collectVideoIds, previewVideo } from "../src/cleanup.js";

const video = { id: 347, primaryFileId: 1, title: "Test video", files: [
  { id: 1, width: 720, height: 480, duration: 200 },
  { id: 2, width: 1920, height: 1080, duration: 300 },
]};
const segment = (id, startSec, endSec = null) => ({ id, startSec, endSec, updatedAt: "original" });

test("repairs short ranges up to the next start, 60 seconds, or the primary file end", () => {
  const segments = [
    segment(1, 0), segment(2, 0), segment(3, 10, 10.1), segment(4, 12, 14),
    segment(5, 30), segment(6, 198, 198.2), segment(7, 199.5, 199.5),
  ];
  assert.deepEqual(previewVideo(video, segments).repairs.map(({ segment, endSec }) => [segment.id, endSec]),
    [[1, 10], [2, 10], [3, 12], [5, 90], [6, 199.5], [7, 200]]);
});

test("out-of-bounds timestamps select the whole video for deletion and suppress repairs", () => {
  const segments = [segment(1, 10), segment(2, -1), segment(3, 199, 205), segment(4, 201)];
  const preview = previewVideo(video, segments);
  assert.deepEqual(preview.invalid.map(segment => segment.id), [2, 3, 4]);
  assert.equal(preview.segments.length, 4);
  assert.deepEqual(preview.repairs, []);
  assert.equal(previewVideo({ id: 347, files: [] }, segments).missingDuration, true);
});

test("library preview deduplicates video IDs across pages", async () => {
  const pages = [[347, 347], [348, 349], [350]];
  const result = await collectVideoIds(async path => {
    const page = Number(new URL(path, "https://cove.example").searchParams.get("page"));
    return { items: pages[page - 1].map(hostId => ({ hostId })), perPage: 2, totalCount: 5 };
  });
  assert.deepEqual(result, [347, 348, 349, 350]);
});

function mockApi(segments, requests) {
  return async (path, method, data) => {
    if (!method) return structuredClone(path.endsWith("/segments") ? segments : video);
    requests.push({ path, method, data });
  };
}

test("repair preserves metadata and applies only reviewed range changes", async () => {
  const segments = [
    { ...segment(1, 0), tagId: 42, payload: { secondaryTagIds: [9] }, sourceKey: "user", refId: 24 },
    segment(2, 10, 15),
  ];
  const requests = [];
  let changed = 0;
  await applyCleanup(mockApi(segments, requests), [previewVideo(video, segments)], "repair", () => changed++);
  assert.equal(changed, 1);
  assert.equal(requests[0].method, "PUT");
  assert.equal(requests[0].data.endSec, 10);
  assert.equal(requests[0].data.refId, 24);
  assert.deepEqual(requests[0].data.payload, { secondaryTagIds: [9] });
});

test("deletion rejects stale previews and deletes invalid segments last", async () => {
  const segments = [segment(1, -3), segment(2, 5, 15), segment(3, 7, 12)];
  const requests = [];
  const preview = previewVideo(video, segments);
  const updated = [{ ...segments[0], updatedAt: "changed" }, ...segments.slice(1)];
  await assert.rejects(applyCleanup(mockApi(updated, requests), [preview], "delete", () => {}), /changed/);
  assert.equal(requests.length, 0);
  await applyCleanup(mockApi(segments, requests), [preview], "delete", () => {});
  assert.deepEqual(requests.map(request => request.path), [2, 3, 1].map(id => `/api/videos/347/segments/${id}`));
});
