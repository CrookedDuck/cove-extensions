import React from "@cove/runtime/react";
import { createPortal } from "@cove/runtime/react-dom";
import { extensionFetch } from "@cove/runtime/api";
import { PopoverButton, navigateToUrl } from "@cove/runtime/components";
import { MapPin } from "@cove/runtime/lucide-react";
import { createSegmentStore, formatTime, readFacesSetting, segmentHref, writeFacesSetting } from "./store.js";
import "./style.css";

const { useLayoutEffect, useRef, useState, useSyncExternalStore } = React;
const ENDPOINT = "/api/extensions/io.github.crookedduck.segment-count/videos";

async function fetchVideos(ids, faces) {
  const response = await extensionFetch(ENDPOINT, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ ids, faces }),
    timeoutMs: 30_000,
  });
  if (!response.ok) throw new Error(`Segment counts returned ${response.status}`);
  return (await response.json()).videos ?? [];
}

const store = createSegmentStore(fetchVideos);

function useVideoSegments(id) {
  return useSyncExternalStore(
    (listener) => store.subscribe(id, listener),
    () => store.get(id),
  );
}

// The card's own row of counts (performers, tags, groups…), so the segment count sits among them as in Stash.
// The extension slot itself is a clipped box above that row, so the button is moved into the row.
function useCardCountRow(anchorRef) {
  const [row, setRow] = useState(null);
  useLayoutEffect(() => {
    const card = anchorRef.current?.closest(".video-card");
    const found = card ? [...card.children].find((child) => child.classList.contains("card-popovers")) : null;
    if (!found) return undefined;
    const holder = document.createElement("span");
    holder.className = "sgc-holder";
    found.appendChild(holder);
    setRow(holder);
    return () => holder.remove();
  }, [anchorRef]);
  return row;
}

function SegmentList({ videoId, summary }) {
  const more = summary.count - summary.segments.length;
  return (
    <div className="sgc-list">
      {summary.segments.map((segment) => {
        const href = segmentHref(videoId, segment.startSec);
        return (
          <a
            key={segment.id}
            href={href}
            className="sgc-item"
            title={`Play from ${formatTime(segment.startSec)}`}
            onClick={(event) => {
              if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
              event.preventDefault();
              event.stopPropagation();
              navigateToUrl(href);
            }}
          >
            <span className="sgc-time">{formatTime(segment.startSec)}</span>
            <span className="sgc-label">{segment.label}</span>
          </a>
        );
      })}
      {more > 0 ? <p className="sgc-more">+ {more} more</p> : null}
    </div>
  );
}

function SegmentCountBadge({ video }) {
  const anchorRef = useRef(null);
  const row = useCardCountRow(anchorRef);
  const summary = useVideoSegments(video?.id);
  const button = summary?.count > 0 ? (
    <PopoverButton icon={<MapPin className="w-3.5 h-3.5" />} count={summary.count} title="Segments" wide preferBelow>
      <SegmentList videoId={video.id} summary={summary} />
    </PopoverButton>
  ) : null;
  return (
    <span ref={anchorRef} className="sgc-anchor">
      {button && (row ? createPortal(button, row) : <span className="sgc-inline">{button}</span>)}
    </span>
  );
}

function SegmentCountSettings() {
  const [faces, setFaces] = useState(readFacesSetting);
  return (
    <div className="sgc-settings">
      <p>
        Video cards show how many segments each video has, in the row with the performer and tag counts. Hover the
        count to list the segments, and click one to play the video from there.
      </p>
      <label className="sgc-check">
        <input
          type="checkbox"
          checked={faces}
          onChange={(event) => {
            setFaces(event.target.checked);
            writeFacesSetting(event.target.checked);
            store.clear();
          }}
        />
        Count face detections too
      </label>
      <p className="sgc-hint">
        Face detection can add hundreds of segments to a video, so they are left out unless you tick this. Saved in
        this browser.
      </p>
    </div>
  );
}

export default { components: { SegmentCountBadge, SegmentCountSettings } };
