# MOZA Mustang GTD wheel bridge

This project gets a **MOZA Mustang GTD steering wheel (model W20)** working on a wheel base that isn't made by MOZA. The wheel connects through the **MOZA Universal Hub**. Pit House 2.0.3.3 detects the wheel but reports *"This device type is not supported by the current version"*. As a result, none of the wheel's buttons, rotaries or clutch paddles reach Windows.

The repo contains:

- **[A vJoy bridge for Windows](bridge/).** It reads the wheel's controls through the hub's serial port and presents them as a vJoy game controller. That gives you 120 buttons plus the analog dual clutch, ready to map in your games.
- **[Protocol notes](docs/PROTOCOL.md).** They cover the MOZA serial framing, the wheel's 26-byte input-state message, and the settings that are confirmed to work.
- **[A listen-only ESP32 sniffer](sniffer/)** for the 2 Mbaud bus between the hub and the wheel, plus **[wiring notes](docs/HARDWARE.md)**.
- **[PowerShell tools](tools/)** for sending single requests, recording inputs, and setting LED brightness.
- **[Boot Mode recovery](docs/RECOVERY.md)**, the fix for a wheel stuck in "Boot Mode, Device firmware version is invalid".

> **Unofficial.** This project is not affiliated with, endorsed by, or supported by MOZA Racing. "MOZA" and "Mustang" are trademarks of their respective owners. Sending commands to your wheel is at your own risk; read [RECOVERY.md](docs/RECOVERY.md) before you experiment.

## Supported hardware

The information below is what the devices report about themselves:

| Part | Model info |
|---|---|
| Wheel | MOZA Mustang GTD steering wheel, model **W20**: hardware `RS21-W20-HW SM-CU-V10`, software `RS21-W20-MC SW`, firmware 1.2.7.12 |
| Display | "W20 Display": hardware `RS21-W17-HW RGB`, `DU-V11`, firmware 1.2.7.15 |
| Hub | MOZA Universal Hub: USB `346E:0020`, firmware 1.2.1.6 |
| Tested base | Logitech G PRO RS50. Steering and force feedback stay in G HUB, so this project only handles the MOZA wheel's controls. |

The input layout described here (buttons, rotaries, clutch bytes) has only been verified on the W20. Other MOZA wheels on the same bus probably use the same framing, but their inputs are likely laid out differently. The [recorder tool](tools/moza_record.ps1) lets you work out the layout for your own wheel.

## What works

| Feature | Status |
|---|---|
| All momentary buttons, including the hat switch, the push-and-twist functions, and the TC/BB knobs | Working, vJoy buttons 1–48 |
| Encoders | Working: one short press per step |
| Four 12-position rotary switches | Working: one button per position |
| Analog dual clutch | Working when the wheel's paddle mode is **Split**. Left clutch is RX, right clutch is RY, and Z is the higher of the two. |
| LED brightness (RPM and button LEDs) | Working, via `tools/moza_brightness.ps1` |
| Telemetry on the RPM LEDs and screen | **Not working.** The wheel ignores the telemetry commands that are publicly known. See [PROTOCOL.md](docs/PROTOCOL.md#telemetry). |

## Quick start (vJoy bridge)

1. Install **[vJoy](https://github.com/BrunnerInnovation/vJoy/releases)**. In *Configure vJoy*, set device 1 to **128 buttons** and enable axes **RX, RY and Z**.
2. Install the **[.NET 10 SDK](https://dotnet.microsoft.com/download)**, then build:
   ```powershell
   cd bridge
   dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
   ```
3. **Close Pit House and its background services:** MOZA Pit House, pithouse-backend, MOZADeviceService and MOZA Game Service. Only one program at a time can open the hub's serial port.
4. Run `bridge\publish\MozaWheelBridge.exe`. It finds the hub's COM port automatically from its USB ID. You can also name the port yourself, for example `MozaWheelBridge.exe COM5`.
5. For the analog clutch, set the wheel's paddle mode to **Split**. You only need to do this once, because the wheel remembers the setting:
   ```powershell
   .\tools\moza_send.ps1 -Port COM5 -Req "3F 17 03 03"
   ```

Options: `-v` prints the poll rate. `--hold-rotaries` holds the button for the current rotary position instead of sending a short press. `--rotary-steps` adds separate "step up / step down" buttons (105–112) for each rotary.

### vJoy button layout

| vJoy buttons | Source |
|---|---|
| 1–48 | Momentary buttons (bitmask in state bytes 12–17) |
| 49–56 | Encoder direction counters (state bytes 20–23); a short press for each step |
| 57–104 | Rotaries A–D, 12 positions each (state bytes 0–3) |
| 105–112 | Rotary step up/down, only with `--rotary-steps` |
| 113–120 | Knob step counters (state bytes 6–9); a short press for each step |
| Axes RX / RY / Z | Left clutch / right clutch / combined, in Split mode only |

### Hiding the hub's own controllers

The Universal Hub also shows up as two HID game controllers ("Universal Hub 1/2"). Games can pick them up as extra, unused devices. `tools\disable_hub_controllers.ps1` disables those two interfaces and leaves the COM port alone. Run it as administrator; one of the interfaces may only be disabled after a restart. To reverse it, re-enable the devices in Device Manager.

## Status and plans

These are working tools and research, not a finished app yet. A standalone Windows app with a settings UI is planned. Contributions are welcome, especially:

- captures from other MOZA wheels;
- anything about how the display or RPM LEDs receive telemetry.

## License

[MIT](LICENSE)
