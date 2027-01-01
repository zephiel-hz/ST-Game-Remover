# Changelog

---

## [Unreleased]

---

## [3.3.6] - 2027-01-01

### Fixed
* **Blurry Landscape Cover Art on Portrait Game Cards:** Fixed portrait cover fetching for newer Steam games using hashed CDN asset URLs where a transient timeout/error on `IStoreBrowseService` could fall back to a landscape cover (`capsule_616x353.jpg` / `header.jpg`) and permanently cache it as `_portrait.jpg`. Portrait covers now prioritize `library_600x900_2x` (`600×900`), retry each hashed asset candidate independently, store landscape fallbacks separately as `_header.jpg`, and automatically detect and replace poisoned landscape `_portrait.jpg` cache files.

---

## [3.3.5] - 2026-12-30

### Fixed
* **Startup Freeze & Unresponsive UI:** Eliminated lock contention where slow PowerShell TPM / WMI checks could block the UI thread during startup, prevented `lock` + synchronous `Dispatcher.Invoke` deadlocks in realtime chat updates and shutdown, and added startup phase breadcrumbs to freeze diagnostics.
* **False "Downloading" Status in Game Library:** Fixed games (such as Helldivers 2) being stuck as **DOWNLOADING** when already fully installed due to an empty or leftover `steamapps\downloading\<AppID>` folder and no active Steam update flags.
* **Custom Launch Options Reverting After Steam Restart:** Fixed a binary KeyValue bug where integer `ownsdlc` entries in Steam's `appinfo` cache were corrupted into invalid strings containing NUL bytes, causing Steam to drop and re-download the app's default launch configuration instead of keeping your custom executable.

---

## [3.3.4] - 2026-12-29

### Improved
* **Automatic `setManifestid()` Cleanup on Library Add:** Adding a Lua-only game to your library now strips `setManifestid()` lines automatically before saving to Steam folders so games aren't unnecessarily pinned to an older version. Games with bundled `.manifest` files or flagged as version-locked keep their exact `setManifestid()` entries intact.

### Fixed
* **Accurate Manifest Matching in Game Library:** Fixed manifest file resolution for backups to properly detect standard Steam `{depotId}_{manifestId}.manifest` files (with legacy fallbacks), handle formatting variations and commented lines, and prevent duplicate archive entries.

---

## [3.3.3] - 2026-12-27

### Added
* **Game Bypass Backup & Restore:** Applying a Game Bypass now saves a backup of original game files before replacing them, and adds a **RESTORE ORIGINAL** button so you can revert your game back to normal without triggering Steam file verification.

### Improved
* **Cleaner Restore Button Visibility:** On both **Online Fix** and **Game Bypass** pages, the **RESTORE ORIGINAL** button now only appears when a fix/bypass is installed and a local backup is available.
* **More Reliable Steam Restarts & Verify Integrity:** Steam now closes cleanly and restarts normally whenever the app restarts Steam or runs **Verify Integrity**, helping prevent Steam from getting stuck on startup or crashing.

### Fixed
* **Batch Launch Files on Other Drives:** Setting a custom launch option (manually or automatically via Online Fix / Game Bypass) to a `.bat` or `.cmd` file on a drive other than `C:` (such as `D:` or `E:`) now works smoothly without missing-executable or different-drive errors.
* **Online Fix Restore Leaving Files Behind:** Fixed an issue where certain Online Fix files (such as `OnlineFix.ini` and `OnlineFix64.dll`) could accidentally be backed up and restored back into the game folder during **Restore Original**.
* **Saved Manifest Update Errors:** Fixed permission errors when updating hidden tracking files inside game folders.

---

## [3.3.2] - 2026-12-24

### Fixed
* **Realtime Community Presence:** Online users now move between online and offline lists as soon as WebSocket presence changes, stale online names are removed, and Last Seen values refresh without replacing unchanged directory rows.
* **Windows Security Exclusion Verification:** Folder exclusions are now checked against the current Microsoft Defender configuration on every run. The local cache is only used when Defender cannot be queried, so manually removed exclusions are detected and can be restored.

