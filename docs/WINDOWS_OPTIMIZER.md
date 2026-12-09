# Windows Gaming & Network Optimizer Documentation

Gaming VPN Optimizer only exposes **verifiable, safe, and reversible** Windows 10/11 optimizations. Every change that modifies Windows state is snapshotted into the local SQLite `optimization_backups` table (`%LOCALAPPDATA%\GamingVpnOptimizer\gaming_vpn_optimizer.db`) before being applied so **Restore** / **RESTORE DEFAULTS** restores the exact pre-change baseline.

## Security Boundaries (Strictly Enforced)

The optimizer **NEVER**:

- Disables Windows Defender / Microsoft Defender Antivirus
- Disables Windows Firewall (the optional VPN Kill Switch only adds scoped outbound rules and leaves Windows Firewall enabled)
- Disables Windows Update
- Disables Virtualization-Based Security (VBS) / Memory Integrity
- Applies unverified "gaming TCP registry tweak packs" from the Internet

---

## Included Optimizations

| Optimization ID        | Setting                             | Scope / Registry / Command                                                                                            | Admin Required | Reversible                                    |
| ---------------------- | ----------------------------------- | --------------------------------------------------------------------------------------------------------------------- | -------------- | --------------------------------------------- |
| `game_mode`            | Windows Game Mode                   | `HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled = 1`                                                             | No             | Yes (exact prior DWORD or delete)             |
| `power_plan_high_perf` | High Performance Power Plan         | `powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c` (auto-detects Modern Standby S0ix unavailability honestly) | No             | Yes (restores exact prior active scheme GUID) |
| `background_apps`      | Limit Background UWP Apps           | `HKCU\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications\GlobalUserDisabled = 1`                  | No             | Yes (exact prior DWORD or delete)             |
| `hags`                 | Hardware-Accelerated GPU Scheduling | `HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode = 2` (Build >= 19041, requires reboot)               | Yes            | Yes (exact prior DWORD or delete)             |
| `nic_power_saving`     | Disable NIC Power Saving            | PowerShell `Disable-NetAdapterPowerManagement` on active physical adapter                                             | Yes            | Yes (`Enable-NetAdapterPowerManagement`)      |
| `flush_dns`            | Flush DNS Cache                     | `ipconfig /flushdns`                                                                                                  | No             | N/A (stateless maintenance)                   |
| `clear_temp`           | Clear Safe User Temp Files          | Removes unlocked files in `%TEMP%` older than 24 hours                                                                | No             | N/A (safe stale cleanup)                      |

## Network Tools

- **Trusted DNS Provider Selection**: Configures Cloudflare (`1.1.1.1`/`1.0.0.1`), Google (`8.8.8.8`/`8.8.4.4`), Quad9 (`9.9.9.9`/`149.112.112.112`), OpenDNS, or Automatic DHCP via `netsh interface ipv4 set dns` (Admin required) with backup and one-click **Restore Original DNS**.
- **User Startup Applications Manager**: Inspects `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` and safely pauses/re-enables user startup entries by backing up their exact command string.
- **TCP/IP & Power Diagnostics**: Read-only snapshot of `netsh interface tcp show global`, active adapters, link speeds, gateways, DNS servers, and active power plan.
- **Network Reset (With Warning)**: Runs `netsh winsock reset` and `netsh int ip reset` only after explicit user confirmation (Admin + reboot required).
