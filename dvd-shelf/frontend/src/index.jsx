import React from "@cove/runtime/react";
import { extensionFetch } from "@cove/runtime/api";
import { Disc3, Layers } from "@cove/runtime/lucide-react";
import {
  CASE_STYLES,
  backCoverUrl,
  caseRatio,
  createCaseStore,
  createSettingsStore,
  formatRuntime,
} from "./store.js";
import "./style.css";

const { useEffect, useRef, useState, useSyncExternalStore } = React;
const ENDPOINT = "/api/extensions/io.github.crookedduck.dvd-shelf/groups";

async function fetchGroups(ids) {
  const response = await extensionFetch(ENDPOINT, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ ids }),
    timeoutMs: 30_000,
  });
  if (!response.ok) throw new Error(`DVD Shelf returned ${response.status}`);
  return (await response.json()).groups ?? [];
}

const settingsStore = createSettingsStore();
const caseStore = createCaseStore(fetchGroups);

function useSettings() {
  return useSyncExternalStore(settingsStore.subscribe, settingsStore.get);
}

function useGroupCase(id) {
  return useSyncExternalStore(
    (listener) => caseStore.subscribe(id, listener),
    () => caseStore.get(id),
  );
}

// The back cover loads the first time the pointer reaches the card, so a page of covers costs one image each.
function useCardHovered(ref, enabled) {
  const [hovered, setHovered] = useState(false);
  useEffect(() => {
    if (!enabled || hovered) return undefined;
    const card = ref.current?.closest(".entity-card");
    if (!card) return undefined;
    const arm = () => setHovered(true);
    card.addEventListener("pointerenter", arm, { once: true });
    card.addEventListener("focusin", arm, { once: true });
    return () => {
      card.removeEventListener("pointerenter", arm);
      card.removeEventListener("focusin", arm);
    };
  }, [ref, enabled, hovered]);
  return hovered;
}

function CoverImage({ src, alt, loading, onError }) {
  return <img className="dvs-art" src={src} alt={alt} loading={loading} decoding="async" draggable={false} onError={onError} />;
}

function EmptyCover({ title }) {
  return (
    <div className="dvs-art dvs-empty">
      <Layers className="dvs-empty-icon" />
      <span className="dvs-empty-title">{title}</span>
    </div>
  );
}

function DvdCase({ entityId, imageUrl, alt, loading, renderDefault }) {
  const settings = useSettings();
  const details = useGroupCase(entityId);
  const caseRef = useRef(null);
  const [frontFailed, setFrontFailed] = useState(false);
  const [backFailed, setBackFailed] = useState(false);
  const backUrl = settings.flip && details?.back && !backFailed ? backCoverUrl(imageUrl, entityId) : null;
  const hovered = useCardHovered(caseRef, Boolean(backUrl));

  if (!settings.enabled) return renderDefault();

  const runtime = settings.runtime ? formatRuntime(details?.duration) : "";
  const front = imageUrl && !frontFailed
    ? <CoverImage src={imageUrl} alt={alt} loading={loading} onError={() => setFrontFailed(true)} />
    : <EmptyCover title={alt} />;

  return (
    <div
      ref={caseRef}
      className={`dvs-stage dvs-${settings.caseStyle}${backUrl ? " dvs-has-back" : ""}${settings.compact ? " dvs-compact" : ""}`}
      style={{ "--dvs-ratio": caseRatio(settings.caseStyle) }}
    >
      <div className="dvs-case">
        <div className="dvs-flipper">
          <div className="dvs-face dvs-front">
            <span className="dvs-spine" aria-hidden="true" />
            <div className="dvs-sleeve">
              <span className="dvs-band" aria-hidden="true" />
              {front}
            </div>
            <span className="dvs-gloss" aria-hidden="true" />
          </div>
          {backUrl ? (
            <div className="dvs-face dvs-back" aria-hidden="true">
              <div className="dvs-sleeve">
                {hovered ? <CoverImage src={backUrl} alt="" onError={() => setBackFailed(true)} /> : null}
              </div>
              <span className="dvs-spine" />
              <span className="dvs-gloss" />
            </div>
          ) : null}
        </div>
      </div>
      {runtime ? <span className="dvs-runtime">{runtime}</span> : null}
    </div>
  );
}