---

## [3.3.1] - 2026-12-23

### Added
* **GitHub Releases GameBypass Storage:** DevView can now upload, download, replace, and delete GameBypass archives in the `zephiel-hz/GameFixes` GitHub repository as an additional storage provider when Cloudflare R2 capacity is limited.
* **Secure Local GitHub Token Storage:** GitHub access tokens can be remembered through Windows Credential Manager, automatically reused for upload and delete operations, and removed at any time with **Clear saved token**.

### Improved
* **Dual-Source GameBypass Catalogs:** GameBypassView, Dashboard, and Big Picture now combine Cloudflare R2 and GitHub Release assets, remove duplicate entries, preserve provider-aware downloads, and sort recent files consistently.
* **Consistent Catalog Loading:** HZ Manifest and Online Fix views now keep their surrounding UI responsive while loading list content, matching the established GameBypass loading behavior.

### Fixed
* **GitHub Bypass Genre & Metadata:** GitHub-hosted bypass entries now retain the remote AppID-aware filename and resolve game name, genre, description, artwork, category, and installation state through Supabase, local cache, and Steam metadata fallbacks instead of displaying the AppID as the genre.
* **Big Picture GitHub Availability:** Big Picture GameBypass shelves and manifest-detail availability badges now detect GitHub-hosted bypass archives and route installation downloads to the correct provider.

---

## [3.3.0] - 2026-12-22

### Added
* **Online-Fix Automatic Local Backup & Restore:** Applying an Online-Fix now backs up overwritten original files (such as `steam_api64.dll`) to AppData before modifying the game folder, so **Restore Original** restores them cleanly offline without relying on Steam Verify Integrity (which can report `0 validated` for games without an ownership ticket).
* **Dual-Source Trainer Picker (`FLiNG` & `H4xMod`):** Game detail pages now search both **FLiNG** and **H4xMod** in parallel, show a **`CHECKING TRAINER...`** indicator while searching, and open a filterable multi-version picker dialog with full **controller & keyboard support**.
* **Linear/Raycast Modal Redesigns & Welcome Screen:** Redesigned `RequestGameModalView`, `CustomizeProfileModalView`, in-app popups, and `WelcomeScreen` (featuring an accurate 2×4 Bento feature grid including **HZ Recomp**), plus minimalist **`On Library`** badges on `HZManifestView`.
* **Controller-Friendly Big Picture DLC Modal:** Big Picture Manifest Detail now shows 4 included DLCs with a **`Show More`** button opening a redesigned Linear/Raycast in-window overlay supporting D-Pad/Stick scrolling, LT/RT fast scroll, and B/Esc close.
* **Steam v42 Sharded `appinfo` Support:** Added read/write and IEEE CRC-32 recomputation support for Steam's v42 (`0x0756442A`) sharded `appinfo_XX.vdf` cache so custom launch options work after Steam's latest update.
* **Silent Steam Launch for All Library Games:** All launch routes (Online Fix, Bypass, and plain games) now launch through Steam silently (`steam.exe -silent -applaunch`).

### Improved
* **Big Picture Mouse & Controller Polish:** Single-click opens items on the **Manifests** grid and opens the already-selected card on **Library / Bypass / Online Fix**; added **`XButton1`** mouse Back navigation; added spotlight hero background hover on **Manifests** cards; fixed vertical mouse-wheel scrolling across **Home** shelves and **Manifest Detail** media/similar strips; fixed horizontal wheel scrolling on the carousel.
* **Consistent Button & Tab Labels:** Aligned Big Picture labels with Desktop mode (`Manifests`, `Online Fix`, `ADD TO LIBRARY`, `REMOVE FROM LIBRARY`, `Re-Add to Library`, `APPLY ONLINE FIX`, `RESTORE ORIGINAL`).
* **Cleaner Settings Changelog:** Removed the **GitHub Releases** button from the Changelog view in both Desktop and Big Picture Settings.
* **Community Chat, Sidebar & Logo Polish:** Added WhatsApp-style date separators in Community Chat, persisted sidebar collapsed/expanded state, added **`All`** category on `GameBypassView`, and enlarged displayed HZ logo sizes across views.

