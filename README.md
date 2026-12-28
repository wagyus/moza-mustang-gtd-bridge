# MOZA Mustang GTD wheel bridge

This project gets a **MOZA Mustang GTD steering wheel (model W20)** working on a wheel base that isn't made by MOZA. The wheel connects through the **MOZA Universal Hub**. Pit House 2.0.3.3 detects the wheel but reports *"This device type is not supported by the current version"*. As a result, none of the wheel's buttons, rotaries or clutch paddles reach Windows.

The repo contains:

- **[A Windows app](app/)** that runs the bridge, shows its log, tests the wheel's inputs, hides the hub's extra gamepads, changes wheel settings, and drives the 16 RPM LEDs from game telemetry.
- **[A SimHub plugin](simhub-plugin/)** that sends RPM and shift data from any game SimHub supports to the app. It also lets the bridge share the hub with [AZOM](https://github.com/giantorth/AZOM), which drives the wheel's display.
- **[A vJoy bridge](core/)** (also available as a [console version](bridge/)). It reads the wheel's controls through the hub's serial port and presents them as a vJoy game controller. That gives you 120 buttons plus the analog dual clutch, ready to map in your games.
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
| LED brightness (RPM and button LEDs) | Working, in the app's Settings page or via `tools/moza_brightness.ps1` |
| Button LED colors (12 RGB buttons) | Working, in the app's Settings page. LED-to-button map in [PROTOCOL.md](docs/PROTOCOL.md#button-leds) |
| RPM LEDs from game telemetry (all 16) | Working through SimHub and the app's RPM LEDs page: fill patterns (left to right, outside in, inside out), color schemes, shift flash, pit limiter. See [PROTOCOL.md](docs/PROTOCOL.md#telemetry). |
| Display (gear, speed, fuel, delta, ...) | Working with [AZOM](https://github.com/giantorth/AZOM) in SimHub, running alongside the bridge. See [Using the wheel's display](#using-the-wheels-display-with-azom). |

## Quick start (Windows app)

1. Install **[vJoy](https://github.com/BrunnerInnovation/vJoy/releases)**. In *Configure vJoy*, set device 1 to **128 buttons** and enable axes **RX, RY and Z**.
2. Install the **[.NET 10 SDK](https://dotnet.microsoft.com/download)**, then build the app:
   ```powershell
   cd app
   dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
   ```
3. Run `app\publish\MozaMustangBridge.exe`.
   - **Bridge page.** **Start bridge** connects to the hub; it finds the COM port by its USB ID. The wheel icon pulses while it connects and lights up once the wheel answers. The log underneath shows what the bridge is doing.
   - If Pit House or its services are running, a banner offers to close them. Only one program at a time can open the hub's serial port.
   - **Hub gamepads.** The two gamepad icons light up when Windows lists the hub's own controllers as gamepads. **Disable hub gamepads** hides them, after one administrator prompt.
   - **Test Inputs page.** Shows every vJoy button as it fires, the shift paddles (vJoy 49/50), and both clutch axes.
   - **RPM LEDs page.** **Install SimHub plugin** copies the plugin into SimHub (one administrator prompt). Restart SimHub and enable *MOZA Mustang GTD Bridge telemetry* when it asks. While the bridge runs, the wheel's RPM LEDs follow the game. Pick a fill pattern, which LEDs to use, a color scheme or your own colors, and where the bar starts. A test slider lets you try it without a game.
   - **Settings page.** Port, vJoy device, rotary behaviour and press length, plus auto-start. It also reads and writes the wheel's own settings: paddle mode, RPM LED and button LED brightness, and the color of each button LED.
4. For the analog clutch, set **Paddle mode** to **Split** under Settings, then **Wheel settings, Apply to wheel**. You only need to do this once, because the wheel remembers it.

App settings are saved in `%AppData%\MozaMustangBridge\settings.json`.

### Console version

`bridge/` is the same bridge without a window:

```powershell
cd bridge
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
.\publish\MozaWheelBridge.exe [COM5] [-v] [--hold-rotaries] [--rotary-steps] [--hub-gamepads]
```

Options:

- `-v` prints the poll rate.
- `--hold-rotaries` holds the button for the current rotary position instead of sending a short press.
- `--rotary-steps` adds separate "step up / step down" buttons (105–112) for each rotary.
- `--hub-gamepads` prints the state of the hub's game-controller interfaces, then exits.

### Project layout

| Folder | Contents |
|---|---|
| `core/` | Shared bridge library: protocol framing, the input mapper, vJoy output, hub gamepad detection, wheel settings |
| `app/` | WPF app (.NET 10) |
| `bridge/` | Console bridge |
| `simhub-plugin/` | SimHub plugin (.NET Framework 4.8): telemetry for the RPM LEDs, plus the relay through AZOM. It builds against your SimHub install; `dist/` holds the release build that the app embeds |
| `sniffer/`, `tools/`, `docs/` | ESP32 sniffer, PowerShell tools, protocol and hardware notes |

### vJoy button layout

| vJoy buttons | Source |
|---|---|
| 1–48 | Momentary buttons (bitmask in state bytes 12–17) |
| 49–56 | Encoder direction counters (state bytes 20–23); a short press for each step |
| 57–104 | Rotaries A–D, 12 positions each (state bytes 0–3) |
| 105–112 | Rotary step up/down, only with `--rotary-steps` |
| 113–120 | Knob step counters (state bytes 6–9); a short press for each step |
| Axes RX / RY / Z | Left clutch / right clutch / combined, in Split mode only |

### Using the wheel's display (with AZOM)

The display runs MOZA's dashboard protocol. Its hardware ID is RS21-W17-HW, the same display module as the CS Pro. [AZOM](https://github.com/giantorth/AZOM), a separate open-source SimHub plugin, already speaks that protocol and drives the display. AZOM needs the hub's serial port for itself, but our plugin lets the two share it:

1. Install AZOM in SimHub, following its own instructions, and our plugin from the app's RPM LEDs page.
2. Start SimHub. AZOM opens the hub, and our plugin attaches to AZOM's connection.
3. Start the bridge. It notices AZOM and goes through it, showing *"through AZOM in SimHub"*. If the bridge already held the port, it hands it over by itself.

Buttons, clutch, button LED settings and our RPM LEDs then go through AZOM's connection. Polling runs at about 100 Hz instead of about 700 Hz, to leave room for AZOM's display traffic. For safety, the relay only passes wheel commands in groups `0x44`, `0x40` and `0x3F`. AZOM can drive the RPM LEDs too, so use either AZOM's LED feature or ours, not both. Without AZOM, the bridge uses the serial port directly, as before.

### Hiding the hub's own controllers

The Universal Hub also shows up as two HID game controllers ("Universal Hub 1/2"). Games can pick them up as extra, unused devices.

- In the app, the Bridge page shows their state and has **Disable hub gamepads** and **Re-enable** buttons.
- Without the app, run `tools\disable_hub_controllers.ps1` as administrator.

Either way, only the two controller interfaces are disabled, never the COM port. A disable sometimes needs a Windows restart to finish; the app shows this as "Restart Windows to finish". Disabling is tied to the USB port, so if you move the hub to another port the gamepads come back and need disabling again.

## Status and plans

The Windows app is an early version. Ready-made exes are on the [Releases](../../releases) page, or build from source as shown above. Contributions are welcome, especially:

- captures from other MOZA wheels;
- anything about how the display receives telemetry.

## License

[MIT](LICENSE)
