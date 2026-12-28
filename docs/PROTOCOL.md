# MOZA wheel protocol notes (Mustang GTD / W20 on the Universal Hub)

Everything here was learned by watching the bus passively and by sending carefully chosen requests through the Universal Hub's serial port. It was verified on one wheel: the Mustang GTD, model W20. Other MOZA wheels most likely use the same framing, but their payloads may be laid out differently.

> **Warning:** sending requests that nobody has documented can change settings or put the wheel into Boot Mode. That happened during this research; see [RECOVERY.md](RECOVERY.md). The settings listed below as working have been tried and confirmed. Everything else should be treated as unknown.

## Transports

**PC to hub.** The Universal Hub (USB `346E:0020`) is a composite device:

| Interface | What it is |
|---|---|
| `MI_00` | USB serial (CDC) port. This carries all MOZA traffic. |
| `MI_02`, `MI_03` | HID game controllers, shown as "Universal Hub 1/2". They don't carry any of the wheel's inputs. |

- The baud rate you set on the COM port doesn't matter, because it's a USB CDC port. These tools use 115200 with DTR and RTS enabled.
- Only one program can hold the port. Pit House and its background services keep it open while they run.

**Hub to wheel.** The cable is RJ11 6P4C. It has two one-way 3.3 V UART lines (hub→wheel and wheel→hub), running at **2,000,000 baud, 8N1, not inverted**. See [HARDWARE.md](HARDWARE.md).

## Frame format

```
7E  len  grp  dev  payload[len]  chk
```

- `len` is the number of payload bytes.
- `chk = (0x0D + sum of every previous byte, including the 7E) & 0xFF`.
- A **reply** has the group's top bit set (`grp | 0x80`) and the two nibbles of the device byte swapped. For example, a request to `17` is answered from `71`.

Example: the input-state request is `7E 00 44 17 E6`.

## Device IDs

These IDs are as seen from the PC through the hub:

| Device | Request `dev` | Reply `dev` |
|---|---|---|
| Hub | `0x12` | `0x21` |
| Wheel | `0x17` | `0x71` |
| Display | reached through the wheel with group `0x43` (see below) | |

On the cable itself, the hub's keepalive is addressed to `0x27` (reply from `0x72`). Requests the PC sends to `0x17` are passed through unchanged.

## Groups (wheel, `dev = 0x17`)

| Group | Payload | What it does |
|---|---|---|
| `0x01` | empty | **Reboots the wheel.** This is also how to get it out of Boot Mode (see [RECOVERY.md](RECOVERY.md)). Don't send it during normal use. |
| `0x02`–`0x11` | empty | Identity and version reads. Pit House sends 02, 04, 05, 07, 08, 09, 0F, 10 and 11 when it starts. Group `06` returns 12 bytes that look unique to each device, so don't publish your own. |
| `0x0E` | `00 <page> <item>` | Parameter read. The reply is `00 <page> <item> v3 v2 v1 v0`, a 32-bit big-endian value. |
| `0x0E` (from the wheel, unrequested) | `05 <ASCII>` | The wheel's text log: boot messages, parameter-table checks, and setting-change events. Long lines arrive split across frames. |
| `0x3F` | `<id> ...` | Write a setting. The IDs match [Boxflat's](https://github.com/Lawstorant/boxflat) wheel settings; see below. |
| `0x40` | `<id> ...` | Read a setting. |
| `0x43` | `<inner grp> <payload>` | Proxy to the **display** sub-device. The reply comes back as `C3 <inner|0x80> ...`. The display also sends `C3 7C ...` status frames about once a second without being asked. |
| `0x44` | empty | **Live input state**: 26 bytes; see below. |
| `0x3D` (hub→wheel, on the cable) | empty | Keepalive, about 30 Hz. The wheel answers with `BD`. |

## Input state: group `0x44`

Send `7E 00 44 17 E6`. The reply is `C4` from `71` with a 26-byte payload. Polling at around 700 Hz through the hub works fine.

| Byte | Meaning |
|---|---|
| 0–3 | Rotary switches A–D, position 1–12 |
| 4–5 | Unknown (0) |
| 6–9 | Knob step counters: one nibble per direction, counting up and wrapping at 16 |
| 10–11 | Unknown |
| 12–17 | Momentary buttons, a 48-bit mask (bit 0 of byte 12 is the first button) |
| 18 | Always `0x08` |
| 19 | bit 0: always 1. bit 1: paddle mode is Split. bits 2–5: encoder pulse flags. |
| 20–23 | Encoder direction counters, one nibble per direction. **In Split mode**, byte 21 is the left clutch and byte 22 the right clutch, each 0–255. |
| 24 | Always `0x42` (`0x40` was also seen once, just after a reboot) |
| 25 | Check / sequence byte |

To turn the counters into button presses, track each nibble from one poll to the next. Each step forward (mod 16) is one press.

## Wheel settings that work

| Setting | Write | Read | Notes |
|---|---|---|---|
| Paddle mode | `3F 17 03 <m>` | `40 17 03 01`, which returns `03 <m>` | 1 = Buttons, 2 = Combined, 3 = Split. Split is needed for the analog clutch. |
| LED brightness | `3F 17 1B <g> FF <0-100>` | `40 17 1B <g> FF 01`, which returns `1B <g> FF <v>` | g = 0: RPM LEDs. g = 1: button LEDs. g = 2: flag LEDs. g = 3: unknown, with no visible effect. The default is 80. |

| Button LED color | `3F 17 1F 01 FF <led> <R> <G> <B>` | `40 17 1F 01 FF <led> 00 00 00`, which returns `1F 01 FF <led> R G B` | A write is echoed back with the stored color. The factory color is `#56F7FC` on every LED; it is a pale cyan that looks white. |

The wheel keeps these settings through power cycles and reboots. The one exception seen so far: button LED brightness went back to its default after the Boot Mode recovery reboot, while paddle mode was kept.

### Button LEDs

The Mustang GTD has 12 RGB button LEDs, six on each side of the wheel. The table maps each LED index to the button it sits under, using the bridge's vJoy button number (as shown on the app's Test Inputs page). Positions are as seen from the seat.