### Fixed
* **External SteamTools Uninstall Detection:** `UnlockerRegistryHelper.IsOpenSteamToolInstalled()` and `SettingsView.DetectSteamtoolsInstalledStatic()` now verify actual DLL files in `SteamPath` instead of trusting leftover `iscdkey` registry keys or stale deployment manifests.
* **Online-Fix Restore Pipe Crash:** Prevented Steam `stalled cross-thread pipe` crashes when restoring Online-Fix by avoiding double Steam restarts and using `StartSteamUriSilent` for fallback validation.
* **DLC Included Filtering:** Filtered base games, empty/dummy depots, redistributables, language packs, activation entries, and placeholder `"DLC {id}"` rows while keeping non-activation keys and real DLCs.
* **UI Freeze & Watchdog False Positives:** Fixed `RenderStabilityPolicy.IsGraphicsPipelineStack` to inspect only the UI thread stack, guarded `d3d9_fallback.flag` creation under a debugger, and fixed `WelcomeScreen` re-entrancy fade freeze.

---

## [3.2.3] - 2026-12-05

### Improved
* **Real-Time Online Users List:** Upgraded community presence to live WebSocket presence tracking so online counts and user status indicators update immediately when members open or close the app (or lose connection), without re-downloading profile avatars on every heartbeat.
* **Auto-Add Installed Recomps to Library:** Installing a game in HZ Recomp (or adding a local build manually) now automatically saves it to your Recomp Library and keeps Home, Catalog, Library, and Saves updated right away.

### Fixed
* **App Update Checks in HZ Recomp Mode:** Fixed automatic startup update checks only running when starting in HZ Lua Manager mode — update checks now run on startup regardless of which workspace you use, and **Updates & Downloads** in HZ Recomp Settings includes a **Check for App Updates** button so you never miss new app releases.

---

## [3.2.2] - 2026-12-05

### Fixed
* **HZ Recomp Alpha, Beta & Pre-Release Installs:** Fixed an issue where some games in HZ Recomp failed to show downloadable Windows builds when the developer only published alpha, beta, nightly, or pre-release builds on GitHub. HZ Recomp now checks the full release list (while still prioritizing stable releases first when available) so you can install pre-release projects directly inside the app.
* **Cleaner Windows Download Selection:** Filtered out source archives, debug symbols, checksums, and non-Windows platform files (Linux, macOS, Android, console packages) when picking downloadable builds, preventing wrong-platform files from blocking Windows installs.

---

## [3.2.1] - 2026-12-05

### Added
* **HZ Recomp Workspace:** Added a built-in **HZ Recomp** mode in the top workspace switcher so verified users can browse, install, and launch classic game recompilations, monitor active downloads, organize game saves and screenshots, track upcoming releases, and submit new recomp requests without leaving the app.
* **BYOC & DMCA First-Run Notice:** Added a 10-second acknowledgement prompt when opening HZ Recomp for the first time to clearly remind users that no game files are provided and a legitimate copy of the game is required.
* **Built-In Mod Manager (Thunderstore & NexusMods):** Added a dedicated **Mods** section so you can find, install, enable/disable, and update mods directly for your installed Steam games — including one-click **Thunderstore** installs (with automatic BepInEx and dependency setup) and **NexusMods** browsing with archive/API Key support — eliminating the need for external mod managers.
* **FLiNG Trainer Downloads on Game Details:** Added automatic **FLiNG Trainer** detection on game detail pages — when a trainer is available for a game, a **TRAINER** button appears so you can save and download the trainer directly to your PC in one click without searching external sites.
* **Dedicated Online Fix & Game Bypass Shelves on Home:** Split **Recent Online Fixes** and **Recent Game Bypasses** into their own visible shelves on the Dashboard so newly uploaded multiplayer fixes and bypasses stand out immediately without digging through separate pages.
* **6 New Dark Accent Themes:** Added **Dark Cyan** (with matching tray/app icon), **Dark Mint**, **Dark Sky**, **Dark Lavender**, **Dark Rose**, and **Dark Peach** in Settings so you can customize the interface with calmer, high-contrast pastel dark palettes.

