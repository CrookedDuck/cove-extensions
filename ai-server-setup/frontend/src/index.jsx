import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import {
  EXTENSION_ID,
  PHASE_LABELS,
  aiCoreMatches,
  dockerCompose,
  dockerMappings,
  formatBytes,
  formatMoney,
  mergeMappings,
  serverUrlFor,
} from "./helpers.js";
import "./style.css";

const { useCallback, useEffect, useRef, useState } = React;

const API = `/api/extensions/${EXTENSION_ID}`;
const AI_CORE = "/api/ext/ai-core/settings";
const SERVER_REPO = "https://github.com/skier233/nsfw_ai_model_server";
const MODELS_PAGE = `${SERVER_REPO}/wiki/AI-Models`;
const RELEASES_PAGE = `${SERVER_REPO}/releases/latest`;
const VAST_KEYS_PAGE = "https://cloud.vast.ai/manage-keys/";
const VAST_BILLING_PAGE = "https://cloud.vast.ai/billing/";

async function call(path, { method = "GET", body, raw, timeoutMs = 60_000 } = {}) {
  const init = { method, timeoutMs, headers: {} };
  if (raw !== undefined) {
    init.body = raw;
    init.headers["Content-Type"] = "application/octet-stream";
  } else if (body !== undefined) {
    init.body = JSON.stringify(body);
    init.headers["Content-Type"] = "application/json";
  }
  const response = await extensionFetch(path, init);
  const text = await response.text();
  let data = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = text;
  }
  if (!response.ok) {
    const message = (data && typeof data === "object" && (data.error || data.detail || data.title)) || `${response.status} ${response.statusText}`;
    const error = new Error(message);
    error.status = response.status;
    throw error;
  }
  return data;
}

// ── AI Core ─────────────────────────────────────────────────────────

async function readAiCore() {
  try {
    return await call(AI_CORE);
  } catch (error) {
    if (error.status === 404) return null;
    throw error;
  }
}

/** Points AI Core at a server and puts our path mappings in, keeping a copy of the settings before the first change. */
async function connectAiCore(serverBaseUrl, mappings) {
  const current = await readAiCore();
  if (!current) throw new Error("AI Core is not installed. Install it under Settings → Extensions → Discover first.");
  await call(`${API}/aicore/previous`, { method: "PUT", body: { settings: JSON.stringify(current) } });
  const next = { ...current, serverBaseUrl, pathMappings: mergeMappings(current.pathMappings, mappings) };
  return call(AI_CORE, { method: "PUT", body: next });
}

async function restoreAiCore() {
  const { settings } = await call(`${API}/aicore/previous`);
  if (!settings) return;
  await call(AI_CORE, { method: "PUT", body: JSON.parse(settings) });
  await call(`${API}/aicore/previous`, { method: "DELETE" });
}

function useAiCore() {
  const [settings, setSettings] = useState(undefined);
  const [error, setError] = useState(null);
  const refresh = useCallback(async () => {
    try {
      setSettings(await readAiCore());
      setError(null);
    } catch (e) {
      setError(e.message);
    }
  }, []);
  useEffect(() => {
    refresh();
  }, [refresh]);
  return { settings, error, refresh };
}

// ── Small pieces ────────────────────────────────────────────────────

function Notice({ kind = "info", children }) {
  return <div className={`ais-notice ais-${kind}`} role={kind === "error" ? "alert" : undefined}>{children}</div>;
}

function Link({ href, children }) {
  return <a href={href} target="_blank" rel="noreferrer">{children}</a>;
}

function Code({ children }) {
  const [copied, setCopied] = useState(false);
  return (
    <div className="ais-code">
      <pre>{children}</pre>
      <button
        type="button"
        onClick={async () => {
          try {
            await navigator.clipboard.writeText(children);
            setCopied(true);
            setTimeout(() => setCopied(false), 1500);
          } catch {
            // Clipboard not available (plain HTTP); the text can still be selected.
          }
        }}
      >
        {copied ? "Copied" : "Copy"}
      </button>
    </div>
  );
}

