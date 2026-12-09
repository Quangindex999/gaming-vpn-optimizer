# Gaming VPN Optimizer — Architecture & Phase 1 Technical Analysis

## 1. Environment & Platform Decisions

- **Target OS**: Windows 10 (2004+) and Windows 11 (x64). Verified on Windows 11 Build 26100 (24H2).
- **Framework**: **.NET 10 (LTS)** (`net10.0-windows`) with **WPF** + **MVVM** (`CommunityToolkit.Mvvm`) + **Microsoft.Extensions.DependencyInjection** + **Serilog**.
  - Rationale: .NET 10 is the active Long-Term Support release (supported through November 2028) and has mature native Windows desktop support, fast startup, reliable WPF styling, and clean Inno Setup x64 packaging.
- **Persistence**: Local **SQLite (WAL mode)** via `Microsoft.Data.Sqlite` for servers, connection history, stability benchmarks, Roblox sessions, dynamic region database, profiles, and Windows optimizer backups; atomic JSON for user settings.
- **Installer**: **Inno Setup 6** compiling Release x64 output into `dist/GamingVpnOptimizer-Setup-1.0.0-x64.exe`.

## 2. Modular Clean Architecture

1. **`GamingVpnOptimizer.Core`**: Zero external dependencies. Contains domain models, enums, service interfaces, and `ServerScoringEngine` (Median, Average, RFC 3550 Jitter, Packet Loss, Composite Score, Health Classification).
2. **`GamingVpnOptimizer.Security`**: `WindowsCredentialSecretStore` (Windows Credential Manager via `advapi32.dll` P/Invoke + DPAPI `CurrentUser` encrypted vault) and `SensitiveDataRedactor` (masks WireGuard keys, PEM blocks, passwords, and Bearer tokens before logs are written).
3. **`GamingVpnOptimizer.Data`**: `SqliteDatabaseContext` + repositories for Servers, Connection/Stability/Roblox History, Profiles, Providers, Dynamic Region Accessibility Database (Hong Kong `HK` managed independently; zero hardcoded restrictions), and Optimization Backups.
4. **`GamingVpnOptimizer.Network`**: `NetworkDiagnosticsService` (ICMP Echo + TCP Connect fallback, continuous Ping, hop-by-hop Traceroute with reverse DNS, direct RFC 1035 UDP DNS query benchmark, Stability Test, IPv4/IPv6/DNS Leak Inspector) and `SpeedTestService` (real HTTP throughput & loaded latency via official Cloudflare Speed Test).
5. **`GamingVpnOptimizer.VpnCore`**:
   - `WireGuardProtocolAdapter` & `OpenVpnProtocolAdapter` (`IVpnProtocolAdapter` plugin boundary for adding future protocols).
   - `CustomJsonApiProviderAdapter` (`IVpnProviderAdapter` multi-provider layer).
   - `SmartServerSelector` (parallel 8-way bounded live scanning, 3–10 fresh probes per server).
   - `VpnConnectionManager` (serialized via `SemaphoreSlim` to prevent conflicting concurrent operations; Auto Lowest Ping default ON; Automatic Fallback; Auto Reconnect; hysteresis-guarded Auto Server Switch).
   - `WindowsFirewallKillSwitchService` (scoped `netsh advfirewall` rules; never disables Windows Firewall).
6. **`GamingVpnOptimizer.Roblox`**: `RobloxMonitorService` (safe, read-only process detection and optional read-only local log inspection; zero DLL injection or memory modification) and `RobloxAccessibilityService` (read-only DNS/HTTPS public metadata checks + dynamic region DB URL sync).
7. **`GamingVpnOptimizer.Optimizer`**: `WindowsOptimizerService` (safe, reversible Windows 10/11 gaming & network optimizations with SQLite pre-change snapshots and Restore Defaults).
8. **`GamingVpnOptimizer.App`**: WPF desktop client with dark obsidian/cyan gaming UI, EN/VI runtime localization, 10 sidebar modules, and live Feature Verification Matrix.

## 3. External Infrastructure & Technical Limitations (Disclosed Honestly)

- **VPN Tunnel Infrastructure**: The application never bundles fake or untrusted free VPN servers. Users import real WireGuard (`.conf`) or OpenVPN (`.ovpn`) configurations from their provider/VPS, or sync via an official Provider API.
- **External Tunnel Engines**: Establishing a live tunnel requires official **WireGuard for Windows** (`wireguard.exe`) or **OpenVPN** (`openvpn.exe`) and Windows Administrator privileges (requested only on demand).
- **Per-Application Split Tunneling**: Marked **`Unsupported`** on purpose. Reliable per-app routing on Windows requires a signed Windows Filtering Platform (WFP) kernel driver. Instead, the app implements genuine **WireGuard IP/CIDR `AllowedIPs` subnet split routing** and discloses the per-app limitation transparently.
- **Roblox Game Latency vs VPN Endpoint Latency**: Kept strictly separate. Measured Roblox server latency is only shown when Roblox is actively running and a real server IP is safely read from local Roblox logs and probed.
