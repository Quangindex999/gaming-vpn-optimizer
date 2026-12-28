# Changelog

All notable changes to **Gaming VPN Optimizer** are documented in this file.

---

## [v2.7.0] — Final Refinement Update: UI, Settings & Global Configuration Discovery
### Highlights
- **Split Tunnel Settings**: Simplified `Settings → Split Tunneling` to **Custom WireGuard AllowedIPs** and **Exclude Local Network (LAN)**, moved CIDR guidance into tooltips, and replaced the large amber warning box with a compact capability status (`Subnet-based routing: Supported` / `Per-application routing: Unsupported`).
- **Advanced & Diagnostics Reorganization**: Structured into 5 clean sections (**Privacy**, **Permissions**, **Maintenance**, **Diagnostics**, and **Feature Verification**); Feature Verification is hidden in Standard Mode, collapsed by default in Advanced Mode, and includes live search & status filtering.
- **Windows Optimizer Info Icons & Rollback Cleanup**: Replaced per-row `⋯` menus and whole-row tooltips with a real circular vector **`ⓘ`** icon next to each feature name (tooltip appears strictly on hovering the icon with Description, Impact, State, Support, and Restart note). Preserved individual rollback in an expandable **Manage Backed-Up Settings** section alongside global **Restore Defaults**.
- **Advanced Wi-Fi Band Selection & Read-Back Verification**: Clearly separated **Preferred Band Setting (Driver Preference)** from **Currently Connected Band (Actual Link)**, preserved all 4 band preferences (`No Preference`, `2.4 GHz`, `5 GHz`, `6 GHz` when hardware-supported), added **Restore Driver Defaults**, and implemented mandatory post-change driver read-back verification so rejected changes are never falsely reported as applied.
- **Startup Application Manager Search**: Upgraded the Startup search control with `"Search applications..."` placeholder, real live filtering, a **Clear (`✕`)** button, and auto-hide when the list is short.
- **Dashboard Compact WireGuard Status**: Added a small clickable inline status indicator (`WireGuard Ready · v...`, `Not Installed`, `Needs Update`, `Error`) powered by real runtime/binary integrity checks (clicking opens `Settings → Protocol & DNS`, never exposing file paths).
- **VPN Server Toolbar & Compact Theme Selector**: Separated Primary (`Download`, `Import`) and Secondary (`Scan ▾`, `Import Folder`, `Test All`, `Manage`, `More ▾`) actions with consistent spacing; compacted the Theme popup (`128px`, no green checkmark, high-contrast filled active item).
- **Global VPN Configuration Discovery**: Upgraded `ConfigurationImportManager` to monitor multiple user-approved folders across any drive (with Downloads/Desktop/Documents suggestions, file-write-completion wait to prevent partial reads), added **Scan Common User Folders**, **Scan Selected Folder**, explicit **Scan Selected Drive** (strictly blocking Windows/Program Files/other user accounts), and full **Drag-and-Drop** `.conf`/`.ovpn`/folder import.
- **Automated Regression Suite**: Expanded to **55/55 passing xUnit tests** and 38 verified QA screenshots.

---