### Changed
* **Cleaner Home Screen & Better Artwork Visibility:** Removed distracting decorative icons, emojis, and badges from Dashboard sections and cards, matched card title placement with HZ Manifest for visual consistency, and balanced the Featured Game gradient so game artwork stays vibrant while text remains easy to read.
* **Token-Gated Mode Switcher:** The HZ Lua Manager / HZ Recomp switcher now stays hidden until your device token is active, keeping verification and first-time setup screens clean and focused.
* **Unified Theme Support in HZ Recomp:** Connected HZ Recomp screens to your selected app theme so colors, buttons, and cards automatically adapt whenever you switch themes in Settings.

### Improved
* **Responsive Library Card Feedback:** Added smooth scale-and-lift hover animations on Game Library cards so navigating your installed games feels clearer and more responsive.
* **Stronger Cloud & Account Protection:** Kept private service credentials off your PC and routed sensitive cloud and publishing actions securely through server-side verification.

### Fixed
* **Verify Token Title & Cover Corners:** Fixed the top bar mistakenly showing "Dashboard" instead of "HZ Lua Manager" on the Verify Token screen, and fixed the showcase artwork spilling out with square edges instead of following the card's rounded corners.
* **Seamless Featured Carousel Bottom & Corners:** Fixed artwork clipping along the rounded corners and smoothed out the bottom gradient fade of the Featured Game carousel so there is no harsh cutoff against the dark background.

---

## [3.2.0] - 2026-11-28

### Added
* **Adult Category Filter:** Added an **Adult** category filter in the Manifest catalog that only appears when adult content mode is turned on.
* **Carousel Scroll Buttons:** Added left and right arrow buttons to Media Gallery and Similar Games sections on game detail pages for easier browsing.
* **Search Clear Button:** Added a quick clear (`X`) button inside search bars across the app.

### Changed
* **Dashboard UI Redesign:** Updated the Home screen with a refreshed Featured Game banner, clearer section layout, and a modern search bar.
* **Game Library UI Redesign:** Refreshed the Game Library with a full-bleed game showcase hero, cleaner portrait game cards, and a streamlined multi-select bar (Select, Backup, Delete). Access to the separate library details page is temporarily disabled.
* **Manifest Catalog & Detail Pages:** Refreshed the Manifest search and filter bar, rebuilt game detail pages with a full-bleed showcase layout, and upgraded Media Gallery and Similar Games sections.
* **Game Bypass & OnlineFix Redesign:** Updated Game Bypass with interactive provider/DRM category tiles (Ubisoft, EA, Rockstar, Denuvo, Others), unified card grids across Bypass and OnlineFix, and redesigned both detail pages with a full-bleed hero layout and status badges.
* **Token Page Redesign:** Redesigned the Token Verification page into a two-column split layout with a rotating non-adult game cover showcase.
* **Settings & Update Window Redesign:** Reorganized Settings into a cleaner two-column layout with refreshed Bug Report and Changelog popups, and redesigned the Update Available window with clearer version comparisons and a larger release notes reader.
* **Chat, Profile & Admin Popups:** Updated Community Chat, Developer Console, Lua & Manifest Upload popup, and Customize Profile popup with cleaner layouts so everything feels more spacious and organized.

### Improved
* **Faster Manifest Browsing:** Opening the Manifest catalog is now much faster without unnecessary full reloads.
* **Consistent Cover & Artwork Caching:** Unified image caching across game detail pages, galleries, and similar games so artwork loads more smoothly without unnecessary re-downloads.
* **Stronger App & Connection Security:** Sensitive service credentials are no longer stored locally on your PC, keeping app connections and cloud operations better protected.

### Fixed
* **Duplicate Game Cards:** Fixed a bug where game cards appeared twice in the Manifest catalog.
* **Bright Background Readability:** Improved card and background contrast on game detail pages so labels and scores stay easy to read even over bright artwork.
* **Age Rating & Similar Games:** Fixed adult games showing the wrong age badge and ensured Similar Games load reliably when opened from Home.
* **Reliable Local Game Backups:** Fixed an issue where creating or restoring local game backups could fail on some PCs, ensuring local backups work out of the box.