| Position | Left side: button (LED) | Right side: button (LED) |
|---|---|---|
| Top, next to the display | 19 (0) | 32 (7) |
| Middle row, outer | 20 (11) | 33 (8) |
| Middle row, inner | 21 (10) | 34 (9) |
| Lower arc, top | 22 (1) | 35 (6) |
| Lower arc, middle | 23 (2) | 36 (5) |
| Lower arc, bottom | 24 (3) | 37 (4) |

- LED 12 accepts and stores a color, but nothing visible lights up.
- Reading LED 13 returns values that don't look like a color, so it's probably past the end.
- The button LED idle effect reads as `40 17 1D 01` → `1D 01 <e>`; it was `1` (Constant).
- These command IDs come from [Boxflat](https://github.com/Lawstorant/boxflat) (`wheel-button-color*`, `id: [31, 1, 255, N]`).

## Telemetry

### RPM LEDs: working

The wheel has **16 RPM LEDs**: 3 on the left (indexes 0–2), 10 across the top (3–12) and 3 on the right (13–15). Live data drives them in two steps. Neither step gets a reply from the wheel.

1. **Palette.** Send `3F 17 19 00` followed by up to five `[index R G B]` entries per frame. Four frames cover all 16 LEDs. Without a palette, the lit LEDs show black, so nothing visible happens.
2. **Live mask.** Send `3F 17 1A 00 <lo> <hi>`: a 16-bit little-endian mask with one bit per LED (bit 0 = LED 0). Resend it a few times a second, even when nothing changes.

Other details:

- Telemetry mode for the RPM LEDs reads as `40 17 1C 00` → `1C 00 <m>` (0 off, 1 telemetry, 2 static). It was already 1 on this wheel.
- The wheel's idle effect stops as soon as live data arrives.
- RPM LED brightness (`1B 00`) applies to live data. At 0, the LEDs stay dark.
- Boxflat sends the same commands but assumes 10 LEDs and never sends a palette before the mask. That is probably why the first tries with its commands showed nothing.

The app's **RPM LEDs** page does all of this from SimHub telemetry, through the plugin in [`simhub-plugin/`](../simhub-plugin/).

### Display: works with AZOM

The display identifies as hardware RS21-W17-HW, the CS Pro's display module. It uses MOZA's dashboard protocol, which [AZOM's protocol notes](https://github.com/giantorth/AZOM/tree/main/docs/protocol) document:

1. Sessions are opened through the `0x43` tunnel (`7C 00` data, `FC 00` acknowledgements).
2. The host and display exchange the channel catalog and a tier definition.
3. The live data stream runs as `43 17 7D 23 32 00 23 32 <flag> 20 <bit-packed channels>`.

The `C3 71 7C 23 ...` frames the display sends about once a second belong to that session layer.

A single `41 17 FD DE` command does nothing on its own, which is why the earlier tests failed. AZOM drives this display successfully. This project doesn't reimplement the protocol; the bridge shares the hub with AZOM instead (see the README).

## Methods

- **ESP32 sniffer.** It listens on both cable lines at 2 Mbaud and prints checksum-validated frames. See [`sniffer/`](../sniffer/).
- **Single requests through the hub.** Use `tools/moza_send.ps1 -Req "GRP DEV payload..."`, with Pit House closed.
- **Input mapping.** Use `tools/moza_record.ps1`: it polls `0x44` and groups changes into actions while you press controls one at a time.
