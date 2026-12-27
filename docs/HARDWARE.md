# Hardware: tapping the hub-to-wheel cable

The Mustang GTD wheel connects to the Universal Hub with an **RJ11 (6P4C)** cable. The ESP32 sniffer listens on that cable while the hub keeps powering the wheel as usual. **It never transmits anything.**

## Cable pinout

Hold the plug with the clip facing up and the contacts facing you. From left to right:

| Wire | Signal | Measured |
|---|---|---|
| Black | Data, hub → wheel ("line A") | 3.3 V idle |
| Red | GND | 0 V |
| Green | **+12 V power** | 12 V |
| Yellow | Data, wheel → hub ("line B") | low idle, ~0.3 V, with bursts |

Check this on your own cable with a multimeter before you connect anything. Wire colours can vary between cables.

## Wiring the ESP32

The cleanest way is an RJ11 coupler, or a spare RJ11 cable cut in half and spliced back together with lever connectors (WAGO 221 or similar). That keeps the hub and wheel connected while you tap the three wires you need.

| Cable wire | Classic ESP32 (WROOM-32) | ESP32-S3 |
|---|---|---|
| Red (GND) | GND | GND |
| Black (line A) | **1 kΩ** → GPIO16 | **1 kΩ** → GPIO4 |
| Yellow (line B) | **1 kΩ** → GPIO17 | **1 kΩ** → GPIO5 |
| Green (12 V) | **not connected, ever** | **not connected, ever** |

- The 1 kΩ series resistors limit current if anything is miswired. Both data lines are 3.3 V, so no level shifter is needed.
- **Never connect the green 12 V wire to the ESP32.** It will destroy the board.
- Power the ESP32 from your PC's USB port. The common ground comes from the red wire.

## Sniffer firmware

[`sniffer/moza_sniffer/moza_sniffer.ino`](../sniffer/moza_sniffer/moza_sniffer.ino) builds with Arduino IDE and the ESP32 core 3.x.

- **Classic ESP32:** board "ESP32 Dev Module", Serial Monitor at **921600** baud. Some boards need the CP210x USB driver.
- **ESP32-S3:** board "ESP32S3 Dev Module", *USB CDC On Boot* enabled; any monitor baud works.

Set the monitor line ending to "Newline", then send these commands:

| Command | Action |
|---|---|
| `A2000000` / `B2000000` | Listen on line A / line B at 2 Mbaud. This is the correct speed for the MOZA bus. |
| `s` | Check the idle levels and auto-scan baud rates on both lines |
| `i` | Check the idle levels only |
| `d` | Toggle "only show changed frames" (on by default) |
| `r` | Toggle raw hex output |
| `h` | Help |

The output is one checksum-validated frame per line, for example:

```
[A  7006695] grp=3D dev=27 |
[B  7006696] grp=BD dev=72 |
[A  7007038] grp=43 dev=17 | 06
```

`tools/esp_log.ps1 -Out capture.txt -Seconds 60 -AllFrames` saves the sniffer's output to a file. Keep your captures out of the repo: they contain device-specific identity bytes, and `.gitignore` already excludes `*.txt` and `*.csv`.
