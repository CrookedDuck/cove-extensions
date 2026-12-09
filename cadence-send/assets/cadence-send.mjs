// Send to Cadence: hands Cove videos to Cadence Studio on this computer.
//
// Cadence listens on this computer's loopback address (http://127.0.0.1:8765
// by default), so the browser sends, not the Cove server. Cadence takes the
// videos only from the Cove addresses set in its Settings → Connections → Cove.
// Chrome lets a Cove page call this computer only when Cove is served over
// HTTPS (and may ask once to allow access to the local network). Otherwise,
// or when Cadence does not answer, a small Cadence page opens in a new tab
// with the videos in its link, sends them and closes itself.
import React from "@cove/runtime/react";

const STORAGE_KEY = "cadence-send.address";
const DEFAULT_ADDRESS = "http://127.0.0.1:8765";

// The address is kept in this browser: Cadence runs on the computer you open Cove on.
function cadenceAddress() {
  try {
    return (localStorage.getItem(STORAGE_KEY) || DEFAULT_ADDRESS).replace(/\/+$/, "");
  } catch {
    return DEFAULT_ADDRESS;
  }
}

function videoIds(payload) {
  const ids = payload?.entityIds ?? payload?.selectedIds ?? [];
  return [...new Set(ids.map(String).filter((id) => /^\d{1,20}$/.test(id)))];
}

// Chrome's Local Network Access: "loopback" for this computer, "local" for
// another computer on the home network.
function addressSpace(address) {
  try {
    const host = new URL(address).hostname;
    return host === "localhost" || host === "[::1]" || host.startsWith("127.") ? "loopback" : "local";
  } catch {
    return "local";
  }
}

function openInCadence(address, ids, reason) {
  const url = `${address}/cove-send.html?ids=${ids.join(",")}`;
  const tab = window.open(url, "_blank");
  if (tab) tab.opener = null;
  return {
    message: tab
      ? `${reason} Cadence opened in a new tab to take ${ids.length === 1 ? "the video" : `${ids.length} videos`}.`
      : `${reason} Open ${url} to send ${ids.length === 1 ? "it" : "them"} (the browser blocked the new tab).`,
  };
}

async function sendToCadence(_action, payload) {
  const ids = videoIds(payload);
  if (!ids.length) return { message: "No video to send." };
  const address = cadenceAddress();
  let response;
  try {
    response = await fetch(`${address}/api/cove/send`, {
      method: "POST",
      mode: "cors",
      credentials: "omit",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ video_ids: ids }),
      // Chrome: Cadence is on this computer, Cove usually is not.
      targetAddressSpace: addressSpace(address),
    });
  } catch {
    return openInCadence(address, ids, "Cove could not call Cadence directly.");
  }
  const answer = await response.json().catch(() => ({}));
  if (response.status === 403) {
    return openInCadence(address, ids,
      "Cadence does not know this Cove address yet (Settings → Connections → Cove in Cadence).");
  }
  if (!response.ok && !answer.message) {
    throw new Error(`Cadence answered HTTP ${response.status}`);
  }
  return { message: answer.message || "Sent to Cadence." };
}

function CadenceSettings() {
  const [address, setAddress] = React.useState(cadenceAddress);
  const [status, setStatus] = React.useState("");
  const save = () => {
    const value = address.trim().replace(/\/+$/, "") || DEFAULT_ADDRESS;
    try {
      if (!/^https?:\/\/[^/?#]+$/.test(value)) throw new Error("Enter an address like http://127.0.0.1:8765");
      localStorage.setItem(STORAGE_KEY, value);
      setAddress(value);
      setStatus("Saved for this browser.");
    } catch (error) {
      setStatus(error.message);
    }
  };
  const test = async () => {
    setStatus("Checking…");
    try {
      const r = await fetch(`${cadenceAddress()}/api/health`, { credentials: "omit", targetAddressSpace: addressSpace(cadenceAddress()) });
      setStatus(r.ok ? "Cadence is running." : `Cadence answered HTTP ${r.status}.`);
    } catch {
      setStatus("Could not reach Cadence from this page. Sending opens Cadence in a new tab instead.");
    }
  };
  const h = React.createElement;
  return h("div", { style: { display: "grid", gap: "8px", maxWidth: "36rem" } },
    h("p", null, "Where Cadence Studio runs, as this browser reaches it. Saved in this browser, because Cadence runs on the computer you open Cove on."),
    h("label", { style: { display: "grid", gap: "4px" } }, "Cadence address",
      h("input", { type: "text", value: address, placeholder: DEFAULT_ADDRESS,
        onChange: (e) => setAddress(e.target.value), onBlur: save })),
    h("div", { style: { display: "flex", gap: "8px" } },
      h("button", { type: "button", onClick: save }, "Save"),
      h("button", { type: "button", onClick: test }, "Test")),
    h("p", { role: "status" }, status),
    h("p", null, "In Cadence, enter the address you open Cove at under Settings → Connections → Cove if it differs from the Cove server URL there."));
}

export default {
  components: { CadenceSettings },
  actionHandlers: { sendToCadence },
};