function useAction() {
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState(null);
  const run = useCallback(async (name, action) => {
    setBusy(name);
    setError(null);
    try {
      return await action();
    } catch (e) {
      setError(e.message);
      return undefined;
    } finally {
      setBusy(null);
    }
  }, []);
  return { busy, error, setError, run };
}

// ── AI Core status ──────────────────────────────────────────────────

function AiCoreStatus({ aiCore, hasPrevious, onRestored }) {
  const [health, setHealth] = useState(null);
  const { busy, error, run } = useAction();
  const url = aiCore.settings?.serverBaseUrl;
  useEffect(() => {
    if (!url) return;
    let cancelled = false;
    call(`/api/ext/ai-core/health`, { timeoutMs: 30_000 })
      .then((h) => !cancelled && setHealth(h))
      .catch(() => !cancelled && setHealth(null));
    return () => {
      cancelled = true;
    };
  }, [url, aiCore.settings]);

  if (aiCore.settings === undefined) return null;
  if (aiCore.settings === null) {
    return (
      <Notice kind="warn">
        <strong>AI Core is not installed.</strong> This page sets up the server that AI Core and the other AI extensions
        (AI Faces, AI Tagging…) use. Install AI Core under <a href="/settings/extensions">Settings → Extensions → Discover</a>,
        then come back here.
      </Notice>
    );
  }
  return (
    <div className="ais-status">
      <div>
        AI Core uses <code>{url}</code>{" "}
        {health?.status === "reachable" ? (
          <span className="ais-ok">● reachable, {health.modelCount} models</span>
        ) : health ? (
          <span className="ais-bad">● not reachable</span>
        ) : null}
        {" · "}
        <a href="/settings/extensions/ai">AI Core settings</a>
      </div>
      {hasPrevious && (
        <button
          type="button"
          disabled={busy !== null}
          onClick={() =>
            run("restore", async () => {
              await restoreAiCore();
              await aiCore.refresh();
              onRestored();
            })
          }
          title="Put back AI Core's server address and path mappings from before this page first changed them"
        >
          Undo: restore AI Core's earlier settings
        </button>
      )}
      {error && <Notice kind="error">{error}</Notice>}
    </div>
  );
}

// ── vast.ai ─────────────────────────────────────────────────────────

function ApiKeyCard({ vast, reload }) {
  const [key, setKey] = useState("");
  const [credit, setCredit] = useState(null);
  const { busy, error, run } = useAction();
  useEffect(() => {
    if (!vast.hasKey) return;
    call(`${API}/vast/credit`).then((r) => setCredit(r.credit)).catch(() => setCredit(null));
  }, [vast.hasKey]);

  return (
    <section className="ais-card">
      <h3>1. Your vast.ai account</h3>
      {vast.hasKey ? (
        <div className="ais-row">
          <span>
            API key saved ({vast.keyHint}){Number.isFinite(credit) && <> · credit {formatMoney(credit)}</>}
          </span>
          <Link href={VAST_BILLING_PAGE}>Add credit</Link>
          <button type="button" disabled={busy !== null} onClick={() => run("remove", async () => { await call(`${API}/vast/key`, { method: "DELETE" }); await reload(); })}>
            Remove key
          </button>
        </div>
      ) : (
        <>
          <p>
            Create an API key on <Link href={VAST_KEYS_PAGE}>vast.ai → Account → Keys</Link> and paste it here. Cove keeps it
            on the server and uses it only to rent, stop and destroy the machine. Put some credit on the account first;
            a suitable GPU costs about $0.20 to $0.60 an hour.
          </p>
          <form
            className="ais-row"
            onSubmit={(event) => {
              event.preventDefault();
              run("save", async () => {
                const result = await call(`${API}/vast/key`, { method: "PUT", body: { apiKey: key } });
                setCredit(result?.credit ?? null);
                setKey("");
                await reload();
              });
            }}
          >
            <input type="password" autoComplete="off" placeholder="vast.ai API key" value={key} onChange={(e) => setKey(e.target.value)} className="ais-grow" />
            <button type="submit" className="ais-primary" disabled={busy !== null || key.trim().length < 20}>
              {busy === "save" ? "Checking…" : "Save key"}
            </button>
          </form>
        </>
      )}
      {error && <Notice kind="error">{error}</Notice>}
    </section>
  );
}

