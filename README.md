# Cove extensions

## Segment Cleanup

After installing **Segment Cleanup**, open **Settings → Extensions → Segment Cleanup** (`/settings/segment-cleanup`). The entry appears while the extension is enabled. Enter specific video IDs or leave the field blank to scan the library for videos with segments.

The preview shows these actions:

- **Repair** extends segments shorter than 1 second to a maximum of 60 seconds from their start. The next distinct segment start or the video end can shorten the range.
- **Delete** removes all segments on selected videos with a start or end outside the video. The panel lists the offending ranges and requires confirmation before deleting.

The extension uses Cove's authenticated video and segment API. Review the proposed changes before applying either action. If an API request fails during a batch, the panel reports the number of completed changes. Use a fresh preview to continue.

### Build on Linux

Clone [Cove](https://github.com/yourcove/cove) into a sibling directory named `cove`. Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./segment-cleanup/package.sh
```

Upload `segment-cleanup/artifacts/SegmentCleanup.zip` through Cove's **Install from ZIP** option. If your distro's SDK reports `NETSDK1226`, pass `-p:AllowMissingPrunePackageData=true` to the packaging script.

## Send to Cadence

**Send to Cadence** adds a button to a video's toolbar and a bulk action for selected videos. The videos appear in [Cadence Studio](https://github.com/CrookedDuck/cadence-studio)'s Video Library under **Sent from Cove**, ready to analyze or to link to a Project. Needs Cove 1.7.0 or newer.

### Install

1. In Cove, open **Settings → Extensions → Discover → ⋯ → Install from ZIP** and pick `cadence-send/artifacts/CadenceSend.zip` (see the build steps below).
2. Open **Settings → Extensions → Send to Cadence** (`/settings/cadence-send`), enter Cadence's address as your browser reaches it (default `http://127.0.0.1:8765`) and press **Test**.
3. In Cadence, **Settings → Connections → Cove** must hold Cove's URL. If you open Cove in the browser under another address (for example a host name instead of the IP address Cadence uses), put that address in **Cove address in the browser**. Cadence takes sends from these two addresses only.

### How a send reaches Cadence

The button runs in the Cove page, which then calls Cadence on your computer (`POST /api/cove/send` with the video IDs). Cadence fetches each video from Cove's API with its own token, so the extension holds no secrets.

Chrome lets a web page call this computer only from a secure (HTTPS) page, and asks once to allow access to apps on this device. When Cove is served over plain HTTP, or Cadence does not answer, the extension opens a small Cadence page (`/cove-send.html?ids=…`) in a new tab instead. That page sends the videos from Cadence's own address and closes itself after a few seconds. Firefox and Cove over HTTPS send directly, without a tab.

### Build on Linux

Install the .NET 10 SDK and `zip`. This extension references the `Cove.Sdk` NuGet package, so it does not need a Cove checkout. From this repository root, run:

```sh
./cadence-send/package.sh
```

The zip holds `CadenceSend.dll`, `extension.json` and the JavaScript bundle `assets/cadence-send.mjs` (the button handler and settings panel). Cove supplies its own SDK assemblies at load time.

The browser side (CORS, Chrome's local network rules, the fallback tab) is tested in Cadence Studio's `tests/browser/test_cove_extension_send.py`, which loads `assets/cadence-send.mjs` from a `cove-extensions` checkout next to `cadence-studio`.

## Auto PMV Maker

**Auto PMV Maker** creates song-led PMVs from Cove videos, rendered by a companion (FFmpeg on Linux, DaVinci Resolve Studio on Windows). Its settings are under **Settings → Extensions → Auto PMV Maker** (`/settings/auto-pmv-maker`). The extension, its companion, the Cove UI patch and the checks live in [`auto-pmv-maker/`](auto-pmv-maker/README.md); see that README for setup, Linux and Docker use, and the build. Like Segment Cleanup, the build expects a Cove checkout in a sibling directory named `cove`.