---

## [3.1.11] - 2026-11-20

### Added
* **Backup Game Request Account:** Admins can configure a second account as an automatic backup when processing game requests.

### Fixed
* **Smoother Denuvo Checks:** Checking Denuvo protection no longer pops up unexpected login windows when credentials are already stored.
* **More Reliable Game Requests:** Requests now automatically try the backup source if the primary source does not have the requested game, and avoid resetting valid keys unnecessarily.
* **Settings & Tools Status:** Cleaned up outdated account reset options, kept dropdown menus aligned while scrolling Settings, and improved Steamtools version tracking and clean uninstall/restore behavior.

---

## [3.1.10] - 2026-11-19

### Fixed
* **Steam Launch Options Stability:** Improved how custom game launch paths are saved and made Steam restarts more reliable when applying or restoring launch settings.

---

## [3.1.9] - 2026-11-18

### Added
* **Automatic Steam Launch Setup:** Applying a Game Bypass or Online Fix can now automatically set up recommended Steam launch options and restart Steam for you.
* **Steam Launch Options Editor:** Added an editor in Game Library to manage Steam launch entries, arguments, and backups directly without launching games outside Steam.
* **Flexible Game Actions:** Launch options and uninstall actions remain accessible even for uninstalled games or while a download is in progress.
* **Unified Upload Manager:** Admins can now upload new Lua/manifest files or replace an existing game's cloud folder from a single popup.

### Fixed
* **Faster Duplicate Request Detection:** Duplicate game requests and missing titles are now caught earlier before querying external sources.

---

## [3.1.8] - 2026-11-17

### Added
* **Online Fix & Bypass Availability Badges:** Game detail pages now show when an Online Fix or Bypass package is available for that game.

### Changed
* **Cloud Storage Upgrade:** Moved Online Fix packages and profile pictures to faster cloud storage.
* **Pinned Announcements:** Active announcements now show cleanly below the top bar for verified users.
* **Admin Menu Controls:** Admins can choose which navigation buttons appear in the sidebar for users.

### Improved
* **Cleaner Catalog Grids:** Standardized card spacing and page sizes across all game catalogs.

---

## [3.1.7] - 2026-11-14

### Added
* **Tools Feed & Replies:** Added a searchable Tools posts section with side detail panels, replies, file attachments, and clickable links.
* **Chat Emoji Picker & Reactions:** Added an emoji picker and message reactions in Community Chat.

### Improved
* **Chat Notifications & Device Recognition:** Added unread mention badges in the header and improved hardware recognition while keeping existing activations working.

---

## [3.1.6] - 2026-11-03

### Fixed
* **Instant Catalog Sync:** Adding or removing games, Online Fix packages, or Bypass files now updates across Home and catalog pages right away.
* **Accurate Installed Game Detection:** Uninstalled games with leftover empty folders are no longer falsely marked as installed in your Game Library.

---

## [3.1.5] - 2026-11-03

### Changed
* **Standalone Custom Launches:** Games launched using Custom Launch settings no longer force Steam to start in the background.

---

## [3.1.4] - 2026-11-03

### Improved
* **Faster Startup & Browsing:** Loading the Home page, game catalogs, and cloud file lists is noticeably faster thanks to background loading and better caching.

### Fixed
* **Stopping Custom Games:** Fixed freezes and delays when stopping games launched with custom executables.
* **Game Library Status After Closing Games:** Fixed an issue where games using Custom Launch or Online Fix temporarily disappeared from installed status after closing.

---

## [3.1.3] - 2026-11-02

### Added
* **Clean Browser Cleanup:** Built-in web views now close cleanly in the background and exit properly when you close the app.

### Changed
* **Lower Memory Usage:** Views such as Donate and Token Generator now load only when needed instead of staying open in memory.

### Fixed
* **Faster Requests & Startup:** Reduced unnecessary login checks during game requests, fixed splash screen startup glitches, and fixed removing Lua scripts taking two clicks.

