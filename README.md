# Gaming VPN Optimizer

**Windows Gaming VPN Client, Network Laboratory, Roblox Mode & Safe Windows Gaming Optimizer**

Built natively for **Windows 10 & Windows 11 (x64)** using **C# / .NET 10 (LTS) WPF**, Clean Architecture, MVVM, Dependency Injection, SQLite, Windows Credential Manager, and DPAPI encryption.

---

## Key Capabilities & Engineering Principles

- **Zero Fake Features / Zero Mock Servers**: The application does not invent fake VPN servers, fake ping values, or fake speeds. All latency, jitter, packet loss, speed, DNS/leak, and Roblox checks execute real network/system operations.
- **Auto Lowest Ping (Default ON)**: Pressing **CONNECT** runs fresh parallel multi-probe latency tests across configured servers (never relying on stale ping or geographic assumptions), computes Median/Average Ping, Jitter, and Packet Loss, connects to the lowest-latency stable server, verifies Public IP & DNS, and automatically falls back to the 2nd/3rd candidate on failure.
- **Multi-Protocol & Multi-Provider Architecture**: Supports **WireGuard** (`.conf`) and **OpenVPN** (`.ovpn` UDP/TCP) via pluggable `IVpnProtocolAdapter`, plus a `CustomJsonApiProviderAdapter` for syncing official VPN provider server lists.
- **Network Laboratory**: Continuous ICMP/TCP Ping Test with live chart, official Cloudflare Speed Test (Download, Upload, Unloaded & Loaded Latency), Hop-by-hop Traceroute, Direct UDP DNS Resolver benchmark, Stability Test with SQLite history comparison, and IPv4/IPv6/DNS Leak Test.
- **Roblox Gaming Mode**: Safe, read-only process detection (`RobloxPlayerBeta` / UWP), optional Auto-Connect/Auto-Disconnect, Roblox Experience Accessibility Checker (URL or Place ID), and a **Dynamic Region Accessibility Database** (Hong Kong managed independently; zero hardcoded restrictions; JSON import/export & URL sync). Strictly **zero DLL injection or memory modification**.
- **Safe Windows Gaming Optimizer**: Only verifiable, reversible settings with automatic SQLite pre-change backups and one-click **Restore Defaults**. Never disables Windows Defender, Windows Firewall, Windows Update, or VBS.
- **Bilingual UI**: English (default) and Vietnamese (`Lang: EN / VI` top-bar switcher and Settings).

---

## Project Structure

```text
GamingVpnOptimizer.sln
├── src/
│   ├── GamingVpnOptimizer.Core/        # Domain models, interfaces, ServerScoringEngine
│   ├── GamingVpnOptimizer.Security/    # Windows Credential Manager, DPAPI vault, SensitiveDataRedactor
│   ├── GamingVpnOptimizer.Data/        # SQLite WAL repositories & JSON settings store
│   ├── GamingVpnOptimizer.Network/     # ICMP/TCP Probe, Traceroute, UDP DNS, Leak Test, Cloudflare Speed Test
│   ├── GamingVpnOptimizer.VpnCore/     # WireGuard & OpenVPN adapters, SmartServerSelector, VpnConnectionManager, KillSwitch, Provider API
│   ├── GamingVpnOptimizer.Roblox/      # Read-only Roblox process monitor & Experience Accessibility Checker
│   ├── GamingVpnOptimizer.Optimizer/   # Safe, reversible Windows 10/11 Gaming & Network Optimizer
│   └── GamingVpnOptimizer.App/         # WPF Desktop UI (Dark Gaming Theme, EN/VI, 10 Sidebar Modules)
├── tests/
│   └── GamingVpnOptimizer.Tests/       # Automated xUnit test suite
├── samples/                            # Credential-free WireGuard, OpenVPN & Region DB templates
├── installer/                          # Inno Setup 6 script (GamingVpnOptimizer.iss)
├── docs/                               # Architecture, Optimizer & QA Test Verification docs
└── dist/                               # Compiled Windows x64 Installer (.exe)
```

---

## Installation Guide

### End Users (Windows 10 / 11 x64)

1. Download and run `dist\GamingVpnOptimizer-Setup-1.0.0-x64.exe`.
2. Choose your installation directory and optional Desktop / Start Menu shortcuts.
3. Launch **Gaming VPN Optimizer**.
4. **Optional VPN Tunnel Engines** (only required when opening live VPN tunnels; Network Lab, Smart Scanner, Roblox Checker, and Windows Optimizer work out of the box):
   - **WireGuard**: Install the official [WireGuard for Windows](https://www.wireguard.com/install/).
   - **OpenVPN**: Install [OpenVPN Community Client](https://openvpn.net/community-downloads/).
   - The app automatically detects both engines (or lets you configure custom paths in **Settings → Protocol & DNS**).
   - Opening a WireGuard/OpenVPN tunnel or modifying system-level DNS/Kill Switch requires Administrator elevation (**Settings → Advanced → Restart as Administrator**).

---

## How to Add VPN Servers

### Method 1: Import WireGuard (`.conf`) or OpenVPN (`.ovpn`)

1. Export a real `.conf` or `.ovpn` profile from your VPN provider (e.g., Mullvad, Proton VPN, Surfshark, NordVPN manual WireGuard/OpenVPN, or your own VPS WireGuard/OpenVPN server). See `samples/wireguard-sample.conf` and `samples/openvpn-sample.ovpn` for format examples (containing no secrets).
2. Open **VPN Servers** → click **+ Import WG / OVPN**.
3. Browse for the file (or paste its contents). The app automatically validates the syntax and parses Endpoint Host, Port, and Protocol.
4. Choose Country (priority Asia regions: VN, SG, TH, MY, HK, TW, JP, KR, PH + global), City, and Server Name.
5. Click **Validate & Import Server**. Private keys and OpenVPN credentials are encrypted immediately into Windows Credential Manager / DPAPI.

### Method 2: Sync from Provider JSON API

1. Open **VPN Servers** → click **+ Provider API**.
2. Enter your official provider or self-hosted controller HTTPS API endpoint and optional Bearer token (encrypted in Windows Credential Manager).
3. Click **Sync Providers** to synchronize servers into the local SQLite database.

---

## Building from Source

```powershell
dotnet restore GamingVpnOptimizer.sln --configfile nuget.config -r win-x64
dotnet build GamingVpnOptimizer.sln -c Release --no-restore
dotnet test tests\GamingVpnOptimizer.Tests\GamingVpnOptimizer.Tests.csproj -c Release --no-restore
dotnet publish src\GamingVpnOptimizer.App\GamingVpnOptimizer.App.csproj -c Release -r win-x64 --self-contained false -o publish\win-x64
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\GamingVpnOptimizer.iss
```
