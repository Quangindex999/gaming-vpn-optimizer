# Gaming VPN Optimizer — User Guide

## 1. Dashboard & Auto Lowest Ping (Default Connect)

- **Auto Lowest Ping** is enabled by default.
- Click the central **CONNECT** button:
  1. The app scans all enabled VPN servers in parallel (3–5 fresh probes per server).
  2. Offline or high-loss servers are excluded.
  3. The server with the lowest **Median Ping** (breaking ties by jitter and packet loss) is selected automatically.
  4. The tunnel is established and Public IP + DNS routing are verified.
  5. If the first server fails to connect, **Automatic Fallback** automatically tries the 2nd, 3rd, and subsequent ranked candidates.
- To always connect to a specific server without auto-switching, open **VPN Servers**, select the server, and click **Set as Manual Server** (or switch Selection Mode to `Manual` in **Settings → VPN & Connection**).

## 2. Managing Servers & Protocols

- Click **+ Import WG / OVPN** in **VPN Servers** to add real `.conf` (WireGuard) or `.ovpn` (OpenVPN UDP/TCP) profiles.
- Priority regions near Vietnam (`VN`, `SG`, `TH`, `MY`, `HK`, `TW`, `JP`, `KR`, `PH`) are built into the Region Filter alongside global regions.
- Toggle between **List View** and **Grid View**, star favorite servers, sort by Ping/Jitter/Loss/Speed/Load/Country/Availability/SmartScore, and select up to 4 servers into the **Compare** tray.
- To sync from an official VPN provider API, click **+ Provider API** and provide the HTTPS API URL and optional Bearer token.

## 3. Smart Connect

- Click **FIND BEST SERVER** to run a live parallel multi-probe scan across all enabled servers.
- Customize the 7 composite scoring weights (**Latency, Jitter, Packet Loss, Download Speed, Upload Speed, Server Load, Connection Reliability**) and click **Save Scoring Weights**.

## 4. Network Laboratory

- **Ping Test**: Continuous ICMP Echo (with automatic TCP Connect fallback if ICMP is blocked) + live latency graph.
- **Speed Test**: Real throughput benchmark against official Cloudflare Speed Test endpoints (`speed.cloudflare.com`), showing Download, Upload, Unloaded Latency, Loaded Latency, and live Mbps curve.
- **Route & DNS**: Hop-by-hop Traceroute with reverse DNS, direct UDP DNS query benchmark (`1.1.1.1`, `8.8.8.8`, etc.), and active network adapter/gateway inspection.
- **Stability Test**: Sustained connection stability monitoring saved to SQLite for server-to-server comparison.
- **DNS & Leak Test**: Checks Public IPv4, Public IPv6, active system DNS resolvers, and warns about potential DNS or IPv6 leaks.

## 5. Roblox Mode & Dynamic Region Database

- **Roblox Connection Monitor** detects `RobloxPlayerBeta` (and Microsoft Store Roblox) strictly read-only — zero DLL injection or memory modification.
- Optionally enable **Auto-Connect VPN on Roblox Launch** and **Auto-Disconnect VPN after Roblox Closes**.
- **Roblox Game Experience Accessibility Checker**: Paste any Experience URL or numeric Place ID to test DNS/HTTPS reachability and public game metadata.
- **Dynamic Region Accessibility Database**: View, edit, import/export JSON, or sync from an external HTTPS JSON feed. Hong Kong (`HK`) is tracked independently.

## 6. Windows Optimizer

- Choose a profile (`Balanced`, `Gaming`, `Maximum Performance`, or `Custom`) or toggle individual safe settings.
- Click **ONE-CLICK OPTIMIZE** to review a confirmation list, snapshot pre-change backups to SQLite, and apply all selected optimizations.
- Click **RESTORE DEFAULTS** at any time to restore backed-up settings to their original Windows state.
- Use **Settings → Advanced → Restart as Administrator** when Administrator rights are needed (WireGuard/OpenVPN tunnel services, Kill Switch, System DNS, HAGS, NIC Power Saving, or Network Reset).

## 7. Language Switching

- Default language is **English**. Click **Lang: EN** in the top-right header (or change Language in **Settings → General & Appearance**) to switch instantly between **English** and **Vietnamese**.