/** entity.media override: group cards get a case; every other entity and surface keeps Cove's own media. */
function DvdCaseMedia(props) {
  if (props.entityType !== "group" || props.surface !== "card") return props.renderDefault();
  return <DvdCase {...props} />;
}

/** Groups list toolbar: turns the cases on and off without a trip to the settings. */
function DvdShelfToggle() {
  const settings = useSettings();
  const label = settings.enabled ? "Show plain group cards" : "Show groups as DVD cases";
  return (
    <button
      type="button"
      onClick={() => settingsStore.set({ enabled: !settings.enabled })}
      aria-pressed={settings.enabled}
      title={label}
      aria-label={label}
      className={`dvs-toggle min-h-11 rounded-lg sm:min-h-9 inline-flex items-center justify-center gap-1 border min-w-11 sm:min-w-9 px-2 text-sm sm:text-xs transition-colors ${
        settings.enabled
          ? "border-accent/60 bg-accent/15 text-accent"
          : "border-border bg-card/70 text-secondary hover:border-accent/50 hover:text-accent"
      }`}
    >
      <Disc3 className="size-4" />
    </button>
  );
}

function Check({ checked, onChange, children, hint }) {
  return (
    <label className="dvs-check">
      <input type="checkbox" checked={checked} onChange={(event) => onChange(event.target.checked)} />
      <span>
        {children}
        {hint ? <span className="dvs-hint">{hint}</span> : null}
      </span>
    </label>
  );
}

function DvdShelfSettings() {
  const settings = useSettings();
  return (
    <div className="dvs-settings">
      <p>
        Group cards show their cover in a DVD or Blu-ray case, in the Groups list and wherever else Cove lists groups.
        The disc button in the Groups toolbar turns the cases on and off. Saved in this browser.
      </p>
      <Check checked={settings.enabled} onChange={(enabled) => settingsStore.set({ enabled })}>
        Show groups as cases
      </Check>
      <fieldset className="dvs-styles" disabled={!settings.enabled}>
        <legend>Case</legend>
        <div className="dvs-style-grid">
          {CASE_STYLES.map((style) => (
            <label
              key={style.value}
              className={`dvs-style ${settings.caseStyle === style.value ? "dvs-style-on" : ""}`}
            >
              <input
                type="radio"
                name="dvs-case-style"
                value={style.value}
                checked={settings.caseStyle === style.value}
                onChange={() => settingsStore.set({ caseStyle: style.value })}
              />
              <span className={`dvs-swatch dvs-${style.value}`} style={{ "--dvs-ratio": style.ratio }} aria-hidden="true">
                <span className="dvs-swatch-case">
                  <span className="dvs-spine" />
                  <span className="dvs-band" />
                </span>
              </span>
              <span className="dvs-style-label">{style.label}</span>
              <span className="dvs-hint">{style.hint}</span>
            </label>
          ))}
        </div>
      </fieldset>
      <Check
        checked={settings.compact}
        onChange={(compact) => settingsStore.set({ compact })}
        hint="Group cards share Cove's card size with videos. This makes the cases about a third narrower than that size, so a row holds more of them. With infinite scroll, or more than 100 groups on a page, the cases keep Cove's card size."
      >
        Fit more cases in a row
      </Check>
      <Check
        checked={settings.flip}
        onChange={(flip) => settingsStore.set({ flip })}
        hint="Turns the case over to its back cover while the pointer is on the card, for groups that have one."
      >
        Show the back cover on hover
      </Check>
      <Check
        checked={settings.runtime}
        onChange={(runtime) => settingsStore.set({ runtime })}
        hint="The group's own duration, or the length of its videos added up."
      >
        Show the running time on the cover
      </Check>
    </div>
  );
}

export default { components: { DvdCaseMedia, DvdShelfToggle, DvdShelfSettings } };