---

## [3.1.2] - 2026-11-01

### Added
* **Better Sorting & "See More" Shortcuts:** Added Name and Date sorting to Game Bypass and Online Fix catalogs, and made Home's "See more" button open catalogs sorted by newest first.

### Improved
* **Smoother Scrolling & Game Titles:** Improved scrolling smoothness in Game Library, reduced image loading stutter, and ensured newly uploaded games display proper titles instead of raw IDs.

### Fixed
* **Missing Covers & Status Icons:** Fixed game covers disappearing when switching pages and corrected error indicators during failed Online Fix requests.

---

## [3.1.1] - 2026-10-24

### Added
* **System Tray Support:** Closing the window now minimizes the app to the Windows tray (with a setting to turn this off) and supports desktop notifications for chat mentions and replies.
* **Featured Games Slider:** Replaced old Home stats with a featured games showcase banner.
* **Online Fix Restore:** Added an easy option to remove Online Fix files and verify original game files through Steam.

### Improved
* **Faster Launch & Lower Network Usage:** Sped up app startup, reduced background server requests, and cut down memory usage for profile avatars.

### Fixed
* **Device Verification Stability:** Fixed an issue where network changes or restarts could make verified devices ask for verification again.
* **Chat Avatars & Clean Uninstalls:** Fixed missing profile pictures in chat bubbles and ensured game uninstalls clean up leftover files properly.

---

## [3.1.0] - 2026-10-20

### Added
* **Custom Launch & Desktop Shortcuts:** Launch games with custom files/arguments, create desktop shortcuts with real game icons, and apply launch tutorials in one click.
* **Publisher & Protection Filters:** Added publisher and DRM category filters (Denuvo, Ubisoft, EA, Rockstar, Others) in Game Bypass.
* **Quick Library Jump:** Jump straight to your installed game in Game Library from Bypass and Online Fix detail pages.

### Improved
* **Faster Game Library Scanning:** Scanning installed games runs smoothly in the background without freezing the screen or losing your scroll position.

### Fixed
* **Download Status & DLC Detection:** Improved live download button states and installed DLC detection accuracy.

---

## [3.0.5] - 2026-10-10

### Added
* **Automatic Antivirus Exclusions:** Automatically adds key app and Steam library folders to Windows Defender exclusions to help prevent false antivirus warnings.

---

## [3.0.4] - 2026-10-08 [HOTFIX]

### Fixed
* **Missing Download Fix:** Fixed an issue where adding certain games from the Manifest catalog failed with a file-not-found error.

---

## [3.0.3] - 2026-10-08

### Fixed
* **Reliable Game Requests:** Fixed expired request credentials causing Game Requests and Denuvo checks to fail, with automatic retries in the background.

---

## [3.0.2] - 2026-10-04

### Added
* **In-App Changelog Viewer:** Added a Release Notes viewer inside Settings with search filtering.

### Changed
* **Instant Offline Status:** Your online status now updates immediately when closing the app.

### Fixed
* **Live Avatar Updates:** Updated profile pictures now show up immediately for other users in Community Chat, and fixed thumbnail and upload timeout issues.

---

## [3.0.1] - 2026-10-03

### Added
* **Custom Profile Pictures:** Upload and crop your own circular profile picture.
* **Backup Format & Chat Announcements:** Introduced the new backup format in Game Library and scrolling pinned announcements in Community Chat.

### Changed
* **Updated Settings Switches:** Refreshed toggle switches in Settings with smoother styling.

### Fixed
* **Clean Patch Extraction:** Improved Online Fix archive handling so game patches extract directly into the right game folder.

---

## [3.0.0] - 2026-09-29 [MAJOR UPDATE]

### Added
* **Community Chat:** Real-time chat with replies, `@` mentions, and user profiles.
* **In-App Game Requests:** Request games directly inside the app with live progress tracking.
* **Color Themes:** Added selectable color themes (Dark Blue, Purple, Green, Red, Pink, Yellow) in Settings.

