# Recovering a wheel stuck in Boot Mode

## Symptoms

- After a power cycle, Pit House shows the wheel as **"Boot Mode"** with *"Device firmware version is invalid"*, even though it still shows a current version (for example V1.2.7.12).
- Pit House offers no upgrade or repair button.
- The wheel's buttons stop working, both in Pit House and in the bridge.
- On the cable, the wheel still answers the hub's keepalive (`3D`/`BD`) and identity reads (`06`). Display requests through `0x43` get empty replies, and the display's `C3 7C` status frames stop.

## What happened here

During this research, many requests that nobody had documented were sent to the wheel: empty payloads across many group numbers. Nothing visible happened at the time. After the next power cycle, though, the wheel came up in Boot Mode. The most likely explanation is that one of those requests set a "stay in bootloader" flag, which only took effect at boot.

## What does **not** work

The **MOZA Offline Firmware Update Tool** (v1.2.0.15) sees the wheel in boot mode: the *Update Wired* button turns red, and it reports hardware `RS21-W20-HW SM-CU-V10`. But it shows **"Hardware doesn't match!"**, because its package has **no W20 firmware**. Its steering firmware list only covers older wheels (RS21-D00…D03 and W00…W02).

- **Don't click *Update Wired*.**
- **Never edit its `config.json` to point at another wheel's firmware.** That could permanently brick the wheel.

Power cycling (unplugging and replugging the hub) doesn't clear it either.

## The fix: one reboot request

1. Close Pit House and all MOZA background services, the offline tool, and the bridge, so the hub's COM port is free.
2. Send **one** empty group `0x01` request to the wheel:
   ```powershell
   .\tools\moza_send.ps1 -Port COM5 -Req "01 17"
   ```
   It's normal to get no reply.
3. The wheel reboots. On the cable you'll see its normal boot log (`[INFO]param_manage.c ... Param: 3 Init Successfully`). After that, `0x44` returns live input state again.
4. Settings survive the reboot: paddle mode and LED brightness were unchanged.

If that doesn't work, contact MOZA support and ask for firmware for `RS21-W20-HW SM-CU-V10`.

## Avoiding it

- Stick to the requests listed as working in [PROTOCOL.md](PROTOCOL.md).
- Don't scan group numbers blindly. Learn requests passively first: sniff the bus while Pit House, or a MOZA base, talks to the wheel.
- Keep group `0x01` for recovery only.