function ModelFilesCard({ models, reload }) {
  const { busy, error, run } = useAction();
  const [progress, setProgress] = useState(null);
  const input = useRef(null);

  const upload = (files) =>
    run("upload", async () => {
      for (const [index, file] of [...files].entries()) {
        setProgress(`Uploading ${file.name} (${index + 1} of ${files.length}, ${formatBytes(file.size)})…`);
        await call(`${API}/models/${encodeURIComponent(file.name)}`, { method: "PUT", raw: file, timeoutMs: 60 * 60_000 });
      }
      setProgress(null);
      if (input.current) input.current.value = "";
      await reload();
    }).finally(() => setProgress(null));

  return (
    <section className="ais-card">
      <h3>2. Model files</h3>
      <p>
        The AI server needs models, which you download yourself: the free ones (the <em>vivid galaxy</em> tagging model and the
        face recognition models) and, if you support the author, the SubscribeStar ones. They are listed on the{" "}
        <Link href={MODELS_PAGE}>AI models page</Link>. Add the downloaded <code>.zip</code> files here, as they are. Cove copies
        them to every machine it rents.
      </p>
      <p className="ais-hint">
        SubscribeStar models also need their license file (<code>.lic</code>). If you have run the AI server before, add the{" "}
        <code>.lic</code> files from its <code>models</code> folder. Otherwise start the machine without it: the AI server's
        log (button below the machine) shows the link where you get the license, then add it here and press <em>Reinstall</em>.
      </p>
      {models.length > 0 && (
        <ul className="ais-files">
          {models.map((m) => (
            <li key={m.name}>
              <span>{m.name}</span>
              <small>{formatBytes(m.size)}</small>
              <button
                type="button"
                disabled={busy !== null}
                onClick={() => run("delete", async () => { await call(`${API}/models/${encodeURIComponent(m.name)}`, { method: "DELETE" }); await reload(); })}
              >
                Remove
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="ais-row">
        <input ref={input} type="file" multiple accept=".zip,.lic,.pt,.pt2,.enc,.yaml,.yml,.json" disabled={busy !== null} onChange={(e) => e.target.files?.length && upload(e.target.files)} />
      </div>
      {progress && <p className="ais-hint">{progress}</p>}
      {error && <Notice kind="error">{error}</Notice>}
    </section>
  );
}

function OfferSearch({ settings, onRented }) {
  const [filters, setFilters] = useState({ minGpuRamGb: 12, maxPricePerHour: 0.6, minReliability: 0.97, minDownloadMbps: 200 });
  const [offers, setOffers] = useState(null);
  const { busy, error, run } = useAction();
  const set = (name) => (e) => setFilters((f) => ({ ...f, [name]: e.target.value === "" ? null : Number(e.target.value) }));

  const search = () => run("search", async () => setOffers((await call(`${API}/vast/offers`, { method: "POST", body: filters })).offers));

  const rent = (offer) => {
    const ok = window.confirm(
      `Rent ${offer.gpuName} (${offer.gpuRamGb} GB) in ${offer.location || "an unknown place"} for ${formatMoney(offer.pricePerHour)} an hour?\n\n` +
        "vast.ai bills from now until the machine is stopped or destroyed. Cove stops it after " +
        `${settings.idleMinutes || "—"} idle minutes${settings.idleMinutes ? "" : " (auto-stop is off)"}.`,
    );
    if (!ok) return;
    run(`rent-${offer.id}`, async () => {
      await call(`${API}/vast/rent`, { method: "POST", body: { offer } });
      await onRented();
    });
  };

  return (
    <section className="ais-card">
      <h3>3. Rent a GPU</h3>
      <p>
        Single-GPU machines with a driver new enough for the AI server (CUDA 13), sorted by price. 12 GB of GPU memory runs
        the tagging and face models; more lets the server load more models at once.
      </p>
      <div className="ais-grid">
        <label>Min. GPU memory (GB)<input type="number" min="4" step="1" value={filters.minGpuRamGb ?? ""} onChange={set("minGpuRamGb")} /></label>
        <label>Max. price ($/hour)<input type="number" min="0.05" step="0.05" value={filters.maxPricePerHour ?? ""} onChange={set("maxPricePerHour")} /></label>
        <label>Min. reliability<input type="number" min="0" max="1" step="0.01" value={filters.minReliability ?? ""} onChange={set("minReliability")} /></label>
        <label>Min. download (Mbit/s)<input type="number" min="0" step="50" value={filters.minDownloadMbps ?? ""} onChange={set("minDownloadMbps")} /></label>
      </div>
      <div className="ais-row">
        <button type="button" className="ais-primary" disabled={busy !== null} onClick={search}>
          {busy === "search" ? "Searching…" : "Find machines"}
        </button>
      </div>
      {error && <Notice kind="error">{error}</Notice>}
      {offers && offers.length === 0 && <p>No machine matches. Allow a higher price or less GPU memory.</p>}
      {offers && offers.length > 0 && (
        <div className="ais-table-wrap">
          <table className="ais-table">
            <thead>
              <tr>
                <th>GPU</th>
                <th>Memory</th>
                <th>Price</th>
                <th>Download</th>
                <th title="What vast.ai charges for data the machine downloads, which includes your videos">Traffic</th>
                <th>Reliability</th>
                <th>Location</th>
                <th />
              </tr>
            </thead>
            <tbody>
              {offers.map((o) => (
                <tr key={o.id}>
                  <td>{o.gpuName}</td>
                  <td>{o.gpuRamGb} GB</td>
                  <td>{formatMoney(o.pricePerHour)}/h</td>
                  <td>{Math.round(o.downloadMbps)} Mbit/s</td>
                  <td>{o.downloadCostPerGb > 0 ? `${formatMoney(o.downloadCostPerGb)}/GB` : "free"}</td>
                  <td>{(o.reliability * 100).toFixed(1)}%</td>
                  <td>{o.location}</td>
                  <td>
                    <button type="button" disabled={busy !== null} onClick={() => rent(o)}>
                      {busy === `rent-${o.id}` ? "Renting…" : "Rent"}
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

function MachineCard({ vast, aiCore, reload }) {
  const instance = vast.instance;
  const { busy, error, run, setError } = useAction();
  const [mappings, setMappings] = useState(null);
  const [serverLog, setServerLog] = useState(null);
  const logRef = useRef(null);
  const connectedOnce = useRef(false);
  const ready = instance.phase === "ready";

  useEffect(() => {
    if (!ready) return;
    call(`${API}/mappings`, { method: "POST", body: { kind: "vast" } })
      .then(setMappings)
      .catch((e) => setError(e.message));
  }, [ready, instance.localPort, instance.remotePort, setError]);

  const inUse = mappings && aiCoreMatches(aiCore.settings, mappings.serverBaseUrl, mappings.mappings);

  const connect = useCallback(
    () =>
      run("connect", async () => {
        const m = mappings ?? (await call(`${API}/mappings`, { method: "POST", body: { kind: "vast" } }));
        await connectAiCore(m.serverBaseUrl, m.mappings);
        await aiCore.refresh();
        await reload();
      }),
    [mappings, run, aiCore, reload],
  );

  // Connect AI Core by itself the first time the machine is ready while this page is open.
  useEffect(() => {
    if (ready && mappings && aiCore.settings && !inUse && !connectedOnce.current) {
      connectedOnce.current = true;
      connect();
    }
  }, [ready, mappings, aiCore.settings, inUse, connect]);

  useEffect(() => {
    if (logRef.current) logRef.current.scrollTop = logRef.current.scrollHeight;
  }, [vast.log.length]);

  const act = (name, path, confirmText) => {
    if (confirmText && !window.confirm(confirmText)) return;
    run(name, async () => {
      await call(`${API}/vast/${path}`, { method: "POST", timeoutMs: 120_000 });
      await reload();
    });
  };

  const phaseLabel = PHASE_LABELS[instance.phase] ?? instance.phase;
  const working = vast.busy && !["ready", "stopped", "failed"].includes(instance.phase);

  return (
    <section className="ais-card">
      <h3>Your rented machine</h3>
      <div className="ais-machine">
        <div>
          <strong>{instance.gpuName}</strong> ({instance.gpuRamGb} GB) · {instance.location} · {formatMoney(instance.pricePerHour)}/hour
          <br />
          <small>
            vast.ai instance {instance.id} · GPU time so far {instance.hoursBilled.toFixed(2)} h ≈ {formatMoney(instance.gpuCostSoFar)}
            {instance.phase === "stopped" && " · storage is still billed while stopped"}
          </small>
        </div>
        <div className={`ais-phase ais-phase-${instance.phase}`}>
          {working && <span className="ais-spinner" aria-hidden="true" />}
          {phaseLabel}
          {instance.message && <small>{instance.message}</small>}
        </div>
      </div>

      {ready && (
        <div className="ais-row">
          {inUse ? (
            <span className="ais-ok">● AI Core uses this machine ({instance.serverBaseUrl}). Run AI on your videos as usual.</span>
          ) : (
            <>
              <span>AI Core does not use this machine yet.</span>
              <button type="button" className="ais-primary" disabled={busy !== null} onClick={connect}>
                {busy === "connect" ? "Connecting…" : "Connect AI Core"}
              </button>
            </>
          )}
          <a href="/settings/extensions/ai">Load models in AI Core</a>
        </div>
      )}

      <div className="ais-row">
        {["ready", "failed", "reconnecting", "connecting", "installing"].includes(instance.phase) && (
          <button type="button" disabled={busy !== null} onClick={() => act("reconnect", "reconnect")} title="Log in again, install what is missing and restart the AI server if new model files were added">
            Reinstall / reconnect
          </button>
        )}
        {instance.running && instance.phase !== "stopping" && (
          <button type="button" disabled={busy !== null} onClick={() => act("stop", "stop", "Stop the machine? GPU billing ends; the disk is kept (billed at the storage rate) so it starts again quickly.")}>
            {busy === "stop" ? "Stopping…" : "Stop (pause billing)"}
          </button>
        )}
        {instance.phase === "stopped" && (
          <button type="button" className="ais-primary" disabled={busy !== null} onClick={() => act("start", "start")}>
            {busy === "start" ? "Starting…" : "Start again"}
          </button>
        )}
        <button
          type="button"
          className="ais-danger"
          disabled={busy !== null}
          onClick={() => act("destroy", "destroy", "Destroy the machine? Billing ends completely, and the next rental installs the AI server again (about 5–10 minutes).")}
        >
          {busy === "destroy" ? "Destroying…" : "Destroy"}
        </button>
        {ready && (
          <button type="button" disabled={busy !== null} onClick={() => run("serverlog", async () => setServerLog(await call(`${API}/vast/server-log`)))}>
            Show AI server log
          </button>
        )}
      </div>
      {instance.phase === "stopped" && (
        <p className="ais-hint">
          Starting again needs the same GPU to be free. If vast.ai has rented it to someone else, destroy this machine and rent
          another one.
        </p>
      )}
      {instance.phase === "failed" && /no longer has machine/.test(instance.message ?? "") && (
        <div className="ais-row">
          <button type="button" disabled={busy !== null} onClick={() => act("forget", "forget")}>Forget this machine</button>
        </div>
      )}
      {error && <Notice kind="error">{error}</Notice>}
      <details open={!ready}>
        <summary>Setup log</summary>
        <pre className="ais-log" ref={logRef}>{vast.log.join("\n") || "Nothing yet."}</pre>
      </details>
      {serverLog !== null && (
        <details open>
          <summary>AI server log (last lines)</summary>
          <pre className="ais-log">{serverLog || "The log is empty."}</pre>
        </details>
      )}
    </section>
  );
}

function CloudOptions({ settings, reload }) {
  const [draft, setDraft] = useState(settings);
  const { busy, error, run } = useAction();
  useEffect(() => setDraft(settings), [settings]);
  const set = (name, number) => (e) => setDraft((d) => ({ ...d, [name]: number ? Number(e.target.value) : e.target.value }));
  return (
    <details className="ais-card">
      <summary>Options</summary>
      <div className="ais-grid">
        <label>
          Stop when idle for (minutes, 0 = never)
          <input type="number" min="0" max="1440" value={draft.idleMinutes} onChange={set("idleMinutes", true)} />
        </label>
        <label>
          When idle
          <select value={draft.idleAction} onChange={set("idleAction")}>
            <option value="stop">Stop (keep the disk, quick restart)</option>
            <option value="destroy">Destroy (nothing left to pay)</option>
          </select>
        </label>
        <label>
          Disk (GB)
          <input type="number" min="30" max="500" value={draft.diskGb} onChange={set("diskGb", true)} />
        </label>
        <label>
          AI server version
          <input value={draft.serverVersion} onChange={set("serverVersion")} placeholder="latest" />
        </label>
        <label className="ais-wide">
          Docker image
          <input value={draft.image} onChange={set("image")} />
        </label>
      </div>
      <p className="ais-hint">
        Idle means the AI server has nothing to analyse. The machine also stops itself when Cove has been unreachable for 10
        minutes longer than this, for example when this computer is shut down. Disk, version and image apply to the next rental.
      </p>
      <div className="ais-row">
        <button type="button" disabled={busy !== null} onClick={() => run("save", async () => { await call(`${API}/vast/settings`, { method: "PUT", body: draft }); await reload(); })}>
          Save options
        </button>
      </div>
      {error && <Notice kind="error">{error}</Notice>}
    </details>
  );
}

function VastPanel({ state, aiCore, reload }) {
  const vast = state.vast;
  return (
    <div className="ais-stack">
      <Notice>
        Cove rents a GPU machine on <Link href="https://vast.ai">vast.ai</Link>, installs the AI server on it and connects to
        it over an encrypted SSH connection. The AI server is never exposed on the internet, and Cove does not have to be
        reachable from outside: the AI server reads each video from Cove through that connection. It reads whole videos, so
        your internet upload speed decides how fast large files go. Images and videos both work.
      </Notice>
      {state.inContainer && (
        <Notice kind="warn">Cove runs in a container. The connection to the rented machine starts from the container, which works as long as it can reach the internet.</Notice>
      )}
      <ApiKeyCard vast={vast} reload={reload} />
      <ModelFilesCard models={state.models} reload={reload} />
      {vast.hasKey && (vast.instance ? <MachineCard vast={vast} aiCore={aiCore} reload={reload} /> : <OfferSearch settings={vast.settings} onRented={reload} />)}
      {vast.hasKey && <CloudOptions settings={vast.settings} reload={reload} />}
    </div>
  );
}

// ── Own computer ────────────────────────────────────────────────────

function InstallSteps({ os }) {
  const linux = os !== "windows";
  return (
    <ol className="ais-steps">
      <li>
        Download the newest AI server release from <Link href={RELEASES_PAGE}>GitHub</Link> (the source code zip) and unzip it
        where you want the server to live.
      </li>
      <li>
        Download models from the <Link href={MODELS_PAGE}>AI models page</Link> (free: <em>vivid galaxy</em> and the face
        recognition models) and unzip them into the same folder, so their <code>config</code> and <code>models</code> folders
        merge with the server's.
      </li>
      <li>
        In that folder, install Conda and then the server ({linux ? "in a terminal" : "in PowerShell"}):
        <Code>{linux ? "source ./install/install-conda-linux.sh\nsource ./install/install-linux.sh" : ".\\install\\install-conda.ps1\n.\\install\\install.ps1"}</Code>
        The install starts the server at the end. To start it later: <code>{linux ? "source ./start.sh" : ".\\start.ps1"}</code>
      </li>
      <li>
        SubscribeStar models ask for a license the first time the server loads them: the server opens a browser (or prints a
        link) to sign in with SubscribeStar.
      </li>
    </ol>
  );
}

function LocalPanel({ state, aiCore }) {
  const [where, setWhere] = useState("same");
  const [method, setMethod] = useState(state.platform === "windows" ? "native-windows" : "native-linux");
  const [files, setFiles] = useState("stream");
  const [host, setHost] = useState("");
  const [coveUrl, setCoveUrl] = useState(() => (window.location.hostname === "localhost" || window.location.hostname === "127.0.0.1" ? "" : window.location.origin));
  const [shared, setShared] = useState({});
  const [check, setCheck] = useState(null);
  const { busy, error, run } = useAction();
  const roots = state.libraryRoots;

  const serverUrl = where === "same" ? "http://127.0.0.1:8000" : serverUrlFor(host);
  const docker = method === "docker";

  const planMappings = async () => {
    if (docker) return dockerMappings(roots);
    if (where === "same") return [];
    if (files === "shared") {
      return roots.filter((root) => (shared[root] ?? "").trim()).map((root) => ({ fromPrefix: root, toPrefix: shared[root].trim() }));
    }
    const result = await call(`${API}/mappings`, { method: "POST", body: { kind: "stream", baseUrl: coveUrl } });
    return result.mappings;
  };

  return (
    <div className="ais-stack">
      <section className="ais-card">
        <h3>1. Which computer runs the AI server?</h3>
        <div className="ais-choices">
          <label className="ais-check"><input type="radio" checked={where === "same"} onChange={() => setWhere("same")} /> This computer, where Cove runs</label>
          <label className="ais-check"><input type="radio" checked={where === "other"} onChange={() => setWhere("other")} /> Another computer on my network (for example a desktop with a better GPU)</label>
        </div>
        <p className="ais-hint">An NVIDIA GPU (GTX 1080 or newer) is strongly recommended; AMD, Intel and Apple GPUs are in beta, and a CPU works but slowly.</p>
      </section>

      <section className="ais-card">
        <h3>2. Install it</h3>
        <div className="ais-tabs">
          <button type="button" aria-pressed={method === "native-windows"} onClick={() => setMethod("native-windows")}>Windows</button>
          <button type="button" aria-pressed={method === "native-linux"} onClick={() => setMethod("native-linux")}>Linux</button>
          <button type="button" aria-pressed={docker} onClick={() => setMethod("docker")}>Docker</button>
        </div>
        {docker ? (
          <>
            <p>
              Unzip the <Link href={RELEASES_PAGE}>AI server release</Link> and the <Link href={MODELS_PAGE}>models</Link> as in
              the other tabs, build the image with <code>docker build -t ai_model_server .</code>, and replace the folder's
              <code> docker-compose.yml</code> with this one. It mounts Cove's library folders read-only{where === "other" ? " (use the paths the AI computer sees them under)" : ""}:
            </p>
            {roots.length === 0 ? <Notice kind="warn">Cove has no library folders yet.</Notice> : <Code>{dockerCompose(roots)}</Code>}
            <p>Then run <code>docker compose up -d</code>. NVIDIA GPUs need the NVIDIA Container Toolkit (on Windows: Docker Desktop with WSL 2).</p>
          </>
        ) : (
          <InstallSteps os={method === "native-windows" ? "windows" : "linux"} />
        )}
      </section>

      {where === "other" && !docker && (
        <section className="ais-card">
          <h3>3. How does it get to your files?</h3>
          <div className="ais-choices">
            <label className="ais-check">
              <input type="radio" checked={files === "stream"} onChange={() => setFiles("stream")} /> Cove sends them over the network (nothing to set up)
            </label>
            <label className="ais-check">
              <input type="radio" checked={files === "shared"} onChange={() => setFiles("shared")} /> The AI computer opens them from a shared folder
            </label>
          </div>
          {files === "stream" ? (
            <>
              <label className="ais-field">
                Cove's address as the AI computer reaches it
                <input value={coveUrl} onChange={(e) => setCoveUrl(e.target.value)} placeholder={`http://192.168.1.20:${state.covePort}`} />
              </label>
              <p className="ais-hint">
                The AI server reads videos through a private link that only works with a secret in its address. Images need a
                shared folder or the vast.ai setup, because the AI server reads images only from files.
              </p>
            </>
          ) : (
            <div className="ais-grid">
              {roots.map((root) => (
                <label key={root} className="ais-wide">
                  <code>{root}</code> is on the AI computer at
                  <input value={shared[root] ?? ""} onChange={(e) => setShared((s) => ({ ...s, [root]: e.target.value }))} placeholder="for example Z:\Videos or /mnt/videos" />
                </label>
              ))}
            </div>
          )}
        </section>
      )}

      <section className="ais-card">
        <h3>{where === "other" && !docker ? "4" : "3"}. Connect AI Core</h3>
        {where === "other" && (
          <label className="ais-field">
            The AI computer's address (IP or name)
            <input value={host} onChange={(e) => setHost(e.target.value)} placeholder="192.168.1.30" />
          </label>
        )}
        <p>
          The AI server will be at <code>{serverUrl}</code>.
          {where === "other" && " Allow port 8000 through that computer's firewall."}
        </p>
        <div className="ais-row">
          <button type="button" disabled={busy !== null} onClick={() => run("check", async () => setCheck(await call(`${API}/local/check`, { method: "POST", body: { url: serverUrl } })))}>
            {busy === "check" ? "Checking…" : "Check the server"}
          </button>
          <button
            type="button"
            className="ais-primary"
            disabled={busy !== null || aiCore.settings === null}
            onClick={() =>
              run("connect", async () => {
                await connectAiCore(serverUrl, await planMappings());
                await aiCore.refresh();
                setCheck(await call(`${API}/local/check`, { method: "POST", body: { url: serverUrl } }));
              })
            }
          >
            {busy === "connect" ? "Connecting…" : "Connect AI Core"}
          </button>
        </div>
        {check && (check.reachable ? (
          <Notice kind="ok">
            The AI server answers.{" "}
            {check.models.length === 0
              ? "It has no models yet: add some (step 2) and restart it."
              : `Models: ${check.models.map((m) => `${m.name}${m.loaded ? " (loaded)" : ""}`).join(", ")}. Load the ones you want in AI Core's settings.`}
          </Notice>
        ) : (
          <Notice kind="error">{check.detail}</Notice>
        ))}
        {error && <Notice kind="error">{error}</Notice>}
      </section>
    </div>
  );
}

// ── Page ────────────────────────────────────────────────────────────

function AiServerSetupPage() {
  const [state, setState] = useState(null);
  const [loadError, setLoadError] = useState(null);
  const [tab, setTab] = useState(null);
  const aiCore = useAiCore();

  const reload = useCallback(async () => {
    try {
      setState(await call(`${API}/state`));
      setLoadError(null);
    } catch (e) {
      setLoadError(e.message);
    }
  }, []);

  useEffect(() => {
    reload();
  }, [reload]);

  // Follow the machine while something is happening.
  const phase = state?.vast?.instance?.phase;
  const active = state?.vast?.busy || (phase && !["ready", "stopped", "failed"].includes(phase));
  useEffect(() => {
    const timer = setInterval(reload, active ? 2000 : 15000);
    return () => clearInterval(timer);
  }, [reload, active]);

  if (loadError && !state) return <Notice kind="error">AI Server Setup could not load: {loadError}</Notice>;
  if (!state) return <p>Loading…</p>;

  const current = tab ?? (state.vast.instance || state.vast.hasKey ? "vast" : "local");
  return (
    <div className="ais-page">
      <p>
        Cove's AI extensions (AI Core, AI Faces, AI Tagging, AI Visual…) send your videos and images to skier233's{" "}
        <Link href={SERVER_REPO}>AI server</Link>, which runs the models. This page gets that server running and points AI
        Core at it.
      </p>
      <AiCoreStatus aiCore={aiCore} hasPrevious={state.hasPreviousAiCore} onRestored={reload} />
      <div className="ais-tabs ais-main-tabs">
        <button type="button" aria-pressed={current === "vast"} onClick={() => setTab("vast")}>Rented GPU (vast.ai)</button>
        <button type="button" aria-pressed={current === "local"} onClick={() => setTab("local")}>Your own computer</button>
      </div>
      {current === "vast" ? <VastPanel state={state} aiCore={aiCore} reload={reload} /> : <LocalPanel state={state} aiCore={aiCore} />}
      <p className="ais-hint">
        The AI server and its models are made by skier233 and are licensed for personal use; see its{" "}
        <Link href={`${SERVER_REPO}#limitations`}>limitations</Link>.
      </p>
    </div>
  );
}

export default { components: { AiServerSetupPage } };