## [v2.6.0] — Final UI Cleanup, Single Source of Truth & Session Lifecycle Audit
### Highlights
- **Windows Optimizer State Accuracy**: Toggle switches now initialize strictly from verified Windows configuration state (zero toggle vs. badge contradictions). Added staged `Pending Enable / Pending Restore / Pending Run` indicators, one global **Apply Changes (`N`)** action, and a clean `⋯` contextual menu per row.
- **Wi-Fi Optimizer Overview**: Consolidated Standard Mode into 8 core metrics (`Signal`, `Band`, `Channel`, `Stability`, `Gateway Ping`, `Internet Ping`, `Jitter`, `Packet Loss`) with collapsible **Adapter Details** (`BSSID`, `Driver`, `IP`, `DNS`, `Security`, `Rx/Tx Link Speed`) and concise one-line band recommendations.
- **PC Performance vs. Windows Optimizer Separation**: Removed duplicated Windows optimization checkboxes (`Game Mode`, `Power Plan`, `Background Apps`, `Game DVR`) from PC Performance. Added a compact Hardware Summary with expandable **View Details** and a direct **Open Windows Optimizer →** navigation button.
- **Network Laboratory Compact Empty States**: Eliminated oversized empty charts and blank tables when idle; moved `Probe Count`, `Interval`, `TCP Port`, and `Timeout` into an expandable **Advanced Measurement Options** section.
- **Connection Profiles & History**: Simplified profile cards with active state badges and collapsible **View Details**; redesigned Connection History with 7 localized columns, search, lifecycle status filter (`Active`, `Disconnected`, `Interrupted`, `Failed`), pagination, row details strip, confirmation before clearing, and automatic stale-`Active` reconciliation without ever fabricating end times.
- **Authoritative Settings & Single Source of Truth**: Added `ISettingsStore.SettingsSaved` live synchronization across Settings, Smart Connect, Profiles, and Dashboard. Grouped Settings into *Frequently Used*, *Security Critical*, and *Advanced*; hid Emergency Kill Switch Disable unless Kill Switch is actually active (with explicit confirmation); collapsed optional DNS overrides by default; moved local config/log paths into Diagnostics.
- **UI Simplification & Standard / Advanced Experience Levels** *(consolidated with v2.5.0)*:
  - Added persisted **Standard Mode (Default)** vs. **Advanced Mode** switcher (zero VPN/system side-effects).
  - Simplified Dashboard (single VPN status, direct baseline vs. VPN latency distinction, removed executable path banner), VPN Servers (2 primary actions + **More ▾** menu + selected details strip + clickable `★/☆` favorites), Smart Connect, Roblox Mode, and About (moved Feature Verification Matrix + secret-free JSON Diagnostic Report export to **Settings → Advanced & Diagnostics**).
- **Automated Regression Suite**: Expanded to **53/53 passing xUnit tests** and 38 visual QA captures across Dark, Light, Standard, Advanced, and all 5 Settings tabs.

---

## [v2.4.0] — Adaptive Load Management & Internal Stress Testing
- Added centralized bounded `AdaptiveWorkloadScheduler` with dedicated `CriticalVpn` & `ActiveGaming` fast-lane priority so VPN tunnels, Kill Switch, reconnection, and active Roblox sessions are never throttled or starved.
- Added duplicate task prevention, obsolete scan cancellation, exponential backoff retries, Roblox Gaming Load Guard, and graceful shutdown.
- Added an strictly opt-in **Internal Synthetic Stress Test** module (6 isolated scenarios) with explicit synthetic classification banners.

---

## [v2.3.0] — Proton VPN Assisted Import & Signed WireGuard Manager
- Added dedicated **Proton VPN Assisted Integration** supporting both **Free** and **Paid** accounts via the official Proton downloads portal (never requesting or storing Proton passwords).
- Added `ConfigurationImportManager` with live Downloads folder watcher (`.conf` / `.ovpn`), safe preview, duplicate protection, batch folder import, re-import/replace, vault validation, and DPAPI-encrypted backup/restore with current-user NTFS ACLs.
- Added `WireGuardEngineManager` with version detection, official `download.wireguard.com` origin allowlist, native `WinVerifyTrust` Authenticode + X.509 publisher verification, UAC-elevated install, and repair diagnostics.

---

## [v2.2.0] — Adaptive Performance Optimizer & Low-End PC Support
- Added local-only hardware detection (CPU, cores/threads, RAM, GPU + VRAM, HDD/SSD/NVMe, Windows build, AC/Battery) and multi-factor automatic classification (**Lite**, **Balanced**, **Performance**) with manual override.
- Added **Startup Manager** (safe `StartupApproved` toggle + backup/restore; security/AV/VPN/drivers locked), **Memory Diagnostics** (native `GlobalMemoryStatusEx` & `GetPerformanceInfo`, zero forced RAM cleaners), **Storage Optimization** (SSD/NVMe TRIM-aware), and **Adaptive Runtime Self-Tuning** (lazy page loading, tray throttling, hysteresis pressure detection).

