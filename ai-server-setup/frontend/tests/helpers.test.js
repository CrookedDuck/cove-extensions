import test from "node:test";
import assert from "node:assert/strict";
import { aiCoreMatches, dockerCompose, dockerMappings, mergeMappings, MEDIA_MARKER, serverUrlFor } from "../src/helpers.js";

test("mergeMappings replaces our old mappings and the same folders, keeps others", () => {
  const existing = [
    { fromPrefix: "D:\\Videos\\", toPrefix: "/media" },
    { fromPrefix: "E:/Other", toPrefix: "/other" },
    { fromPrefix: "F:/Old", toPrefix: `http://127.0.0.1:1${MEDIA_MARKER}tok/3` },
  ];
  const ours = [{ fromPrefix: "D:/Videos", toPrefix: `http://127.0.0.1:2${MEDIA_MARKER}tok/0` }];
  assert.deepEqual(mergeMappings(existing, ours), [{ fromPrefix: "E:/Other", toPrefix: "/other" }, ours[0]]);
});

test("mergeMappings with no mappings of ours only removes the old ones", () => {
  const existing = [{ fromPrefix: "F:/Old", toPrefix: `http://x${MEDIA_MARKER}t/0` }, { fromPrefix: "G:", toPrefix: "/g" }];
  assert.deepEqual(mergeMappings(existing, []), [{ fromPrefix: "G:", toPrefix: "/g" }]);
});

test("aiCoreMatches compares the address and every mapping", () => {
  const settings = { serverBaseUrl: "http://127.0.0.1:4000/", pathMappings: [{ fromPrefix: "D:/Videos", toPrefix: "/cove/0" }] };
  assert.equal(aiCoreMatches(settings, "http://127.0.0.1:4000", [{ fromPrefix: "d:\\videos", toPrefix: "/cove/0" }]), true);
  assert.equal(aiCoreMatches(settings, "http://127.0.0.1:4001", []), false);
  assert.equal(aiCoreMatches(settings, "http://127.0.0.1:4000", [{ fromPrefix: "D:/Videos", toPrefix: "/cove/1" }]), false);
  assert.equal(aiCoreMatches(null, "x", []), false);
});

test("dockerCompose mounts each library folder read-only at /cove/N", () => {
  const roots = ["D:/Videos", '/mnt/my "media"'];
  const yaml = dockerCompose(roots);
  assert.ok(yaml.includes('- "D:/Videos:/cove/0:ro"'));
  assert.ok(yaml.includes('- "/mnt/my \\"media\\":/cove/1:ro"'));
  assert.ok(yaml.includes("capabilities: [gpu]"));
  assert.ok(!dockerCompose(roots, { gpu: "none" }).includes("nvidia"));
  assert.deepEqual(dockerMappings(roots)[1], { fromPrefix: '/mnt/my "media"', toPrefix: "/cove/1" });
});

test("serverUrlFor turns a host into the AI server address", () => {
  assert.equal(serverUrlFor("192.168.1.30"), "http://192.168.1.30:8000");
  assert.equal(serverUrlFor("http://desk:9000/"), "http://desk:9000");
  assert.equal(serverUrlFor(""), "http://127.0.0.1:8000");
});
