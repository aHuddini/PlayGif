# Changelog

All notable changes to PlayGif will be documented in this file.

## [1.1.1] - Unreleased

### Fixed
- **The renderer never recovered when its WebView2 browser process died, and every window focus change threw afterwards** (issue #9). There was no `CoreWebView2.ProcessFailed` handler, so a dead browser process left the WebView parented in the theme, the theme's `PART_HtmlDescription` collapsed and `IsInjected` true, and the description area showed nothing for the rest of the session. `BrowserProcessExited` and `RenderProcessExited` now raise `RendererLost`, which detaches (restoring the theme's description), disposes the control and injects a new one created from the same environment, which starts a new browser process. Capped at `MaxRendererRebuilds` (3) per session, after which the theme's description stays. Unresponsive, GPU, utility and sandbox failures are left alone, since they recover by themselves. Every page call now goes through `DescriptionRendererService.Run`, which swallows the `InvalidOperationException` the control throws between the crash and `ProcessFailed` arriving, so `OnWindowActivated`/`OnWindowDeactivated`, `TryInjectAndRender` and the game menu no longer reach `CoreWebView2` directly. `Dispose` no longer reads `CoreWebView2` to unsubscribe, which threw on a dead control.

### Changed
- **The DLL carries the real version.** `AssemblyInfo.cs` hard-coded `0.1.0` and nothing updated it. The csproj now reads `version.txt` into `<Version>` and the SDK generates the version attributes (without the `+<commit>` suffix).
- **Check scripts resolve the build output from their own folder** (`$PSScriptRoot`) instead of an absolute path, so they run from any clone and on CI.
- **Beta workflow** (`.github/workflows/beta.yml`): builds, runs the check scripts and publishes `X.Y.Z-betaN` as a GitHub pre-release from any branch, for reporters to test a fix before it ships. The manifest is never touched, and it refuses a version that is already released.
- Release notes no longer contain a machine-specific Toolbox path.

## [1.1.0] - 2026-11-08

### Fixed
- **Fullscreen descriptions overflowed their area, rendered too large and were cut off at the end.** Playnite lays Fullscreen out at 1080p and scales `PART_MainHost` to the screen (0.83x at 2880x1800 / 200%). `HwndClipper` built its rects from a transformed origin plus untransformed `ActualWidth`/`ActualHeight`, so the clip region was off by the scale factor in both position and size. Rects are now `TransformBounds` of the element, and the region is `(intersect - webViewBounds) * dpi`, which matches how `HwndHost.CalculateAssignedRC` places the HWND. The page also laid out in unscaled CSS px inside a scaled HWND, so `ZoomFactor` is now set to the layout scale, which keeps CSS px equal to the WebView's own DIPs and the reported height correct.
- **Fullscreen injection was torn down and rebuilt on every call.** `IMainViewAPI.ActiveDesktopView` returns `Details` in Fullscreen, so `IsStale()` looked for a `DetailsViewGameOverview` ancestor that Fullscreen never has, and every `TryInjectAndRender` (each game selection while injected) detached and re-parented the WebView. The view provider now returns `null` in Fullscreen.
- **Descriptions built after startup were never detected.** The `Loaded` class handler behind `DescriptionAppeared` (issue #2's path) never fired: WPF only broadcasts `Loaded` to elements with their own handler, style or template trigger for it (`FrameworkElement.ThisHasLoadedChangeEventHandler`). It is replaced by a `SizeChanged` class handler on `Playnite.Controls.HtmlTextView`. `SizeChanged` is raised unconditionally, the first layout (zero width to non-zero) marks the element's arrival, and registering on the type costs nothing for other elements. It also signals when the injected view has gone stale, which covers pages a theme rebuilds.
- **The description rendered blank in content-sized containers** (Aniki ReMake's `<Grid HorizontalAlignment="Left">`). `HwndHost.MeasureOverride` returns the HWND's creation size, which for WebView2 is 0x0, so the container sized itself to zero. The control now measures to the full available width, as wrapping text does.
- **The description appeared mid-animation over neighbouring UI.** A `RenderTransform` slide-in never causes a layout pass, so `HwndHost` left the HWND where the animation's first frame put it. When the WebView becomes visible, or arrives already visible, it is hidden (empty window region) and tracked on `CompositionTarget.Rendering` until its window bounds hold still for 3 frames (capped at 120). It is then placed with `UpdateWindowPos()` and clipped.
- **Converting cached media to MP4 put transparent GIFs on white boxes.** H.264 has no alpha channel. `FindConvertibleMedia` now skips GIFs whose first frame's Graphic Control Extension sets the transparency flag. Only the first frame counts, because optimizers mark later frames transparent to mean "unchanged", which still composites opaque. Files converted by earlier versions keep their white backgrounds until the game's description is reset.
- **Clips were stretched past their real size.** GOG sets `style="width:100%"` on its 600px clips. `setContent` already removed the `width`/`height` attributes and now removes the inline properties too, so the stylesheet's `max-width: 100%` applies.
- **Videos stayed paused after reopening Fullscreen details.** Returning to the list calls `PauseAll`, which suspends playback, and nothing resumed it. Opening details now resumes playback when the renderer is injected.

### Added
- **Fullscreen warm-up.** When the description isn't built yet, the WebView is parked in a hidden, zero-size `Grid` inside the window. `HwndHost` builds its HWND as soon as it is in a window, visible or not, so the core initializes and the selected game's description renders ahead of time, with playback suspended. The first open only moves the WebView. Selections while parked re-render without searching the tree. The search is ~7ms in Aniki ReMake, and `DescriptionAppeared` reports the description when it is built.
- **Theme-placed renderer slot.** Themes can add `<ContentControl x:Name="PlayGif_AnimatedDescription"/>`, the custom element PlayGif already registered. `GetGameViewControl` used to return `null` for it and now returns a `DescriptionHost`, a `PluginUserControl` whose `Grid` holds a named slot element (`PlayGif_RendererSlot`). `TryInject` searches for that slot before `PART_HtmlDescription`. The slot's own `Loaded`/`Unloaded` handlers drive `DescriptionAppeared`/`InjectionLost`; unlike class handlers on theme elements, WPF raises them reliably. The host is `Hidden` rather than `Collapsed` while empty, because a collapsed control is never measured, so its content would never join the visual tree. It turns `Visible` when the WebView joins its `Grid` (`OnVisualChildrenChanged`), so a theme can fall back to its own description with a `DataTrigger` on `Content.Visibility`. `TryInjectAndRender` now returns early in Fullscreen when Fullscreen support is off, since a slot can signal there. A slot that loads after PlayGif has already injected into `PART_HtmlDescription` is only used at the next re-injection.
- **[Theme integration guide](docs/THEME_INTEGRATION.md)** for theme authors. It covers auto-detection, the renderer slot with a fallback pattern, what is handled automatically, and the limitations that come from WebView2 being an HWND.

## [1.0.5] - 2026-11-07

### Performance
- **PlayGif no longer runs on every layout pass in Playnite.** `HwndClipper` subscribed to `LayoutUpdated`, which WPF raises for every layout pass on the dispatcher, not just the WebView's. Each one ran `UpdateClipRegion`: two `TransformToAncestor` walks, a `TransformToDescendant`, `PresentationSource.FromVisual` and `GetDpi`. The region cache only skipped the final `SetWindowRgn`. Other extensions' layout work, theme storyboards and grid scrolling all paid for it, and a theme animating layout paid every frame. The clip now updates on `ScrollChanged` (which also fires on extent changes, so content shifting above the WebView is still covered), `SizeChanged` and the explicit `RefreshClip()` calls.
- **Media downloads run off the UI thread and stream to disk.** `DownloadAllAsync` was started from the UI thread without `ConfigureAwait(false)`, so the cache-size directory walk and each `File.WriteAllBytes` ran on it, and every video was buffered whole into a `byte[]` on the large object heap, whose gen2 collections pause every thread in Playnite. It now runs under `Task.Run` and streams with `HttpCompletionOption.ResponseHeadersRead` + `CopyToAsync` into a `.part` file that is renamed on completion, so a failed download can no longer leave a partial file that passes `File.Exists`.
- **Store fetches no longer resume on the UI thread.** `SteamDescriptionService` awaits use `ConfigureAwait(false)`, so parsing the appdetails JSON and writing the cache happen on the thread pool. This also removes a latent deadlock in **Preview description**, which blocks on `GetRichDescriptionAsync` with `GetResult()`.
- **Visual-tree class handlers are registered on first render** instead of at startup. `EventManager.RegisterClassHandler` runs for every element Playnite loads and cannot be removed, so they now stay out entirely while animated descriptions are off or fullscreen support is disabled.

### Changed
- **The description is display-only.** The WebView2 HWND is disabled with `EnableWindow(false)` when injected. Windows skips disabled windows when hit-testing, so the mouse wheel reaches the theme's `ScrollViewer` directly and the description scrolls at the same speed and smoothing as the rest of the page. Previously Chromium caught the wheel and `shell.html` forwarded the raw `deltaY` (about 100px per notch, unsmoothed), which fought the theme's own scrolling and could make scrolling up feel stuck. Links and text selection in the description no longer respond. The JS wheel forwarding remains as a fallback for an injection that happens before the HWND exists.

### Known issue
- **The description may move slightly out of sync with the page while scrolling.** The WebView2 HWND is positioned on the UI thread while WPF composes on its render thread. `WebView2CompositionControl` would fix it, but copies every animated frame onto the UI thread, bringing back the performance issues this release removes.

## [1.0.4] - 2026-10-21

### Fixed
- **Steam videos did not play for some games** ([#5](https://github.com/aHuddini/PlayGif/issues/5)). Steam pairs each VP9 WebM with an MP4, and for some games that MP4 is **HEVC** (`hvc1`) rather than H.264 — Cyberpunk 2077, Valheim, Dead by Daylight and Trine among them. `PickBestSource` always kept the MP4 and dropped the WebM. WebView2 fails HEVC with `PIPELINE_ERROR_DECODE` even with the Windows HEVC extension installed, so those videos showed a blank player. Measured in PlayGif's WebView2 environment: HEVC 0 frames decoded; VP9 and H.264 both decode with hardware acceleration (`mediaCapabilities.powerEfficient`).
  - MP4 is still preferred. Once cached, its codec is read from the sample entry (`avc1` vs `hvc1`/`hev1`); HEVC loses to the WebM, which with FFmpeg is converted to H.264 like any other WebM.
  - Before the MP4 is cached its codec is unknown, so both sources are kept, MP4 first. A source that loads but fails to decode is not a reason for the browser to try the next `<source>`, so `shell.html` switches on the video's `error` event. This also covers auto-cache being off.
  - A cached WebM wins over an uncached MP4, so a reclaimed HEVC file is not downloaded again on the next render.
  - `ReclaimStaleWebm` is now `ReclaimDroppedSources`: it removes whichever sibling lost (a WebM next to an H.264 MP4, or an HEVC MP4 next to its WebM) once the winner or its conversion is on disk.
  - `scripts/check_source_pick.ps1` covers selection, the codec sniff and reclamation.
- **"Preview description" failed with "The given path's format is not supported"** ([#6](https://github.com/aHuddini/PlayGif/issues/6)). The temp file was named from the raw game name, so names containing `:` or `?` produced an invalid path. The name now goes through `SanitizeFileName`.
- **Fetch description on a large selection crashed Playnite.** `FetchStoreDescription` started every request at once without awaiting, and reported each result in its own `ShowMessage`. Steam rate-limited the burst and thousands of message boxes opened. It now runs sequentially behind one cancellable `ActivateGlobalProgress` and shows a single summary (names capped at 10). The per-game debug-mode popup was removed; **Preview description** carries the same detail.
- **A slow store fetch could overwrite a newer selection.** `TryInjectAndRender` awaited the fetch and rendered regardless of what was selected by then. It now bails if the selection changed.
- **Cancelling the settings dialog did not revert the running services.** `CancelEdit` replaced the `Settings` object, but `MediaCacheService` and `DescriptionRendererService` held the original instance until restart. Saved values are now populated into the existing instance, and the video scale is re-normalized.
- **Links in descriptions.** `target="_blank"` links (Steam's link filter) opened an unrestricted WebView2 popup window; `NewWindowRequested` now opens them in the browser. Navigation that was not user-initiated no longer launches the browser, and `data:`/`about:` navigations are no longer allowed once the shell is loaded — following one replaced the shell page and broke every later render.
- **Theme font size was ignored in comma-decimal locales.** `UpdateTheme` formatted the size with the current culture (`13,33px`). It is now invariant, and the font family is JSON-encoded rather than interpolated into a quoted string.
- **Fullscreen injection blanked the theme's description area.** The ScrollViewer path replaced `ScrollViewer.Content` with the WebView. That unloaded the description element, so it immediately read as a torn-down view, and `Detach` set the content to `null` while `Restore` re-parented an element that still had a logical parent. All injection now goes through `FindHostPanel`: the WebView is inserted beside the description in its nearest non-items-host Panel inside the ScrollViewer, taking the Grid cell and dock of what it sits beside. Desktop injection is unchanged.
- **Description editor could save an empty description.** If `getContent()` threw, `ExecuteScriptAsync` returned `"null"`, which became `""` and was saved. Save now refuses and reports the error.
- **Media picker crashed on a malformed search result.** `new Uri(...)` threw in `SelectionChanged`. URLs are now parsed with `Uri.TryCreate`, and only GIFs are handed to XamlAnimatedGif (GIF-only).

### Added
- **"Replace descriptions that have no media with the store description"** setting (General, on by default) ([#3](https://github.com/aHuddini/PlayGif/issues/3)). The baseline below only covers games that already had a cache; a game with none still auto-fetched over a non-empty custom or Metadata AI description on first view. Turning this off limits auto-fetch to games whose description is empty. Explicit **Fetch description** is unaffected.
- **Web search picker previews video results.** MP4, WebM and `.gifv` results play muted and looping in a `MediaElement`, over the search thumbnail, which stays visible if Windows cannot decode the file (WebM needs the VP9 extension, HEVC its own). Stills preview as their thumbnail.

### Changed
- **Description HTML is sanitized before rendering and editing.** `DescriptionRendererService.StripScripts` removes `script`, `object`, `embed`, `base` and `meta`, every `on*` attribute, and `javascript:`/`vbscript:` URLs (after entity decoding and whitespace removal, as the browser does). It runs on every render and on the editor's initial content, whose page can post messages back to the plugin. `scripts/check_strip_scripts.ps1` covers it.
- **`shell.html` and `editor.html` carry a Content-Security-Policy** (`script-src 'nonce-…'; object-src 'none'; base-uri 'none'`), with a random nonce from a cryptographic RNG on every page load (`WithFreshNonce`). A fixed nonce would be public, and a `srcdoc` iframe parses its script normally rather than through `innerHTML`, so it could carry the nonce and run; `srcdoc` is also stripped. HtmlAgilityPack does not parse exactly as the browser does, so the sanitizer is a first pass; the policy is what refuses injected handlers, `javascript:` URLs and `srcdoc` script regardless of parsing. Verified in WebView2: four attacks that ran without the policy (`img onerror`, SVG `onbegin`, `javascript:` link, `srcdoc` script) all failed with it, while `ExecuteScriptAsync`, which the plugin drives both pages with, kept working. The editor toolbar moved from `onclick` attributes to one delegated listener scoped to the toolbar and media bar, since the policy refuses inline handlers too.

### Performance
- **Only videos near the visible area play.** The IntersectionObserver in `shell.html` never fired: the WebView is sized to the full description and Playnite's ScrollViewer scrolls it, so the page considered every video on screen and decoded all of them. `HwndClipper` already computes the visible slice for its window region; it now raises `VisibleRangeChanged`, relayed through `DescriptionViewMonitor` to `setViewport(top, bottom)`, and the page plays or pauses each video by its rect. `pauseAll` suspends playback so scrolling while a game runs or Playnite is in the background does not restart it.

- **Custom and extension-written descriptions were replaced by the cached store description** ([#3](https://github.com/aHuddini/PlayGif/issues/3)). `TryInjectAndRender` used the cached rich description whenever the cache file existed, so `game.Description` was only ever a fallback. Editing the description in Playnite, or having another metadata extension rewrite it, changed nothing on screen — the underlying metadata was never touched, only the HTML handed to the renderer.
  - The cache is now stamped with the `game.Description` it was derived from, written to `Games/<id>/_baseline.html` alongside it. The cache applies while the stored description still matches that stamp; once it differs, PlayGif renders the stored description as-is.
  - Deliberately not auto-refetched when superseded. `GetRichDescriptionAsync` returns the cache before making a request, so the stale copy would come straight back, and re-downloading would overwrite the description the user just chose.
  - An empty `game.Description` overrules nothing, so the cache still applies to it — auto-fetch behaviour for games with no description is unchanged.
  - Explicit **Fetch description**, **Edit description** and **Reset description** re-stamp the baseline, putting the cache back in charge.
  - PlayGif's own writes to `game.Description` (Add media, Remove media, Repair description links) move the baseline with them, via a single `UpdateStoredDescription` helper, so they do not supersede the cache. A cache that was already superseded stays that way — the helper never resurrects one.
  - Caches written before this version have no baseline. The current stored description is adopted as one on first render rather than discarding a cache the user has been looking at, so those games behave as before until the description is next changed.
- `scripts/check_description_baseline.ps1` exercises the above against the built assembly.

## [1.0.3] - 2026-08-15

Not released on its own; these changes ship in 1.0.4.

### Added
- **Edit description** (right-click → PlayGif). Opens the description in a `contenteditable` WebView2 surface that maps the same `playgif.local` virtual host as the renderer, so media plays while being edited.
  - **Insert at the cursor** from web image search, a direct URL, or a local file. These reuse `PickWebImageUrl` and `DownloadMediaTagAsync`, split out of the existing menu paths, so format detection and caching behave identically — only the insertion point differs.
  - A dialog takes focus and destroys the selection, so the caret is captured before one opens and restored before inserting.
  - Paragraph styles (heading, subheading, quote), text colour, alignment, ordered and unordered lists, horizontal rule, clear formatting, and a raw HTML view.
  - Clicking media shows a floating bar to scale it to 25/50/75/100% or delete it. `getContent` strips the selection class so editor-only state is never saved.
  - Edits are written to the cached description, which is what the renderer reads, creating it when the game has none.

### Fixed
- **Media added from web search rendered as an empty gap.** `DownloadAndInsertMedia` guessed the extension from the URL and defaulted to `.mp4` when the path had none. Image hosts routinely serve GIFs from extensionless CDN paths, so a GIF was saved as `media.mp4` and wrapped in a `<video>` the browser could not decode. The format now comes from the response: magic bytes first, since servers mislabel `Content-Type` and some return `application/octet-stream` for everything, then `Content-Type`, then the URL.
- **`.gifv` links produced nothing.** It is not a format — Imgur serves an HTML page at that URL wrapping an MP4 — so the page was saved as media. `.gifv` is now rewritten to `.mp4` before fetching, and a response that is actually HTML is refused with a message explaining how to get a direct link.
- **Playnite stayed dimmed after closing a PlayGif dialog.** Themes dim the main window while it owns a child, through a `DataTrigger` bound to `HasChildWindow` that sets `Opacity` to `0.4`. That property is only re-evaluated when `WindowManager.NotifyChildOwnershipChanges` is called; WPF does not raise it. Our dialogs opened and closed without it, so the dimming persisted until another dialog happened to refresh it. Both call sites now refresh on close, including when cancelled, via Playnite's notifier with a fallback that raises the bound property directly.
  - The description looked unaffected because it is a WebView2 HWND composited above the dimmed WPF content.

### Changed
- **"Refresh description" is now "Reset description."** It discards the cached description and every cached media file, including media added by hand and any editor changes, so it is named accordingly and confirms first.
- Add media is ordered Search web images, From URL, Local file.
- Web search results show a format badge, highlighted for animated formats.
- The editor shares the renderer's `CoreWebView2Environment` instead of creating a second one with different GPU options, and does not open dialogs from inside the WebView2 message callback.

## [1.0.2] - 2026-08-03

### Fixed
- **Store descriptions are fetched in the user's language** ([#1](https://github.com/aHuddini/PlayGif/issues/1)). The Steam API returns English unless given `&l=<language>`, so PlayGif was overwriting localized descriptions with English text. Playnite's locale is now mapped to Steam's store API names via `Common/SteamLanguage.cs`.
  - Steam's naming is irregular — `koreana` not `korean`, `brazilian`, `schinese`, `tchinese`, `latam` — and an unrecognised value silently falls back to English, which is the failure being fixed. Every code in the table was verified against the live API.
  - GOG takes a BCP-47 locale (`de-DE`) instead, so `FetchGogDescriptionAsync` sends that.
  - Cached descriptions are language-specific. English keeps the original `_description.html` name so existing caches stay valid and are not re-downloaded; other languages get `_description.<lang>.html`.
  - `ClearAllCachedDescriptions` removes every language, so "Refresh description" genuinely refetches after a language change, and `MediaLibraryHandler` strips removed media from every cached language.
  - Unknown or English locales omit the parameter entirely, preserving existing behaviour.

### Fix attempts
- **Descriptions reverting to static text after a restart** ([#2](https://github.com/aHuddini/PlayGif/issues/2)). Injection attempts were capped at 5 on the assumption that retries are spread across user actions. They are not — Playnite fires several `OnGameSelected` events during startup, so in the reporter's log all attempts burned inside 27ms, before Grid view's details panel had been built (`[PART_HtmlDescription] found 0`). Across that log, 18 of 48 sessions never injected and 5 exhausted the cap.
  - The cap is removed, and a `Loaded` class handler raises `DescriptionAppeared` when a description element enters the tree while not injected, so injection happens as soon as the panel is built. This mirrors the existing `Unloaded` handler, making both directions event-driven.
  - Marked a fix attempt because it depends on live startup timing and cannot be reproduced or confirmed outside a real Playnite session.

### Added
- **Convert cached media to MP4** (Settings → General → Cache). Re-encodes cached GIF, WebM and animated WebP/APNG with FFmpeg. A GIF stores every frame as a full image, so the saving is large — 35 GIFs totalling 116 MB converted to roughly 8 MB on the test library — and H.264 is hardware-decoded where GIF is not.
  - Two encoder arguments are load-bearing and must stay together: `yuv420p`, because libx264 otherwise picks `yuv444p` for GIF input which most browsers and hardware decoders will not play; and a scale filter rounding to even dimensions, because `yuv420p` requires them and GIFs are frequently odd-sized. Supplying only one produces a file that looks converted but does not render.
  - Originals are deleted only after the MP4 is confirmed on disk.
- **Repair description links**, alongside the convert button. Runs automatically after a conversion, and separately for anyone who converted before it existed.

### Fixed
- **A pipe deadlock in the FFmpeg conversion path.** `stderr` was redirected but never drained, so FFmpeg blocked once the buffer filled and `WaitForExit` reported a timeout for a conversion that had actually succeeded — the good MP4 was then deleted. Reproduced on a 17 MB GIF. `stderr` is now read asynchronously. This affected the existing WebM path too; it only escaped notice because WebM sources are small enough not to fill the buffer.
- **Descriptions broke after converting media.** `Map()` only resolves remote URLs, so it never saw media added through "Add media" — that is written into the description as a `playgif.local` URL at insert time. After conversion the original was gone and the reference dangled.
- **`<img>` tags were left pointing at MP4 files.** Both repair paths rewrote the raw HTML with a string replace, swapping the extension while leaving the element an `<img>`, which can never play an MP4. Repair then found nothing to do on later runs because the reference already named an existing file. Both paths now parse the HTML and replace the element, and recognise an `<img>` already naming an `.mp4` so descriptions damaged by the earlier repair are recovered. The original `style` attribute is carried over.
- **Links to media that no longer exists are removed.** Clearing the cache deletes the media but leaves the description pointing at it, and there is no MP4 to re-point to, so the dead tag is dropped rather than rendering a broken image. A dead `<source>` takes its parent `<video>` with it.

### Changed
- Injection attempt logging is throttled. It now runs on every game selection until the panel appears, and `extension.log` is shared with every extension.
- The `Loaded` handler sees every element in the application, so its guards are ordered cheapest-first, duplicate events for the same element are ignored (WPF re-raises `Loaded` on re-parenting), and the guard resets in `Detach` so re-injection after a view switch still works.

## [1.0.1] - 2026-07-26

### Fixed
- **Descriptions stopped animating after a view change.** Injection was one-shot: `IsInjected` latched on the first success and `TryInject` early-returns while the WebView already has a parent, so the renderer stayed bound to whichever panel it first attached to. Switching between Grid and Details tears that view down, leaving the renderer drawing into a panel that is no longer on screen. It now detects a stale target, detaches, and re-attaches to the live view.
- **Grid view showed a static description.** Both `GridViewGameOverview` and `DetailsViewGameOverview` declare `PART_HtmlDescription`, and the search took the first match — often the hidden Details copy. Selection now uses `IMainViewAPI.ActiveDesktopView` and picks the candidate under the matching view host.
  - `IsVisible` is not usable for this: themes that wrap the description in a collapsed `Expander` (Harmony, Stardust) make every candidate report `IsVisible=false`, including the one actually on screen. Laid-out size is the fallback.

### Added
- **Video scale is a dropdown.** 100 / 90 / 75 / 50 / 35 / 25%, defaulting to 100%. Lowering it decodes fewer pixels per frame, which is the cheapest way to cut playback cost on slower hardware. Previously a free-text box that accepted values the shell silently clamped away. Saved values that don't match an option snap to the nearest one. The per-game menu now draws from the same `Constants.VideoScaleSteps` list so the two can't drift apart.

- **Theme Support settings tab.** Runs a layout report describing what PlayGif found in the theme's visual tree, reports whether the renderer is attached and which view is active, and links to the log folder. Per-theme compatibility patches will live here if a theme ever needs one.
- **Open debug log folder** menu item and settings button, which selects `extension.log` in Explorer.
- **Known Issues settings tab.** Playnite has no official support for animated descriptions, so the renderer is injected into whatever panel a theme builds; themes vary and other extensions modify the same panel. The tab names the symptoms, lists what a useful bug report needs, and links to the issue tracker and project page. Mirrored as a Known Issues section in the README.

### Changed
- Renderer event handlers (`HeightReported`, `ScrollOverflow`) are wired once instead of per injection, since re-attachment reuses the same renderer and would otherwise stack duplicate subscriptions.
- The scroll handler resolves the parent `ScrollViewer` per frame so it follows re-attachment.
- Verbose injection logging is off by default; Grid view always has two description candidates, so it fired during ordinary browsing.

## [1.0.0] - 2026-07-25

First public release.

### Added
- Animated description rendering via WebView2 — video, GIF, animated WebP, APNG and AVIF play inline.
- Steam and GOG rich-description fetching, per game or in bulk across the library.
- Custom media insertion: local file, direct URL, or web image search, at the top or bottom of a description.
- Media removal that also strips the corresponding tags from the stored and cached descriptions.
- Per-game video scale overrides (25/50/75%) alongside global scale and max-height settings.
- Per-game offline media cache with a configurable size limit.
- Poster-only mode for videos, which keeps GIFs animated.

### Performance
- **MP4 preferred over WebM.** Steam serves each description video as both VP9 WebM and H.264 MP4. The renderer now selects the MP4 and drops the WebM before download, so playback is hardware-decoded on far more hardware and cache size roughly halves.
- Stale WebM cached by earlier builds is reclaimed automatically as games are viewed, once its MP4 replacement is confirmed on disk.
- Orphan WebM (no MP4 published) converts in the background when FFmpeg is available, and plays as-is otherwise.
- Cache size is tracked incrementally instead of walking the game directory once per downloaded file.
- Playback pauses and memory drops to a low target while a game runs or Playnite is unfocused.

### Fixed
- Description text no longer appears clipped at the bottom. Height is measured from the painted box rather than `scrollHeight` alone, and re-measured on layout changes and web-font load instead of on a fixed timer.
- Content no longer shows blank regions while scrolling. The HWND clip region is compared in window-local device pixels, so scroll offsets are never mistaken for a no-op.
- Newly added media appears immediately instead of requiring a game switch.
- Removing media no longer leaves broken-image placeholders behind.
- Removing media from a description no longer silently reverts by re-fetching the original from the store.

### Dependencies
- Newtonsoft.Json 13.0.1 → 13.0.4.
- WebView2 SDK held at 1.0.3124.44 for Windows 10 compatibility; the rendering engine is the system Evergreen Runtime and updates independently.

## [0.1.0] - 2026-04-11

### Added
- Initial project scaffold with Playnite SDK 6.16.0 integration.
- Basic plugin entry point, settings system, and packaging pipeline.
