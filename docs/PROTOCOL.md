# Clevo DCHU protocol notes

How ClevoControl talks to the embedded controller (EC). Everything here was either taken from the
P/Invoke metadata / call sites of Clevo's own Control Center apps or verified on a Clevo N9x0TD_TF.
Nothing was copied from other projects' source code; protocol details are documented with their sources where available.

## The DLL

`InsydeDCHU.dll` is installed by Clevo's driver package into
`C:\Windows\System32\DriverStore\FileRepository\acpibridge*.inf_amd64_*\`. It works without admin rights.

```c
// stdcall/cdecl are identical on x64
int SetDCHU_Data(int command, uint8_t* data, int length);       // returns command on success
int GetDCHU_Data_Buffer(int command, uint8_t* buffer /*256*/);
int GetDCHU_Data_Integer(int command, int* value);
int ReadAppSettings(int page, int offset, int length, uint8_t* buffer);   // Clevo app settings store
int WriteAppSettings(int page, int offset, int length, uint8_t* buffer);
int SetDCHU_DataEx(int command, uint8_t* data, int length, uint8_t* out);
```

Most setters take a 32-bit little-endian argument (`length = 4`).

## Read commands

| Command | Buffer contents |
|---|---|
| `0x0C` fan info | `[2..3]` CPU fan period (big endian), `[4..5]` GPU fan, `[6..7]` GPU2 fan · RPM = `2156250 / period` · `[16]` CPU duty (0–255), `[18]` CPU °C, `[19]` GPU duty, `[21]` GPU °C, `[22]` GPU2 duty, `[24]` GPU2 °C |
| `0x0D` specs | `[0x0F]` keyboard type: `0x00` none, `0x01` white, `0x02` 3-zone RGB, `0x06` 1-zone RGB, `0xF3` per-key-capable keyboard (the app drives a uniform color through the EC) |

## Keyboard – command `0x67` (103)

| Argument | Meaning |
|---|---|
| `0xF0BBRRGG` | color zone 0 (single zone / left). Note the byte order **B, R, G** |
| `0xF1BBRRGG`, `0xF2BBRRGG` | zone 1 (center), zone 2 (right) on 3-zone keyboards |
| `0xF40000LL` | brightness `LL` = 0–255 |
| `0xE007F001` / `0xE0003001` | backlight on / off |

ClevoControl sends the selected color uniformly to each keyboard zone and does not invoke animation effects.
Single-zone LEDs are red/blue heavy; ClevoControl applies a configurable gain (default R 71 %, G 100 %, B 78 %).
When a supported ITE keyboard HID collection is detected, ClevoControl uses that controller for static lighting instead: ITE 829x (`048d:8910`, usage `0xFF89/0xCC`) accepts per-LED `CC 01 id R G B` reports and brightness `CC 09 level 02 00 00`; ITE 8291 collections use a uniform six-row HID frame. The X58 light bar collection (`048d:8911`, usage `0xFF89/0xCD`) is distinct and is not treated as a keyboard.

## Chassis light bars

Three distinct HID controllers are supported: the Clevo light bar (`048d:7001`, usage page `0xFF03` / usage `0x02`, feature report ≥ 8 bytes), Tongfang/Ionico light bar (`048d:6005`, usage page `0xFF03` / usage `0x01`, feature report ≥ 9 bytes, output report ≥ 65 bytes), and ITE 8911 X58 light bar (`048d:8911`, usage page `0xFF89` / usage `0xCD`, feature report ≥ 9 bytes).

For the Clevo light bar, the 8-byte feature reports follow the ITE 8291 revision 0.03 protocol used by OpenRGB's CLEVO lightbar driver. A color is `14 00 01 RR GG BB 00 00`; the direct static mode is `08 22 01 0B brightness 01 00 00` (brightness 0–100). Turn-off sends `12 00 03 00 00 00 00 00`, then `08 05 …`, `08 01 …`, and `1A 00 00 00 00 00 00 01`.

For the Tongfang/Ionico light bar, the direct-color sequence follows OpenRGB's [Ionico controller](https://github.com/CalcProgrammer1/OpenRGB/tree/master/Controllers/IonicoController):

1. Feature report `00 08 02 33 00 BB 08 00 00` selects direct mode (`BB` is brightness 0–50).
2. Feature report `00 12 00 00 00 00 00 00 00` begins a color transfer.
3. A 65-byte output report carries repeated `R,B,G` values.
4. Feature report `00 12 00 01 00 00 00 00 00` commits the transfer.

The controller's direct report has room for 21 complete RGB triplets, although OpenRGB declares 22 bar LEDs; the final report byte is left zero rather than sending a partial color. Off is feature report `00 09 02 00 00 00 00 00 00`. ClevoControl does not send the controller's BIOS-save command.

For the ITE 8911 X58 controller, Windows uses a 64-byte feature frame even though its HID collection reports a 9-byte feature length. Report byte 0 is ID `CD`, byte 1 is command `E2`, byte 2 onward contains the command payload, and the remainder is zero padded. The implemented static-color sequence is effect `05`, color `03 <id>`, brightness `02 <level+1>`, then speed `01 03`. Brightness levels are 0–4; level 0 turns the bar off. The controller supports seven fixed color IDs (red, yellow, lime, green, cyan, blue, purple), so the color picker maps custom RGB values to the nearest supported color. The protocol details are documented at [avellcc's X58 reverse-engineering notes](https://github.com/hugo-andrade/avellcc/blob/main/docs/lightbar-re.md).

## Fans

| Command | Argument | Meaning |
|---|---|---|
| `0x79` (121) | `0x01000000` | fan mode auto |
| `0x79` | `0x01000001` | fan mode max |
| `0x68` (104) | `0x00GGGGCC` | fixed duty per fan (CPU, GPU1, GPU2 bytes, 0–255) |

A duty written with `0x68` is **not** cancelled by "auto" while the EC already thinks it is in auto mode.
Switching to max and back to auto (`0x01000001` → `0x01000000`) resets it reliably. `0x69` alone did not.

## Performance profile – command `0x79`, sub-command `0x19`

Argument `0x190000VV`, where `VV` is simply Clevo's UI index (verified from the IL of Clevo's Fn-key app):

| Profile | UI index (`ReadAppSettings(1, 1)`) = EC value |
|---|---|
| Quiet | 0 |
| Power saving | 1 |
| Performance | 2 (Clevo adds `0x80` when "turbo fan" is enabled, `0x40` for an unknown model option) |
| Entertainment | 3 |

> ClevoControl 0.1.0 used a wrong, permuted mapping (Performance was sent as Quiet). Fixed in 0.1.1.

Clevo's apps also store the UI index with `WriteAppSettings(1, 1, 1, …)`; ClevoControl does the same so both stay in sync.

## Other `0x79` sub-commands seen in Clevo's apps (not used)

`0x18`, `0x1A` (airplane mode), `0x22`, `0x27`, `0x28`, `0x29`, `0x2A`, `0x2C`, `0x2D`. Their meaning is unknown; the strings in Clevo's apps are encrypted.
They are deliberately **not** probed – writing unknown EC commands can misconfigure the hardware.

## App settings store (read only in ClevoControl)

| Page, offset | Meaning |
|---|---|
| 1, 1 | performance profile (UI index) |
| 2, 32 | keyboard mode in Clevo's app |
| 2, 35 | keyboard brightness level in Clevo's app |
| 4, 5 | fan mode in Clevo's app |

## SetDCHU_DataEx – command `4` (request/response, 256 bytes each)

Only exported by the InsydeDCHU.dll copies inside Clevo's Store apps (not by the driver-store copy).
ClevoControl copies such a DLL into `%LOCALAPPDATA%\ClevoControl\dchu` on first use.
The first request byte is a sub-command (seen in Clevo's Control Center):

| Sub | Direction | Meaning |
|---|---|---|
| `30` | read | FlexiCharger: `[0]` enabled, `[1]` start %, `[2]` stop %, `[16..31]` allowed start values, `[32..47]` allowed stop values (all zero = not supported) |
| `31` | write | FlexiCharger: request `[31, enabled, start, stop]` |
| `7`, `8`, `21`, `22`, `24`, `25`, `26` | ? | other Control Center features, not used |

On the N9x0TD_TF the FlexiCharger response is all zero (not supported via software; the BIOS option is the only way there).