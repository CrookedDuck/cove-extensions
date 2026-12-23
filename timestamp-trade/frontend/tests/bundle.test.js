import { test } from "node:test";
import assert from "node:assert/strict";
import { build } from "esbuild";

test("the bundle registers its components with Cove's component loader", async () => {
  const bundle = await build({
    entryPoints: ["src/index.jsx"],
    bundle: true,
    format: "esm",
    write: false,
    loader: { ".css": "empty" },
    plugins: [{
      name: "test-cove-runtime",
      setup(build) {
        build.onResolve({ filter: /^@cove\/runtime\// }, args =>
          ({ path: args.path, namespace: "test-cove" }));
        build.onLoad({ filter: /.*/, namespace: "test-cove" }, args => ({
          contents: args.path.endsWith("/react")
            ? "export default {}"
            : "export function extensionFetch() {} export function navigateToUrl() {}",
        }));
      },
    }],
  });
  const url = `data:text/javascript;base64,${Buffer.from(bundle.outputFiles[0].contents).toString("base64")}`;
  const namespace = await import(url);
  const { components, actionHandlers } = namespace.default;
  assert.equal(typeof components.TimestampTradeSettings, "function");
  assert.equal(typeof components.TimestampTradeBrowser, "function");
  for (const name of ["getMarkers", "pickMarkers", "shareMarkers"]) assert.equal(typeof actionHandlers[name], "function");
});
