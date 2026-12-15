// Pure helpers for the AI Server Setup page, kept apart from React so they can be tested with node --test.

export const EXTENSION_ID = "io.github.crookedduck.ai-server-setup";
export const MEDIA_MARKER = `/api/extensions/${EXTENSION_ID}/media/`;

const trimSlashes = (text) => {
  let t = String(text ?? "").trim();
  while (t.length > 1 && t.endsWith("/")) t = t.slice(0, -1);
  return t;
};

const normalizeFolder = (path) => trimSlashes(String(path ?? "").replaceAll("\\", "/")).toLowerCase();

/**
 * AI Core's path mappings with ours in place: drops every mapping this extension made before (they
 * point at its media URLs) and any mapping for the same Cove folder, keeps the rest, and adds ours.
 */
export function mergeMappings(existing, ours) {
  const ourFolders = new Set(ours.map((m) => normalizeFolder(m.fromPrefix)));
  const kept = (existing ?? []).filter(
    (m) => !String(m.toPrefix ?? "").includes(MEDIA_MARKER) && !ourFolders.has(normalizeFolder(m.fromPrefix)),
  );
  return [...kept, ...ours.map((m) => ({ fromPrefix: m.fromPrefix, toPrefix: m.toPrefix }))];
}

/** Whether AI Core already uses this server address and all of these mappings. */
export function aiCoreMatches(settings, serverBaseUrl, mappings) {
  if (!settings) return false;
  if (trimSlashes(settings.serverBaseUrl) !== trimSlashes(serverBaseUrl)) return false;
  const have = new Map((settings.pathMappings ?? []).map((m) => [normalizeFolder(m.fromPrefix), trimSlashes(m.toPrefix)]));
  return mappings.every((m) => have.get(normalizeFolder(m.fromPrefix)) === trimSlashes(m.toPrefix));
}

/** Mappings for an AI server in Docker that sees library folder i at /cove/i. */
export function dockerMappings(roots) {
  return roots.map((root, index) => ({ fromPrefix: root, toPrefix: `/cove/${index}` }));
}

const yamlQuote = (text) => `"${String(text).replaceAll("\\", "\\\\").replaceAll('"', '\\"')}"`;

/** A docker-compose.yml for the AI server folder that mounts Cove's library folders read-only. */
export function dockerCompose(roots, { gpu = "nvidia" } = {}) {
  const lines = [
    "services:",
    "  nsfw-ai-server:",
    "    image: ai_model_server",
    "    build: .",
    "    container_name: nsfw-ai-server",
    "    restart: unless-stopped",
    "    ports:",
    '      - "8000:8000"',
  ];
  if (gpu === "nvidia") {
    lines.push(
      "    deploy:",
      "      resources:",
      "        reservations:",
      "          devices:",
      "            - driver: nvidia",
      "              count: all",
      "              capabilities: [gpu]",
      "    environment:",
      "      - NVIDIA_VISIBLE_DEVICES=all",
      "      - NVIDIA_DRIVER_CAPABILITIES=compute,utility,video",
    );
  }
  lines.push("    volumes:", "      - .:/app:rw");
  roots.forEach((root, index) => lines.push(`      - ${yamlQuote(`${root}:/cove/${index}:ro`)}`));
  return lines.join("\n") + "\n";
}

export function formatBytes(bytes) {
  if (!Number.isFinite(bytes)) return "";
  if (bytes >= 1024 ** 3) return `${(bytes / 1024 ** 3).toFixed(1)} GB`;
  if (bytes >= 1024 ** 2) return `${(bytes / 1024 ** 2).toFixed(0)} MB`;
  if (bytes >= 1024) return `${(bytes / 1024).toFixed(0)} KB`;
  return `${bytes} B`;
}

export function formatMoney(value) {
  if (!Number.isFinite(value)) return "";
  return value < 1 ? `$${value.toFixed(3)}` : `$${value.toFixed(2)}`;
}

export const PHASE_LABELS = {
  renting: "Renting",
  booting: "Starting the machine",
  connecting: "Logging in",
  installing: "Installing the AI server",
  ready: "Ready",
  reconnecting: "Connecting again",
  stopping: "Stopping",
  stopped: "Stopped",
  starting: "Starting",
  failed: "Needs attention",
};

/** The address of the AI server a user would type for a computer: http://host:8000. */
export function serverUrlFor(host) {
  const h = String(host ?? "").trim();
  if (!h) return "http://127.0.0.1:8000";
  if (/^https?:\/\//i.test(h)) return trimSlashes(h);
  return `http://${h}:8000`;
}
