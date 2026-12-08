# Cove extensions

## Segment Cleanup

After installing **Segment Cleanup**, open **Settings → Extensions → Installed Extensions** (`/settings/extensions/installed`). Check that Segment Cleanup is enabled, then scroll past the installed-extension cards to the **Segment Cleanup** panel. Enter specific video IDs or leave the field blank to scan the library for videos with segments.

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
