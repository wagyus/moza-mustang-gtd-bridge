# Tools (PowerShell)

These scripts run in Windows PowerShell 5.1. Each one opens the hub's serial port, so close Pit House, its background services and the bridge first. Every script except `disable_hub_controllers.ps1` takes `-Port`. The hub-port scripts default to `COM5`, which may not be your hub's port: check Device Manager → Ports for "USB Serial Device" (VID 346E, PID 0020).

| Script | Purpose |
|---|---|
| `moza_send.ps1` | Send one or more requests and print the replies. `-Req "44 17"`, `-Repeat 20`, `-Wait 200`, `-ChangesOnly`. |
| `moza_brightness.ps1` | Show or set the LED brightness (0–100): `-Rpm 40 -Buttons 0` |
| `moza_record.ps1` | Poll the `0x44` input state and record the changes, grouped into actions, while you press controls. Use it to map an unknown wheel. |
| `moza_com.ps1` | Read `0x0E` parameter pages (`-Scan`) or watch them for changes (`-WatchCsv`). Read-only. |
| `esp_log.ps1` | Save the ESP32 sniffer's output to a file: `-Port COM10 -Seconds 60 -Out capture.txt -AllFrames` |
| `disable_hub_controllers.ps1` | Run as administrator. Disables the Universal Hub's two HID controller interfaces and leaves the COM port alone. |

Before you send anything that isn't in [docs/PROTOCOL.md](../docs/PROTOCOL.md), read [docs/RECOVERY.md](../docs/RECOVERY.md).