---

## [v2.1.1] — Live Dashboard Chart, Real-Time Windows Theme Detection & Neutral Tray
- Restored Dashboard **Live Connection Quality Chart** (Latency, Jitter, Packet Loss, `1m / 5m / 15m`, Pause/Resume, Before vs. After VPN comparison).
- Replaced toolbar theme label with compact icon-only **Light / Dark / System** popup with real-time zero-polling Windows theme auto-detection (`RegNotifyChangeKeyValue` + `WM_SETTINGCHANGE`).
- Added Maximized-by-default startup with DPI-aware work-area clamping and a neutral light-gray System Tray menu (`#F1F1F1` / `#E5E5E5`).

---

## [v2.1.0] — Microsoft Fluent 2 Complete UI Redesign
- Redesigned all 17 UI surfaces with a unified Microsoft Fluent 2 design system, semantic design tokens, **Light / Dark / System** themes, Segoe Fluent Icons, and a native 10-item System Tray menu.

---

## [v2.0.1] — Wi-Fi Driver Discovery & Persistent Update CTA Fix
- Fixed dynamic Wi-Fi adapter property discovery and active NIC IP/Gateway matching (filtering out disconnected `169.254.x.x` virtual adapters), layout clipping, and persistent top-bar **Update Now** button.

---

## [v2.0.0] — Advanced Windows Performance, Laptop Wi-Fi Optimizer & UAC Management
- Added **Laptop Wi-Fi Gaming Optimizer** (14-field WLAN diagnostics, live signal/latency charts, 2.4/5/6 GHz band recommendations, dynamic driver settings with backup & post-change verification, channel analyzer, Before/After VPN diagnostics).
- Added **Laptop-Aware Power Optimization**, 6-step Safe System Cleanup, Live Resource Monitor, Windows Update/Driver inspection, and structured Optimization Reports.
- Added **Administrator Permission Management** (`asInvoker` main UI, first-launch UAC Recommendation Dialog, authenticated DPAPI/ACL Named-Pipe Elevated Helper).

---

## [v1.4.1] — Clean Native Light System Tray Menu
- Updated System Tray context menu to native light Windows styling with simplified Vietnamese/English labels.

---

## [v1.4.0] — Flagship UI Polish & Transitions
- Added smooth page transitions, animated toggle switches, area latency/speed charts, and full EN/VI UI consistency.

---

## [v1.3.0] — Built-In GitHub Releases Auto-Updater
- Added built-in update checker via GitHub Releases with changelog preview dialog, live download progress bar, silent Inno Setup upgrade, and automatic app relaunch.

---

## [v1.2.1] — Bilingual EN/VI Consistency & Engine Readiness Cards
- Unified English and Vietnamese localization across all pages and tray menus, plus dedicated WireGuard / OpenVPN detection cards.

---

## [v1.2.0] — System Tray, Single-Instance Wake & Windows Startup
- Added Discord-style minimize-to-tray behavior, single-instance window wake listener, per-user Windows Startup (`HKCU Run`) toggle, and automatic cleanup of old installers in `dist/`.

---

## [v1.1.0] — Dark Desktop UI Overhaul
- Rebuilt visual styling with custom dark controls, `WindowChrome` title bar, icon sidebar, and responsive layout fixes.

---

## [v1.0.1] — Startup Thread Deadlock Fix
- Eliminated WPF UI thread deadlock on startup by offloading system and adapter inspection to background tasks.

---

## [v1.0.0] — Initial Release
- Initial native Windows x64 release: WireGuard & OpenVPN adapters, Auto Lowest Ping Smart Connect with Automatic Fallback, Network Laboratory (Ping, Cloudflare Speed Test, Traceroute, DNS/Leak, Stability), Roblox Mode (read-only Process Monitor, Experience Checker, Dynamic Region Database with independent Hong Kong), Safe Windows Gaming Optimizer, Windows Credential Manager/DPAPI vault, and Inno Setup x64 installer.