### Changed
* **Major Interface Redesign:** Refreshed the entire app with modern game cards, cleaner navigation, faster browsing, and custom dark popups.

### Fixed
* **Overall Performance:** Improved app responsiveness and memory usage.

---

## [2.2.3] - 2026-09-20

### Fixed
* **Notifications & Stability:** Restored Discord notification support and improved token validation reliability.

---

## [2.2.2] - 2026-09-13

### Added
* **Bug Report Form:** Added a Bug Report option in Settings to send issues straight to the developers.

### Fixed
* **Connection Drops:** Fixed occasional network disconnects and added a manual SteamTools reinstall option in Settings.

---

## [2.2.1] - 2026-08-23

### Added
* **Built-In Token Generator & More Themes:** Added an in-app token generator and extra color themes in Settings.

### Changed
* **Visual Polish:** Small visual refinements across the app.

---

## [2.2.0] - 2026-08-08

### Added
* **Unlocker Toggle & Donation Page:** Added a quick switch to toggle the unlocker without uninstalling it, plus an in-app Saweria support page.
* **New Genre Filters:** Added Horror, Souls-like, and Roguelike genre filters.

### Fixed
* **General Stability:** Fixed minor bugs and improved app stability.

---

## [2.1.9] - 2026-08-04

### Changed
* **Visual Overhaul:** Redesigned Home, Sidebar, Startup screens, key popups, and game catalog menus with a refreshed Dark Orange look.

---

## [2.1.8] - 2026-07-26

### Added
* **Support Button:** Added a Saweria donation button in the sidebar.

### Changed
* **Faster Cover Loading:** Improved game cover caching in Game Bypass and Online Fix menus.

---

## [2.1.7] - 2026-07-20

### Fixed
* **Adult Content Filter Fix:** Fixed 18+ games appearing on Home even when adult content was turned off.

---

## [2.1.6] - 2026-07-13

### Fixed
* **Catalog Sync Fix:** Fixed missing game entries in the catalog.

---

## [2.1.5] - 2026-07-09

### Added
* **Startup Animation, Library Import & DLC List:** Added startup animation, direct file/archive import in Game Library, and included DLC lists on game pages.

### Fixed
* **Download Reliability:** Fixed occasional download failures in the Manifest catalog.

---

## [2.1.4] - 2026-06-29

### Added
* **SteamTools Updater & Download Counters:** Added a SteamTools update button in Settings and download count badges on game cards.

### Fixed
* **Profile Popup & Badge Alignment:** Fixed profile modal visibility issues and cleaned up genre badge alignment.

---

## [2.1.3] - 2026-06-22

### Added
* **Instant Library Refresh, Category Filters & SteamDB Links:** Added quick library refresh, genre filters, and SteamDB link support in Game Requests.

### Changed
* **Layout Spacing:** Improved Home and Sidebar spacing.

### Fixed
* **Adult Content Filter:** Fixed edge cases where 18+ games were not filtered properly.

---

## [2.1.2] - 2026-05-28

### Changed
* **2-Device Activation & Unlocker Update:** Updated the unlocker service and expanded token activation to support up to 2 devices.

---

## [2.1.1] - 2026-05-24

### Added
* **Latest Uploads, Sidebar & Pagination:** Added Latest Uploads to Home, a navigation sidebar, and paged browsing for large game lists.

### Security
* **Device Activation & Token Check:** Added hardware device binding and startup token verification.

---

## [1.11.4] - 2026-05-17

### Added
* **Game Requests:** Introduced the initial Game Request feature.

### Fixed
* Minor bug fixes and performance improvements.

---

## [1.1.0] - [1.11.3] - 2026-01-29 to 2026-05-15

### Changed
* Regular maintenance updates, catalog updates, speed boosts, and stability improvements across early versions.

---

## [1.0.8] - 2026-01-23

### Added
* Added a Settings option to turn hardware acceleration on or off.

---

## [1.0.7] - 2026-01-21

### Added
* Added drag-and-drop import for game files into Game Library.

---

## [1.0.6] - 2026-01-16

### Added
* Initial public release of HZ Lua Manager.
