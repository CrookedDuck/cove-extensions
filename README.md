# Cove extensions

## Where the settings live

Each extension's settings tab names the Settings group it belongs in (`parentTabKey`). Cove only honours that with [`patches/cove-settings-nav-groups.patch`](patches/cove-settings-nav-groups.patch) applied to a Cove checkout (`git apply`, made against Cove `dae02df`); without it every tab stays under **Settings → Extensions**, as before. The URL (`/settings/<extension>`) is the same either way.

| Extension | Settings group |
| --- | --- |
| Path Parser, Tag Organizer, Tag Thumbnails, Music Finder, Timestamp Trade, AI Server Setup | Data Sources & Data |
| Image Duplicates | Operations, beneath Duplicates |
| Segment Cleanup, Video Check | Operations, beneath Maintenance |
| Gallery Organizer | Library |
| Segment Count | My Settings, beneath Lists & Cards |
| Send to Cadence | Extensions |

The paths below give the patched layout. Title Fixer has no settings; it works from the Videos page. PMVHaven Scraper has none either; it is listed with Cove's other scrapers.

## Cove player: fall back to a transcode instead of "Playback could not reconnect"

Some files the browser cannot play Direct do not raise the error Cove's player watches for. The browser reports them as a network error or just stalls, so the player reloads the file three times and then shows **Playback could not reconnect.**, with nothing in the server log, while picking a resolution such as 1080p from the quality menu plays the file. [`patches/cove-direct-playback-transcode-fallback.patch`](patches/cove-direct-playback-transcode-fallback.patch) makes the player switch to the transcode on its own once Direct has used up its retries while the server is answering. The notice still appears if the transcode fails too, or if you picked Direct yourself. It also switches straight away when the file declares DRM, which Firefox does for MP4s that kept a leftover DRM header (see Video Check below). Apply it to a Cove checkout with `git apply` (made against Cove `dae02df`; it applies together with the settings patch) and rebuild Cove.


## Segment Cleanup

After installing **Segment Cleanup**, open **Settings → Operations → Maintenance → Segment Cleanup** (`/settings/segment-cleanup`). The entry appears while the extension is enabled. Enter specific video IDs or leave the field blank to scan the library for videos with segments.

The preview shows these actions:

- **Repair** extends segments shorter than 1 second to a maximum of 60 seconds from their start. The next distinct segment start or the video end can shorten the range.
- **Delete** removes all segments on selected videos with a start or end outside the video. The panel lists the offending ranges and requires confirmation before deleting.

The extension uses Cove's authenticated video and segment API. Review the proposed changes before applying either action. If an API request fails during a batch, the panel reports the number of completed changes. Use a fresh preview to continue.

### Build on Linux

