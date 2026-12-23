import { extensionFetch } from "@cove/runtime/api";

const base = "/api/extensions/io.github.crookedduck.timestamp-trade";

export async function call(path, method = "GET", data, options = {}) {
  const response = await extensionFetch(base + path, {
    method, timeoutMs: 60_000, ...options,
    headers: data ? { "Content-Type": "application/json" } : undefined,
    body: data ? JSON.stringify(data) : undefined,
  });
  if (!response.ok) {
    let message = (await response.text()).trim();
    try { message = JSON.parse(message).error ?? message; } catch { /* plain text */ }
    throw new Error(message ? String(message).slice(0, 300) : `Cove answered ${response.status}`);
  }
  return response.json();
}
