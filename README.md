# Gaming VPN Optimizer

[![Release](https://img.shields.io/github/v/release/Quangindex999/gaming-vpn-optimizer?style=flat-square&color=10B981)](https://github.com/Quangindex999/gaming-vpn-optimizer/releases/latest)
[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?style=flat-square)](https://github.com/Quangindex999/gaming-vpn-optimizer/releases)
[![Runtime](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square)](https://dotnet.microsoft.com/)
[![Tests](https://img.shields.io/badge/xUnit%20Tests-55%2F55%20Passing-10B981?style=flat-square)](docs/TEST_AND_VERIFICATION_REPORT.md)

**Native Windows 10/11 Gaming VPN Client, Network Laboratory, Roblox Mode, Laptop Wi-Fi Optimizer & Safe Windows Performance Suite.**

Built natively for **Windows 10 & Windows 11 (x64)** with **C# / .NET 10 WPF**, Clean Architecture, MVVM, Dependency Injection, SQLite (WAL), Windows Credential Manager, DPAPI encryption, and a Microsoft Fluent 2 design system (**Light / Dark / System** themes + **Standard / Advanced** UI modes).

---

## Core Engineering Principles

- **Zero Fake Data or Mock Servers**: Never fabricates VPN servers, latency, jitter, packet loss, throughput, or session end times. Every metric comes from real network probes and verified Windows APIs.
- **Security & System Safety First**: Private keys, credentials, and API tokens are encrypted via Windows Credential Manager / DPAPI with current-user NTFS ACLs and automatic log redaction. Never disables Windows Defender, Windows Firewall, Windows Update, VBS, or Page File, and never uses DLL injection or memory modification on Roblox.
- **Standard vs. Advanced Experience Levels**: Defaults to a clean **Standard Mode** for everyday gaming while letting power users switch to **Advanced Mode** anytime (persisted across restarts without altering any VPN or system settings).
- **Single Authoritative Source of Truth**: Settings, Smart Connect, Profiles, Dashboard, and System Tray synchronize live through a single configuration store (`ISettingsStore.SettingsSaved`).

---

## Key Features

### 1. VPN Core, Auto Lowest Ping & Multi-Provider Management
- **Auto Lowest Ping (Default ON)**: Clicking **CONNECT** performs fresh parallel multi-probe measurements (never trusting stale latency or geography), ranks by Median Ping, Jitter, and Packet Loss, verifies Public IP & DNS, and automatically falls back through the next-best servers on failure.
- **Global VPN Configuration Discovery & Proton VPN Assisted Import (Free & Paid)**: Opens the official [Proton VPN Downloads Portal](https://account.protonvpn.com/downloads) (never asking for your Proton password), monitors multiple user-approved folders on any drive (with Downloads / Desktop / Documents quick suggestions and file-write-completion wait), supports Drag-and-Drop `.conf` / `.ovpn` / folder import, explicit safe folder/drive scans (blocking Windows, Program Files, AppData, and other user accounts), duplicate protection, and DPAPI-encrypted backup/restore.
- **Signed WireGuard Engine Management & Dashboard Status**: Compact clickable Dashboard status indicator (`WireGuard Ready · v...`, `Not Installed`, `Needs Update`, `Error`) powered by real binary/runtime verification, official `download.wireguard.com` origin allowlist, native `WinVerifyTrust` Authenticode + X.509 publisher checks, and UAC-elevated install.
- **OpenVPN & Custom Provider API**: Supports WireGuard (`.conf`), OpenVPN (`.ovpn` UDP/TCP), and custom provider JSON APIs.
- **Kill Switch & Split Tunneling**: Scoped Windows Firewall Kill Switch (with explicit confirmation and conditional emergency disable) plus WireGuard CIDR/LAN subnet split routing (with transparent disclosure that per-app split tunneling requires a signed WFP kernel driver).

### 2. Network Laboratory
- **Ping Test**: Continuous ICMP/TCP multi-sample ping with live graph, summary stats, and expandable advanced options (`Count`, `Interval`, `TCP Port`, `Timeout`).
- **Speed Test**: Official Cloudflare Speed Test (`speed.cloudflare.com`) measuring Download, Upload, Unloaded Latency, and Loaded Latency (with active Roblox bandwidth guard).
- **DNS & Leak Test**: Live IPv4/IPv6 egress inspection, active DNS resolver check, and VPN routing verification.
- **Route, DNS & Stability (Advanced)**: Hop-by-hop Traceroute, direct UDP DNS benchmark, and sustained Stability Testing with SQLite history comparison.

### 3. Roblox Gaming Mode
- Safe, read-only `RobloxPlayerBeta` / UWP process monitor with optional **Auto-Connect on Launch** and **Auto-Disconnect on Exit**.
- **Roblox Experience Accessibility Checker**: Inspects platform reachability and public experience metadata via URL or Place ID.
- **Dynamic Region Accessibility Database (Advanced)**: SQLite-backed database with independent Hong Kong (`HK`) tracking, zero hardcoded blocks, and JSON import/export/URL sync.

### 4. Laptop Wi-Fi Gaming Optimizer
- **Unified 8-Metric Overview**: Signal Strength, Frequency Band (`2.4 / 5 / 6 GHz`), Channel, Connection Stability, Gateway Ping, Internet Ping, Jitter, and Packet Loss — with collapsible **Adapter Details** (`BSSID`, `Driver`, `IP`, `DNS`, `Security`, `Rx/Tx Link Speed`).
- **Safe Band Recommendation & Read-Back Verified Wi-Fi Profiles**: Displays **Preferred Band Setting** separately from **Currently Connected Band**, preserves all 4 band preferences (`No Preference`, `2.4 GHz`, `5 GHz`, `6 GHz` when hardware-supported), reads back actual driver state after every change (never claiming success if the driver rejected it), and protects laptop battery life.
- **Advanced Diagnostics**: Dynamically discovered driver properties (with backup & automatic post-change gateway verification), nearby channel congestion analyzer, and Before vs. After VPN gaming diagnostics.

### 5. Safe Windows Optimizer & Adaptive PC Performance
- **Windows Optimizer**: Toggle switches strictly match verified actual Windows state (`Game Mode`, `Power Plan`, `Background Apps`, `Xbox Game DVR`, `Visual Effects`, `HAGS`, `NIC Power Saving`, `Flush DNS`, `Safe Temp Cleanup`) with circular `ⓘ` icon tooltips, staged pending indicators, global **Apply Changes**, **One-Click Optimize**, expandable per-item rollback, and **Restore Defaults** via SQLite backups.
- **PC Performance Overview**: Local-only hardware detection (`Lite` / `Balanced` / `Performance`), safe **Startup Manager** (never deletes entries; locks security/AV/VPN/drivers), **Memory Diagnostics**, **SSD/NVMe TRIM-aware Storage Optimization**, and **Adaptive Runtime Self-Tuning**.
- **Adaptive Load Management (v2.4.0)**: Bounded priority task scheduler with permanent fast-lane priority for VPN Tunnel, Kill Switch, Reconnection, and active Roblox gaming, plus an opt-in 6-scenario synthetic stress test.

### 6. Native Windows Experience
- **Fluent 2 Light / Dark / System Themes** with real-time zero-polling Windows theme auto-detection.
- **Bilingual EN / VI** localization across every screen, table, dialog, and tray item.
- **Neutral Light-Gray System Tray Menu**, single-instance window wake, Maximized-by-default DPI-clamped startup, and built-in **GitHub Releases Auto-Updater**.
- **Administrator Permission Management**: Runs UI as `asInvoker` with a first-launch UAC Recommendation Dialog and an authenticated DPAPI/ACL Named-Pipe Elevated Helper for privileged operations.

---

## Installation (Windows 10 / 11 x64)

1. Download the latest **`GamingVpnOptimizer-Setup-2.7.0-x64.exe`** from [GitHub Releases](https://github.com/Quangindex999/gaming-vpn-optimizer/releases/latest).
2. Run the installer and launch **Gaming VPN Optimizer**.
3. Open **VPN Servers** → click **Download Configuration from Proton** (Free or Paid account) or **+ Import WG / OVPN** to add your real WireGuard (`.conf`) or OpenVPN (`.ovpn`) server configurations.
4. Click **CONNECT** on the Dashboard to automatically scan and connect to the lowest-ping server.

> **Updating from an older version:** Open the app and click **Update Now** in the top bar (or **Settings → Advanced & Diagnostics → Check for Updates**) to download and install the latest release automatically while preserving all imported servers and settings.

---

## Architecture & Project Structure

```text
GamingVpnOptimizer.sln
├── src/
│   ├── GamingVpnOptimizer.Core/        # Domain models, interfaces, ServerScoringEngine, AdaptiveWorkloadScheduler
│   ├── GamingVpnOptimizer.Security/    # Windows Credential Manager, DPAPI vault, SensitiveDataRedactor
│   ├── GamingVpnOptimizer.Data/        # SQLite WAL repositories, session lifecycle reconciliation, JSON settings store
│   ├── GamingVpnOptimizer.Network/     # ICMP/TCP Probe, Traceroute, UDP DNS, Leak Test, Cloudflare Speed Test
│   ├── GamingVpnOptimizer.VpnCore/     # WireGuard & OpenVPN adapters, SmartServerSelector, VpnConnectionManager, KillSwitch, Proton Assisted Import, WireGuard Manager, InternalLoadTestEngine
│   ├── GamingVpnOptimizer.Roblox/      # Read-only Roblox process monitor & Experience Accessibility Checker
│   ├── GamingVpnOptimizer.Optimizer/   # Safe Windows Optimizer, Laptop Wi-Fi Optimizer, Adaptive Hardware/System Service, Elevated Helper
│   └── GamingVpnOptimizer.App/         # Fluent 2 WPF Desktop UI (12 modules, Light/Dark/System, Standard/Advanced, EN/VI, Tray, Auto-Updater)
├── tests/
│   └── GamingVpnOptimizer.Tests/       # 55 automated xUnit tests
├── samples/                            # Secret-free WireGuard, OpenVPN & Region DB templates
├── installer/                          # Inno Setup 6 script (GamingVpnOptimizer.iss)
├── scripts/                            # Release build automation (build-release.ps1)
├── docs/                               # Architecture, User Guide, Windows Optimizer & QA Verification Report
└── .github/workflows/                  # Automated CI/CD Release build & GitHub Release publishing
```

---

## Building & Testing from Source

```powershell
# Restore, build Release, and run all 53 automated tests
dotnet restore GamingVpnOptimizer.sln --configfile nuget.config -r win-x64
dotnet build GamingVpnOptimizer.sln -c Release --no-restore
dotnet test tests\GamingVpnOptimizer.Tests\GamingVpnOptimizer.Tests.csproj -c Release --no-build --verbosity normal

# Build self-contained x64 publish + Inno Setup Installer (.exe)
powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1 -SkipRestore
```

See [`docs/TEST_AND_VERIFICATION_REPORT.md`](docs/TEST_AND_VERIFICATION_REPORT.md) for the complete Feature Verification Matrix, hardware compatibility matrix, and test results (**55/55 passing**).

---

## Release History

| Version | Highlights |
| :--- | :--- |
| **[v2.7.0](CHANGELOG.md#v270--final-refinement-update-ui-settings--global-configuration-discovery)** | Simplified Split Tunneling, 5-section Advanced & Diagnostics (searchable collapsed Feature Verification hidden in Standard Mode), Windows Optimizer circular `ⓘ` info icons (no 3-dot rows), Wi-Fi Preferred vs. Connected Band + driver read-back verification, Startup search with placeholder/clear, Dashboard clickable WireGuard status pill, separated Servers toolbar + Drag-and-Drop + Multi-Folder/Drive Discovery, compact Theme popup (`55/55` tests) |
| **[v2.6.0](CHANGELOG.md#v260--final-ui-cleanup-single-source-of-truth--session-lifecycle-audit)** | Final UI cleanup across all 12 pages & 5 Settings tabs, Standard/Advanced UI modes, Windows Optimizer actual-state toggle sync + staged Apply Changes, Wi-Fi 8-metric overview, PC Performance separation, Network Lab compact empty states, Connection History search/filter/pagination + stale-session lifecycle audit, single authoritative settings sync (`53/53` tests) |
| **[v2.4.0](CHANGELOG.md#v240--adaptive-load-management--internal-stress-testing)** | Bounded priority `AdaptiveWorkloadScheduler`, VPN & active Roblox fast-lane protection, graceful degradation, and opt-in 6-scenario synthetic stress test |
| **[v2.3.0](CHANGELOG.md#v230--proton-vpn-assisted-import--signed-wireguard-manager)** | Proton VPN Assisted Import (Free & Paid), automatic Downloads `.conf`/`.ovpn` watcher, DPAPI encrypted backup/restore, and Authenticode-verified WireGuard Engine Manager |
| **[v2.2.0](CHANGELOG.md#v220--adaptive-performance-optimizer--low-end-pc-support)** | Automatic hardware classification (`Lite` / `Balanced` / `Performance`), safe Startup Manager, native Memory Diagnostics, SSD/NVMe TRIM-aware Storage Optimization, and adaptive runtime self-tuning |
| **[v2.1.1](CHANGELOG.md#v211--live-dashboard-chart-real-time-windows-theme-detection--neutral-tray)** | Live Dashboard Connection Quality Chart, icon-only theme switcher with zero-polling Windows theme auto-detection, maximized DPI-clamped startup, and neutral light-gray System Tray menu |
| **[v2.1.0](CHANGELOG.md#v210--microsoft-fluent-2-complete-ui-redesign)** | Complete Microsoft Fluent 2 redesign across all 17 surfaces with Light / Dark / System themes |
| **[v2.0.1](CHANGELOG.md#v201--wi-fi-driver-discovery--persistent-update-cta-fix)** | Fixed dynamic Wi-Fi driver property discovery, active NIC IP/Gateway matching, layout clipping, and persistent Update Now CTA |
| **[v2.0.0](CHANGELOG.md#v200--advanced-windows-performance-laptop-wi-fi-optimizer--uac-management)** | Laptop Wi-Fi Gaming Optimizer, Laptop-aware Power Optimization, 6-step Safe System Cleanup, Live Resource Monitor, and Administrator UAC Permission Management |
| **[v1.4.0 – v1.4.1](CHANGELOG.md#v141--clean-native-light-system-tray-menu)** | Native light System Tray menu, animated controls, area charts, and smooth page transitions |
| **[v1.3.0](CHANGELOG.md#v130--built-in-github-releases-auto-updater)** | Built-in GitHub Releases Auto-Updater with changelog preview, live download progress, and automatic relaunch |
| **[v1.2.0 – v1.2.1](CHANGELOG.md#v121--bilingual-envi-consistency--engine-readiness-cards)** | Discord-style System Tray, single-instance wake, Windows Startup toggle, and full EN/VI consistency |
| **[v1.0.0 – v1.1.0](CHANGELOG.md#v100--initial-release)** | Initial native Windows x64 release, WireGuard/OpenVPN engines, Auto Lowest Ping Smart Connect, Network Lab, Roblox Mode, Safe Windows Optimizer, and startup deadlock fix |

Full release notes for every version are maintained in [`CHANGELOG.md`](CHANGELOG.md).