Clone [Cove](https://github.com/yourcove/cove) into a sibling directory named `cove`. Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./segment-cleanup/package.sh
```

Upload `segment-cleanup/artifacts/SegmentCleanup.zip` through Cove's **Install from ZIP** option.

## Video Check

**Video Check** finds videos that the browser can't play on Direct, so the player has to transcode them while you watch, and converts them to MP4 files that play straight away, like Stash's transcode task. It also finds damaged and very low quality files so that you can remove them. Open **Settings → Operations → Maintenance → Video Check** (`/settings/video-check`) and press **Check library**.

A video needs converting when its file is:

- **Copy into MP4**: in a container the browser can't open (AVI, MKV, FLV…) with a picture and sound it can play. The streams are copied into an MP4 without re-encoding. This is lossless and takes seconds.
- **Convert the sound**: AC-3, E-AC-3, DTS, TrueHD, WMA, MP2 or PCM sound. Cove's player starts AC-3, DTS and TrueHD on Direct and plays them with no sound. The picture is copied and the sound becomes AAC.
- **Re-encode**: a picture the browser can't decode, such as Windows Media, DivX/Xvid, MPEG-2, VC-1, Motion JPEG or 10-bit H.264. The picture is re-encoded to 8-bit H.264 at the quality you set, with x264 or a GPU encoder (NVENC, Quick Sync, AMF, VideoToolbox).
- **Copy into MP4** also removes a **leftover DRM header** (a `pssh` box) from an MP4 whose picture and sound are not actually encrypted. Firefox takes any file with that header as encrypted and waits forever for a decryption key, so it never starts on Direct and Cove ends on **Playback could not reconnect.**, while Chrome plays it. The file check finds the header (press **Check files not checked yet**, or run the scheduled check), and new videos are checked for it when they are scanned. The streams are copied, and the header is blanked in the new file, because newer ffmpeg versions copy it across.

H.264, VP8, VP9 and AV1 in MP4, MOV or WebM play. HEVC and MKV play in some browsers only; tick **HEVC (H.265) plays in my browsers** or **MKV files play in my browsers** if they play on Direct for you. The rules follow Cove's own player (`ui/src/utils/directPlayCapability.ts`).

The convert job writes the MP4 next to the original (same name, or `name.web.mp4` if that is taken), checks its length and streams, and adds it to the same video. Cove then makes it the video's primary file only when it shows the same footage (length and perceptual hash), so covers, previews, sprites, markers and segments stay valid. With **Delete the original after converting** (on by default) the original is then deleted from disk; otherwise it stays as an extra file. If Cove declines the swap, both files stay on the video and the job says why; converting again tries the attached MP4 instead of making another copy.

**For one video, or a few:** open the **Operations** menu (⋮) on a video's page, or select videos in a list, and choose **Check and convert**. Video Check runs the quick file check on each one, then converts the ones that need it with the settings from its page, including **Delete the original after converting**. Damaged files are not converted. A message says what will happen, and the job shows the result for each video.

To automate it:

- **Convert new videos after each scan** converts what a scan adds, in a job that starts after the scan.
- **Convert videos the browser can't play** and **Check video files for damage** are listed with Cove's other tasks, so they can run on a schedule.

**Damaged and very low quality** lists:

- files Cove could not read when it made their covers, or with no picture or length;
- files the file check finds damaged. The quick check decodes a few seconds at the start, middle and end of each file, which finds broken files and downloads that stop early. **Every frame** decodes the whole file. Results are kept per file and checked again when the file changes;
- files with fewer lines than the limit (360 by default; the shorter side, so portrait videos count) or fewer bits per pixel than the limit (0.02 in H.264 terms, weighted for HEVC, VP9 and AV1).

Damaged videos are selected for you; low quality ones are not. Tick the confirmation and press **Delete** to remove the selected videos from Cove and their files from disk, with Cove's own video delete.

Needs ffmpeg and ffprobe (Cove's configured paths, or on `PATH`) and Cove 1.7.0 or newer.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./video-check/package.sh
```

Upload `video-check/artifacts/VideoCheck.zip` through **Install from ZIP**. Tests: `dotnet test video-check/tests` (the ffmpeg tests run when ffmpeg is installed) and `npm test --prefix video-check/frontend`.

## Music Finder

**Music Finder** recognises the music in a video with Shazam and saves the song as the custom field **TrackId** (`Artist - Title`) and its genre as **Genre**. Existing fields with these names are used, also ones imported from Stash (`track_id`, "Track ID").

- **One video**: open the **Music** tab on the video's page. **Identify at the player's position** listens to 12 seconds from where the player is. **Listen to the whole video** listens every 30 seconds and lists each song with its times. Nothing is saved until you press **Save**, which replaces the video's TrackId and Genre.
- **Several videos**: select them and pick **Find music**. The job listens at 5 spots in each video and saves the song heard at most of them. It skips videos that have a TrackId and keeps an existing Genre. A song heard only once is saved only when it matches Shazam's recording exactly in speed and pitch; the job lists the others.
- **The library**: **Find music in every video without a TrackId** in the settings, or the task **Find the music in videos**, which can run on a schedule. Both leave out videos where nothing was found before, until you press **Try … again**.

After listening to a whole video with more than one stretch of music, each stretch is also saved as a segment. The times are as exact as the spacing between the spots. Turn this off, change the spacing and the number of spots, or let jobs listen to whole videos under **Settings → Data Sources & Data → Music Finder** (`/settings/music-finder`).

Shazam has no public API. The extension uses the connection of Shazam's own app, which Shazam's terms don't allow and which can stop working at any time. It asks one question at a time, at least 2 seconds apart, waits when Shazam says there were too many, and stops a job after three videos in a row without an answer. Only a fingerprint of the sound is sent, never the sound or anything about the video. Cove's server needs to reach `amp.shazam.com`.

Needs ffmpeg (Cove's configured path, or on `PATH`) and Cove 1.7.0 or newer.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./music-finder/package.sh
```

Upload `music-finder/artifacts/MusicFinder.zip` through **Install from ZIP**. Tests: `dotnet test music-finder/tests` (the ffmpeg tests run when ffmpeg is installed) and `npm test --prefix music-finder/frontend`. Set `MUSIC_FINDER_SHAZAM_URL` for Cove to use a stand-in for Shazam while testing.

## Timestamp Trade

**Timestamp Trade** gets markers for your videos from [timestamp.trade](https://timestamp.trade) and saves them as segments. It is a port of the [Stash plugin](https://github.com/stashapp/CommunityScripts/tree/main/plugins/timestampTrade). A video is looked up by its StashDB (or other metadata server) ID, or by a timestamp.trade URL it already has.

- **One or several videos**: pick **Get markers** in the **Operations** menu (⋮) on a video's page, or for selected videos.
- **One by one**: the **Timestamp Trade** page (in the navigation, or **Pick markers…** in a video's **Operations** menu or for selected videos) lists the videos that can be looked up. **Look up** shows what the site has before anything is saved: each marker with its time and whether the video has it already, URLs, groups, galleries and pictures. Tick what you want and save it, for one video or for the whole page. Search by title, performer, studio or tag.
- **The library**: **Get markers for videos without any** or **Look up every video** in the settings, or the task **Get markers from timestamp.trade**, which can run on a schedule.
- **Automatically**: shortly after a video gets a new ID, for example from Identify. New galleries are looked up as well. Both can be turned off.

Under **Settings → Data Sources & Data → Timestamp Trade** (`/settings/timestamp-trade`) you choose what happens to videos that already have markers (leave them, add the missing ones, or replace them), which words to leave out or to require, whether to make tags that Cove doesn't have, and whether to save the site's URLs (of every site or only some), groups (movies, with or without making new ones) and gallery links too. These settings also decide what is ticked at first on the Timestamp Trade page. As in the plugin, two markers with the same tag less than 15 seconds apart count as one, and markers at 0:00 are skipped. Replacing deletes markers you made yourself too, but never after an automatic lookup, and detected segments are never touched.

**Fill in galleries** finds galleries without a URL by the MD5 of their zip file (generate MD5s in Cove first) and sets their title, date, details, studio, performers, tags and URLs.

**Share** sends your own markers to the site, where everyone can see them, with the video's title, details, date, URLs, studio, performers, tags, groups that have a URL, galleries, and the files' names, sizes and fingerprints. The descriptions, performers, tags, groups, galleries and files can each be turned off in the settings. Nothing is sent without pressing **Share…** or picking **Share markers** for selected videos, and confirming. Markers that came from the site are not sent back, and what hasn't changed is not sent twice.

The plugin's tags work the same: `[Timestamp: Skip Sync]` and `[Timestamp: Skip Submit]` leave a video or gallery out, `[Timestamp: Tag Gallery]` looks up a gallery that has a URL, and `[Timestamp: Auto Gallery]` on a video saves the site's pictures of it as a gallery in the download folder. On the Timestamp Trade page you can do that for any video.

Not ported: matching and sending funscripts, because Cove has no funscript support, and filling in new groups with a scraper; scrape the group in Cove instead.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./timestamp-trade/package.sh
```

Upload `timestamp-trade/artifacts/TimestampTrade.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Cove's server needs to reach `timestamp.trade`. Tests: `dotnet test timestamp-trade/tests` and `npm test --prefix timestamp-trade/frontend`. Set `TIMESTAMP_TRADE_URL` for Cove to use a stand-in for the site while testing.

## PMVHaven Scraper

**PMVHaven Scraper** gets a video's title, date, details, tags, performers, studio (the uploader), URL and cover from [PMVHaven](https://pmvhaven.com). It is a port of the [Stash community scraper](https://github.com/stashapp/CommunityScrapers/blob/master/scrapers/PMVHaven/PMVHaven.yml). Once installed, **PMVHaven** can be picked wherever Cove offers scrapers: **Scrape / Metadata…** in a video's ⋮ menu, and **Source** in the Tagger view.

- **URL**: reads the video at a `pmvhaven.com/video/…` address. Cove also uses it by itself for videos that have such a URL, for example in Identify.
- **Name**: searches the site by title and lists up to 20 results to pick from.
- **Fragment**: uses the video's PMVHaven URL if it has one, and otherwise its perceptual hash, which also finds renamed and re-encoded files. Generate perceptual hashes in Cove first. Cove doesn't tell a scraper which video it is working on, only its title (or its file name when it has no title), so the hash is used only when no other video has the same one. Leave the title in the fragment as Cove filled it in.

Requests are at least 0.3 seconds apart, and the scraper waits and tries again when the site says there were too many. Cove reads the page of every search result, so a search with 20 results takes about 6 seconds or more.

The Stash file itself doesn't work in Cove: Cove leaves out its `queryURLReplace` step when scraping by URL, and takes `data.tags` for the name of a tag.

### Build on Linux

Install the .NET 10 SDK and `zip`. From this repository root, run:

```sh
./pmvhaven-scraper/package.sh
```

Upload `pmvhaven-scraper/artifacts/PmvHavenScraper.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Cove's server needs to reach `pmvhaven.com`. Tests: `dotnet test pmvhaven-scraper/tests`. Set `PMVHAVEN_URL` for Cove to use a stand-in for the site while testing.

## Segment Count

**Segment Count** shows how many segments a video has on its card, in the row with the performer and tag counts, the way Stash shows a scene's markers. Hover the count (or tap it) to list the segments by start time, with their title or tag, and click one to play the video from there. The list shows the first 50; the count covers all of them. Videos without segments show no count.

Face detections are left out of the count, because face detection can add hundreds of segments to one video. Tick **Count face detections too** under **Settings → My Settings → Lists & Cards → Segment Count** (`/settings/segment-count`) to include them. The setting is saved in the browser.

The cards on a page ask for their counts together, in one request to the extension (`POST /api/extensions/io.github.crookedduck.segment-count/videos`, which needs the videos and segments read permissions). Counts are kept for a minute, so a new segment shows up on the card within a minute or after a reload.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./segment-count/package.sh
```

Upload `segment-count/artifacts/SegmentCount.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test segment-count/tests` and `npm test --prefix segment-count/frontend`.

## DVD Shelf

**DVD Shelf** shows groups as a DVD collection. Each group card keeps Cove's card (title, date, counts) and draws its cover in a portrait case with a spine and a plastic shine, with a soft shadow beneath it. The running time sits on the cover like the duration on a video card: the group's own duration, or the length of its videos and video ranges added up. When a group has a back cover, the case turns over to it while the pointer is on the card. A group without a cover gets a plain sleeve with its name.

The cases show on every group card Cove draws, on the Groups page and elsewhere. The disc button in the Groups toolbar turns them on and off. Under **Settings → My Settings → Lists & Cards → DVD Shelf** (`/settings/dvd-shelf`):

- **Case**: DVD (black, 135 × 190 mm), Blu-ray (blue, with the band on top, 128 × 160 mm), Clear, or a case in the theme's accent colour.
- **Fit more cases in a row** (on by default) makes the cases about a third narrower than Cove's card size, which groups share with videos. The card size slider still scales them. With infinite scroll, or more than 100 groups on one page, Cove lays the rows out itself and the cases keep Cove's card size.
- **Show the back cover on hover** and **Show the running time on the cover**.

The settings are saved in the browser. The back cover only loads once the pointer reaches the card. The cards on a page ask for their back covers and running times together, in one request (`POST /api/extensions/io.github.crookedduck.dvd-shelf/groups`, which needs the groups read permission).

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./dvd-shelf/package.sh
```

Upload `dvd-shelf/artifacts/DvdShelf.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test dvd-shelf/tests` and `npm test --prefix dvd-shelf/frontend`.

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

## Path Parser

**Path Parser** fills in the title, date, studio and performers of images and galleries from their folders. It reads libraries laid out like this:

```
IMAGE_ROOT/performers/PERFORMER_NAME/[any folders…]/[file]
```

- **Performer folder.** The folder below `performers` names the performer. It matches a Cove performer's name or alias. Case, accents and separators don't matter, so `anna-maria` matches "Anna Maria". Cove's performers are never created automatically. The page lists performer folders that Cove doesn't know and has a button for each one that creates the performer from the folder name (`anna-maria` becomes "Anna Maria").
- **Folders below it, and the file name.** These may hold any of the following, in any order:
  - A **date**: `2021-05-03`, `2021.05.03`, `20210503` (including camera names like `IMG_20210503_…`), `24.12.2020`, `2021-05` or `2019`.
  - A **studio**: only studios already in Cove, by name or alias.
  - **Other performers' names**.
  - The **gallery name**.

  The nearest clue wins: the file name first, then the innermost folder.
- **Galleries** get their title from their own folder (or zip). It drops the date, studio, performer names, resolutions such as `3000x2000`, picture counts such as `(120 pics)`, and any words you list.
- **Images** get their title from the file name only if you turn that on. Camera names and bare numbers are skipped.
- **`.noscan`.** A folder that holds a `.noscan` file is left alone, and so is everything below it. You can change the file name in the settings.

**Your own rules.** Under **Parsing rules** in the settings you can add rules that are tried in order on every folder name and file name, before the built-in detection. Each rule is a template such as `{date} {studio} - {title}` or `{title} ({studio}, {date})`, using `{title}`, `{date}`, `{studio}`, `{performer}` (as often as needed) and `{ignore}`. Spaces, `_`, `.` and `-` in a template match any run of those characters. A rule must match the whole name, and it only counts when its `{studio}` and `{performer}` are names Cove knows. Otherwise the next rule is tried, so `{studio} {title}` reads `sunset-studios-red-dress` as Sunset Studios with the title `red-dress`. Start a rule with `re:` to write a regular expression with the named groups `title`, `date`, `studio` and `performer`. A rule can apply to folders, file names or both, and the built-in detection is an entry in the same list: new installs start with it as the only rule, and you can move it or switch it off but not delete it. Three options split titles into words: **Split words at capital letters** (`PascalCase` → `Pascal Case`, `camelCase` → `camel Case`), **Split dashed words and capitalise them** (`dashed-name-string` → `Dashed Name String`) and **Split run-together words** (on by default). The last one splits names written as one lowercase run, such as `mybigfatgreekweddingsusanrose`, into common English words and names Cove knows (performers, studios and tags), so it reads the title "My Big Fat Greek Wedding" and the performer Susan Rose. It only splits a word of at least 6 letters when every piece is a known word, so foreign words and unknown names stay as they are. The word list is the first 50,000 entries of [wordninja](https://github.com/keredson/wordninja)'s (MIT, see `path-parser/data/WORDS-LICENSE.txt`). Names are always matched to Cove's performers and studios with spaces, case and dashes ignored, so `AnnaMaria`, `anna-maria` and `Anna Maria` all find Anna Maria. A `{title}` that a file-name rule reads is used even with image titles turned off. **Try a path** shows what the rules on screen read from a path, segment by segment, before you save.

By default it only fills empty fields, adds performers but never removes them, and skips items marked organized.

Open **Settings → Data Sources & Data → Path Parser** (`/settings/path-parser`) to save the settings and preview what would change. **Save and preview** reads every gallery (or image) below a performers folder, with a progress bar and a Stop button, and says how many matched and what will change. Each row shows the item's path and every field before and after, the old value crossed out above the new one. Tabs split the rows into Will change, Unknown performer folder, Skipped (`.noscan` or organized) and Nothing to do, and a filter narrows them by folder, file or title. Every row that changes has a checkbox, ticked to start with; untick the ones to leave alone, or use the box in the header to tick or untick every row in the current tab and filter. **Apply** fills in the ticked items that the tab and filter leave on screen. It also adds a **Fill in images and galleries from their folders** task. With **Fill in new items after each scan** turned on, it handles new images and galleries a few seconds after a scan adds them.

Note: a scan exclude pattern of `**/.noscan` only skips the `.noscan` file itself. Cove still imports the images next to it. To keep a folder out of Cove entirely, put a `.coveignore` file with the line `*` in it.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./path-parser/package.sh
```

Upload `path-parser/artifacts/PathParser.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test path-parser/tests` and `npm test --prefix path-parser/frontend`.

## Gallery Organizer

**Gallery Organizer** replaces Copy Gallery to Images and Gallery Folders. For each gallery, by default only galleries marked organized, it does two steps:

1. **Copy to images** puts the gallery's performers, tags, studio, date and photographer (and code and details if you turn them on) on every image in it.
2. **Move to folders** moves the gallery's images into a folder named after the gallery, for example `IMAGE_ROOT/Sunset Studios/2021/Red Dress/` or `IMAGE_ROOT/PERFORMER/sunset-studios/red-dress/`. Every file keeps its name.

Either step can be turned off. It runs only when you press it:

- **On a gallery's page**, press **Copy & move** next to **Edit**.
- **In the galleries list**, select galleries and press **Copy to images and move** in the selection bar.
- **Under Settings → Library → Gallery Organizer** (`/settings/gallery-organizer`), press **Save and preview**, then **Apply to … galleries**.

**The preview** checks every matching gallery and shows its progress as it goes (`Checked 150 of 430 galleries…`). It starts with the totals: how many galleries matched (and how many Cove has in all), how many will change, how many images get details and how many files move, and how many lack a value the template needs or need attention. Tabs with counts (**Will change**, **Needs attention**, **Missing a value**, **Nothing to do**) and a filter by name or folder narrow the list. Each row shows how many images get details and the gallery's folder now, crossed out, above its new folder. **Show files** lists example file moves and every file that stays behind, with the reason. **Apply** works through the galleries that will change in batches, with a progress bar, and records them as one run for Undo.

**Copy to images.** Tags and performers are added, never removed. Studio, date, photographer, code and details only fill empty fields, unless you turn on **Replace values the image already has**. Images marked organized are skipped unless you turn that off. An empty field on the gallery never clears the image's value.

**The folder template** works like the Renamer extension's: `$token`s, optional groups `{ … }` that disappear when every token in them is empty, `/` between folder levels, and `$$` for a dollar sign. **A gallery missing a token is skipped**: with `$studio/$gallery`, galleries without a studio stay where they are, and the preview and message say what they lack. Put a token in `{ }` to make it optional instead: `{$studio/}$gallery` puts galleries without a studio straight under the starting folder. You can turn the skipping off, and then a level whose tokens are all empty is left out. The tokens describe the gallery: `$gallery` (its title, or its folder or zip name when it has none), `$title`, `$folder` (its current folder or zip name), `$studio`, `$parentStudio`, `$performers`, `$performer` (the first one), `$tags`, `$date`, `$year`, `$month`, `$day`, `$code`, `$photographer` and `$id`. Performers and tags are sorted by name and joined with `, ` (both changeable), three at most by default. Characters that folder names can't hold are removed, and a `:` becomes ` - `. **Write token values in** changes the case of every token's value: as they are, lowercase, UPPERCASE, Title Case, kebab-case (`My Big Fat Greek Wedding` becomes `my-big-fat-greek-wedding`) or snake_case (`my_big_fat_greek_wedding`). Text you type in the template stays as typed. The settings page shows what the template gives for your recent galleries as you type, with the current folder crossed out above the new one.

**Under** is where the template starts: by default the Cove library folder the files are in now, or one of your library folders.

**Keep the first … folders below the library folder** keeps folders such as a performer folder and starts the template below them. For a library laid out as `IMAGE_ROOT/PERFORMER/any/sub/folders/…`, set it to 1 and use `$studio/$gallery`: a gallery in `IMAGE_ROOT/Anna/2021/old set/` moves to `IMAGE_ROOT/Anna/Sunset Studios/Red Dress/`. Each performer folder keeps its own files, so a gallery with files in two performer folders gets a folder in each. Files that aren't that deep stay where they are, and the kept folders are never deleted.

How it handles the awkward cases:

- **Zip galleries** move as one zip, with the zip's name unchanged. Cove keeps reading the images inside it.
- **An image in several galleries** moves with the gallery whose folder it is in, and stays put for the others. If it's in no gallery's folder, it stays where it is and the message says so.
- **Name collisions.** A file is never renamed or overwritten. When the new folder already holds a file with the same name, or two files of the gallery have the same name, that file stays where it is and the message lists it.
- **Two galleries with the same name** never share a folder: the second one is left alone with a hint to add `$id` or `$date` to the template.
- **Gallery folders.** A gallery made from a folder is linked to its new folder, so Cove's scan doesn't make a second gallery for it. A gallery without a folder is linked too unless you turn that off. Files left behind (see above) can still become a gallery of their own if **Create galleries from folders** is on in Cove.
- **Empty folders** that the move leaves behind are deleted, unless you turn that off. Folders with anything left in them (such as a nested gallery's folder, or files that aren't images), library folders and the kept folders are never deleted.

**Dry run** is on when you install it: the gallery button then reads **Copy & move (dry run)** and the bulk action only reports what it would do, such as `Dry run, nothing was changed. Would update 3 of 4 images in “Beach Day” (performers on 2, tags on 3, studio on 1). Would move 4 image files of “Beach Day” to /data/images/Sunset Studios/Beach Day.` Turn it off to apply. **Undo the last run** in the settings moves the files of the last run back and points the galleries back at their old folders; details already copied to images stay. The last 20 runs are kept.

**Coming from Copy Gallery to Images or Gallery Folders:** Gallery Organizer keeps its own settings, so set the template and fields again. Undo any Gallery Folders run you may still want to take back before you uninstall Gallery Folders, because its undo history stays with it.

### Build on Linux

Install the .NET 10 SDK and `zip`. From this repository root, run:

```sh
./gallery-organizer/package.sh
```

Upload `gallery-organizer/artifacts/GalleryOrganizer.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test gallery-organizer/tests`.

## Image Duplicates

**Image Duplicates** finds images that look the same and keeps the best copy of each. Cove's own Duplicate Finder only covers videos. This extension compares the perceptual hashes Cove already stores for images, so it finds copies that were resized, recompressed, saved in another format or slightly cropped. Images without a hash are not compared. The page says how many there are and has a button that starts Cove's **Generate → Image perceptual hashes** job.

Open **Settings → Operations → Duplicates → Image Duplicates** (`/settings/image-duplicates`), pick how alike the copies must be and press **Find duplicates**:

- **Exact** (same hash), **Very close** (up to 4 bits apart, the default), **Close** (8 bits: lightly edited copies too) or **Loose** (12 bits: expect similar shots that aren't copies).
- **Compare details** (on by default) takes a second look at every match. The 64-bit hash only sees an 8 × 8 summary of the picture, so two shots of the same pose with a different facial expression or a moved hand often share a hash. The check shrinks both images to 96 × 96 grey pixels with the ffmpeg Cove already uses and compares them in small overlapping blocks, ignoring brightness and contrast. Resized, recompressed and converted copies pass; a changed mouth or eye doesn't. A watermark or a crop changes a block too, so turn the check off to find those copies. Images inside zips are matched by their hash alone.
- **Only below folder** limits the search to one part of the library.

Every copy in a group must be within the distance of the kept image itself, not only of another copy, and must have the same shape (aspect ratio within 5 %).

Each group shows its images side by side with their resolution, file size and format, how much is filled in, and how far each one's hash is from the kept image. The best value in each row is marked. The kept image is chosen by the most pixels, then the larger file, then a lossless format, then more tags, performers and galleries, then organized, then the oldest. **Keep this one** picks another. Every group is ticked at first. Untick the ones to leave alone, or use the box above the list for every group the filter shows. **Not duplicates** hides a group from later searches until a new image joins it.

**Resolve** works on the ticked groups that the filter leaves on screen. For each group it adds the copies' tags, performers, galleries and URLs to the kept image, fills its empty title, date, studio, code, details and photographer, carries over organized, and points gallery covers at it. Cove's own image delete then removes the copies, with their thumbnails. Choose what happens to the copies' files:

- **Delete the copies' files** (default) frees the space.
- **Keep every file** moves the copies' files onto the kept image as extra files. Nothing is deleted from disk, and the next scan doesn't add them back.

Ratings, likes and play history of the removed copies are not carried over.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./image-duplicates/package.sh
```

Upload `image-duplicates/artifacts/ImageDuplicates.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test image-duplicates/tests` and `npm test --prefix image-duplicates/frontend`.

## AI Server Setup

**AI Server Setup** gets the AI server running that skier233's [AI extensions](https://github.com/skier233/AI.Extensions) (AI Core, AI Faces, AI Tagging, AI Visual…) send media to ([nsfw_ai_model_server](https://github.com/skier233/nsfw_ai_model_server)), and points AI Core at it. Open **Settings → Data Sources & Data → AI Server Setup** (`/settings/ai-server-setup`). AI Core must be installed. The page has two tabs.

### Rented GPU (vast.ai)

1. Paste a [vast.ai API key](https://cloud.vast.ai/manage-keys/). Cove checks it and shows the account's credit. The key stays on the Cove server.
2. Add the model files you downloaded from the [AI models page](https://github.com/skier233/nsfw_ai_model_server/wiki/AI-Models) (the zips as they are, plus `.lic` license files for SubscribeStar models). Cove keeps them and copies them to every machine it rents.
3. **Find machines** lists single-GPU offers whose driver supports CUDA 13 (the AI server's PyTorch build needs it), cheapest first, with their download speed and traffic price. **Rent** asks for confirmation, then Cove:
   - waits for the machine to boot, gives it Cove's own SSH key (made once, kept in the extension's data folder) and logs in;
   - uploads its setup scripts and the model files, installs Python 3.12 and the AI server (the latest release, a few GB from PyPI and PyTorch's index, 5–10 minutes the first time), unpacks the models and starts the server;
   - opens two tunnels over that one SSH connection: a port on Cove's computer that leads to the AI server, and a port on the machine that leads back to Cove;
   - points AI Core at `http://127.0.0.1:<port>` and adds a path mapping for each library folder to this extension's media URL, keeping a copy of AI Core's earlier settings (**Undo** puts them back).

The AI server is never exposed on the internet, and Cove does not need to be reachable from outside. The AI server reads each video from Cove through the tunnel (`GET /api/extensions/io.github.crookedduck.ai-server-setup/media/<secret>/<folder number>/<path>`), which answers only for files in Cove's library and only with the secret. It reads whole files, so your upload speed limits how fast large videos go, and vast.ai may charge for the machine's download traffic (shown per offer). The server reads videos and audio over HTTP itself; for images the setup starts it through a small launcher that downloads `http://` images before decoding them.

The machine card shows the setup log, the GPU time and cost so far, and the AI server's own log. **Stop** ends GPU billing and keeps the disk (storage is still billed) so **Start again** skips the install, as long as vast.ai still has that GPU free. **Destroy** ends billing completely. Cove stops (or, under **Options**, destroys) the machine after 20 minutes without AI work, judged by the AI server's count of open requests and by media requests. If Cove is shut down or loses its network, a watchdog on the machine stops it itself after the idle time plus 10 minutes, using the instance's own vast.ai key. When Cove restarts it connects to the machine again.

### Your own computer

For an AI server on the computer that runs Cove, or on another one on the network such as a desktop with a better GPU. The tab shows the install steps for Windows, Linux or Docker (with a `docker-compose.yml` that mounts the library folders read-only and the matching path mappings), checks the server from Cove's side and lists its models, and connects AI Core. A server on another computer can read the files from a shared folder (enter where each library folder is on that computer) or have Cove send them over the network through the same media URL; images need a shared folder there.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./ai-server-setup/package.sh
```

Upload `ai-server-setup/artifacts/AiServerSetup.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. The zip ships SSH.NET and BouncyCastle, so Cove needs no `ssh` program. Tests: `dotnet test ai-server-setup/tests`, `npm test --prefix ai-server-setup/frontend` and `python3 -m unittest discover -s ai-server-setup/tests -p 'test_*.py'`. The scripts the rented machine runs are in `ai-server-setup/remote/`. `COVE_VAST_API_URL` points the extension at another vast.ai API address, for testing against a stand-in.

## Tag Organizer

**Tag Organizer** sorts your tags into groups such as Acts, Positions, Location and Music, merges spellings of the same tag, and moves lasting performer traits (tattoos, hair colour) from videos to their performers. Open **Settings → Data Sources & Data → Tag Organizer** (`/settings/tag-organizer`). Nothing changes in Cove until you apply, and every run can be undone.

The page works in four steps, each reviewed and applied on its own, because merging first gives the later steps the tags that stay. After each apply Cove is scanned again.

- **Setup.** **Scan** reads every tag with its aliases, group, parents, uses and StashDB tag. StashDB's tags and categories are read once (about 30 requests, with the StashDB address and key set under **Settings → Metadata servers**) and kept for a day. Each tag is marked **StashDB** (it has a StashDB remote ID), **Scraper** (its links came from scrapers) or **Own**. Below are the groups your tags go into, in the order Cove shows them on a video: Acts, Positions, Finish, Cast, Location, Surfaces (what the action is on, in or against, like StashDB's Surfaces category), Scenario, Wardrobe, Accessories, Fetish, Style, Camera, Music, Performer traits and Library to start with. A default group added in a later version joins a saved plan and takes its keywords from the groups that had them. Rename, reorder, recolour, add or remove them. A group's keywords are the ones you list (commas or new lines between them) and the names and aliases of the StashDB tags in the categories that go to the group, so a tag you made yourself called "Spooning Sideways" goes to Positions like StashDB's Spooning. A group can reuse a tag group Cove already has (one with the same name is reused on its own). Tick **Act timing** on groups whose tags come from timed segments (Acts and Positions): those tags get a minimum segment length (20 seconds by default). The **StashDB categories** table says which group each StashDB category goes to.
1. **Merge.** Tags that are one tag are merged: the same spelling once case, spaces, dashes, accents and `Category:` or `AI:` prefixes are ignored, or names StashDB has for the same tag (the tag it is linked to, or its name or an alias). Each set merges into the tag linked to StashDB, else the one already named as StashDB names it, else the most used, and that tag is renamed to StashDB's name when it is spelled differently (the **StashDB names** tab). Tags linked to different StashDB tags are never merged. A tag spelled one or two letters off a tag with three times its uses (and at least 3), or off a tag linked to StashDB, is suggested to merge into it, marked unsure. Cove moves the links, keeps the merged names as aliases and rewrites saved filters; a renamed tag keeps its old name as an alias, so searches and Cadence's montage rules still find it. Keys: M merge, R rename, K keep.
2. **Split.** A tag whose words are all other tags you have ("Reverse Cowgirl Anal" is Reverse Cowgirl and Anal, longest part first, with filler words such as "and", "in" and "sex" ignored) is suggested to split into them; it is marked unsure when the parts are in the same group or StashDB has the tag as one. The parts go on the tag's videos, performers, images and galleries; on its video segments the part in Acts, then Positions, becomes the segment's tag and the others become extra tags; then the tag is merged into that part, which keeps its own names, remote IDs, parents and children. Keys: S split, K keep.
3. **Group.** Each tag goes to a group from its Cove group, its StashDB category, its parent's group or a keyword. Unused tags are deleted, and a trait-group tag on videos is suggested to move to performers: to the woman of each video by default when there is exactly one, so a video with two women keeps the tag; you can pick the man, every female or male performer, everyone, or only videos with one performer instead. Scraper tags on three items or fewer are marked unsure. Then: create the groups, set groups, set parents, minimum segment length, move performer traits, delete unused tags. Keys: 1–9 and 0 pick a group, P parent, D delete, L leave.
4. **Tidy.** Thins out aliases and fixes messy names. Cove finds a tag for a scraped name by its name or an alias, trimmed and ignoring case only, so the suggested aliases to remove are those spelled like the name or another alias apart from spaces, dashes, accents or a prefix, and misspellings (one letter off from 5 letters, two from 10; names with digits never count). Aliases StashDB lists for the tag are never suggested. Names get their spaces trimmed and squeezed, and an all-lowercase name gets capitals ("big  tits" → "Big Tits"), without keeping the old spelling as an alias. Click an alias to remove it or keep it. A scraper that sends a removed spelling makes a new tag, which the next Merge suggests merging back. Keys: T tidy, K keep.
- **History.** The last 20 runs. **Undo** takes back the newest run: groups, parents, names, aliases, segment lengths and trait moves go back, and merged, split and deleted tags are made again from a record taken just before, with their aliases, parents, group and remote IDs, and put back on their videos, performers, images, galleries and split segments. Segments that moved to the surviving tag in a merge stay there, and links added after the run stay.

In each step, tabs split the rows, filters narrow them by name or alias, source, uses and confidence, and the side panel shows example videos and similar names. **Accept** takes a suggestion; tick rows to accept many at once. ↑ ↓ move, Enter accepts, Backspace takes the decision back. Decisions are saved as you go, and only tags with a decision change. Problems block Apply: a new name another tag already has, parents that go round in a circle or more than three levels deep, a merge into a tag that is deleted or split.

Changes go through Cove's own tag, video and performer API, as you, so Cove's checks apply. The server side reads tags straight from Cove's database and keeps the plan and the history.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./tag-organizer/package.sh
```

Upload `tag-organizer/artifacts/TagOrganizer.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test tag-organizer/tests` and `npm test --prefix tag-organizer/frontend`.

## Title Fixer

**Title Fixer** finds videos whose title is only the file name, often just random characters, and lets you type proper titles one after another.

**Find them.** The Videos page gets the filter **Title Fixer: Problem**. It combines with Cove's other filters and can be saved like them:

- **Any problem**: random characters and untidy file names together. For a video without a title, the file name that Cove shows in its place is checked.
- **Random characters**: no readable words, such as `aB3kf9QzLm`, `9f86d081884c7d65`, `VID_20210503_142233`, `decrypt_2026-09-15-01_793765_decrypted_output` or a bare number. Words that cameras and tools add (`output`, `converted`, `decrypted`…) don't count as readable. The title counts whatever the file is called, unless someone could have typed it (`1917`, `Krzysztof`).
- **Untidy file name**: has words, but also dots, underscores, resolutions, site names or ids, such as `Red.Dress.1080p.WEB.x264-GRP`. If the file has another name by now, only underscores or dots in place of spaces count.
- **Same as file name**: every title that equals the name of one of the video's files, also when it reads well (`Red Dress`), and videos without a title.

Use **≠** for the opposite. The check knows English words and the letter patterns of European names, and leaves other scripts alone. Short random names that could be a word (`wovona`) can be missed, and a rare name can be taken for noise.

**Fix them.** Press **Fix titles** in the Videos toolbar. It goes through what the list shows, with your filters, search and order, and narrows it to titles that need fixing. You can also select videos and press **Fix titles** in the selection bar, or choose **Fix title** in the **⋮** menu of a video's page.

- **One by one** plays the preview clip (or shows the cover) next to the title field, which already holds the best suggestion. Press Enter to save and go to the next video. Page Down skips, Page Up goes back, Alt+1 to 9 picks a suggestion and Escape closes. Click a performer, the studio, the date or a tag to add it at the cursor.
- **List** shows 24 videos at a time with a title field each. Enter saves one row, **Save N titles** saves all that are filled in.
- **Undo** takes back the last save. **Keep as it is** takes a video off the list with the title it has.

Suggestions come from the title stored in the video file, the tidied file name (`mybigfatgreekwedding` becomes "My Big Fat Greek Wedding"), the video's web addresses, its folder, and its performers with the studio or date. A folder with more than three videos and the performers are offered but not filled in.

Files are not renamed. Cove gives an extension filter two seconds and at most 50,000 videos; 49,000 videos took under a second in a test. If a larger library reports a limit, narrow the list with another filter first. Reading the title inside a file needs ffprobe (Cove's configured path, next to its ffmpeg, or on `PATH`).

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./title-fixer/package.sh
```

Upload `title-fixer/artifacts/TitleFixer.zip` through **Install from ZIP**. Needs Cove 1.7.0 or newer. Tests: `dotnet test title-fixer/tests` and `npm test --prefix title-fixer/frontend`.

## Tag Thumbnails

**Tag Thumbnails** finds a picture for every tag that has none. Open **Settings → Data Sources & Data → Tag Thumbnails** (`/settings/tag-thumbnails`) and press **Find pictures**.

Each tag's picture comes from its best video or image. **Pick from the** sets what "best" means:

- **Best overall**: your rating counts most, then likes, plays and watch time. A video you rated low comes after unrated ones.
- **Best rated**, **Most played**, **Most liked** (O count), **Most watched** (total watch time), **Recently played**, **Newest**, or **Random** (press **Shuffle** for other picks).

Ratings, plays and likes are those of the signed-in user.

**Picture** sets which frame is used:

- **Frame of the tag, else the cover** (default): when the video has a segment with the tag, the frame at the start of that segment, so the picture shows the tag happening. Segments you marked come before detected ones. The frame is taken from the video file at full resolution with ffmpeg (Cove's configured path, or on `PATH`), not from Cove's segment picture, which is a small sprite tile until Generate makes segment covers. VR videos and files inside a zip use Cove's picture. Other videos give their cover.
- **Cover**: the video's cover.
- **Only frames of the tag**: only videos with a segment for the tag.

Options:

- **Use tagged images too**: images with the tag are candidates as well. Two of each tag's candidates are kept for its images (eight in **Find picture**), so videos with many plays don't push them out.
- **Use the videos of sub-tags**: a tag with no videos of its own, such as a parent tag, takes its picture from its sub-tags' videos.
- **A different video for each tag where possible**: when one video is the best for many tags, each tag takes the next best video that no other tag uses. Tags with the fewest videos choose first.
- **Quality**: leaves out videos and images below a resolution (360p up to 4K). It reads the shorter side of the sharpest file, so a 1080×1920 portrait video counts as 1080p. Files Cove has no size for stay in. The tag page's **Find picture** has the same choice.
- **Tags**: tags without a picture, or also tags with only a scraped picture (from StashDB or a scraper). A picture you chose yourself is never replaced.

The preview shows the pick for each tag and up to seven other candidates. Click a candidate to use it, or clear **Set** to leave the tag out. **Select all** and **Deselect all** tick or clear every tag, or only the tags that match the search. Press **Set N pictures** to apply them. Cove stores the pictures with its own tag image API. **History** lists every run; **Undo** takes back the pictures of a run that have not been changed since.

On a tag's page, **Find picture** shows the candidates for that one tag. Click one to set it.

### Build on Linux

Install the .NET 10 SDK, Node.js with npm, and `zip`. From this repository root, run:

```sh
./tag-thumbnails/package.sh
```

Upload `tag-thumbnails/artifacts/TagThumbnails.zip` through **Install from ZIP**. Tests: `dotnet test tag-thumbnails/tests` and `npm test --prefix tag-thumbnails/frontend`.
