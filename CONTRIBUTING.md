# Contributing to ClevoControl

Thanks for helping! ClevoControl is a small community project, and every Clevo model is a little different –
so reports from real hardware are just as valuable as code.

* [Ways to help](#ways-to-help)
* [Building](#building)
* [How the code is organised](#how-the-code-is-organised)
* [Safety rules for EC commands](#safety-rules-for-ec-commands)
* [Pull requests](#pull-requests)

## Ways to help

| You have … | Please … |
|---|---|
| a Clevo-based laptop (any brand) | open a [model report](https://github.com/Jannik99/ClevoControl/issues/new?template=model_report.yml). Partial results ("colors work, fans don't") are very welcome. |
| a Windows Clevo laptop other than the development model | test the app and file a [model report](https://github.com/Jannik99/ClevoControl/issues/new?template=model_report.yml). |
| found a bug | open a [bug report](https://github.com/Jannik99/ClevoControl/issues/new?template=bug_report.yml) and attach the log (`%APPDATA%\ClevoControl\clevocontrol.log`). |
| an idea | open an issue first, so we can agree on the approach before you invest time. |
| some C# time | pick an issue labelled `good first issue` / `help wanted`, or improve Windows hardware compatibility, translations or lighting effects. |

## Building

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```powershell
git clone https://github.com/Jannik99/ClevoControl.git
cd ClevoControl
dotnet build -c Release
dotnet test -c Release --filter "FullyQualifiedName!~ScreenTests&FullyQualifiedName!~MonitorTests"
```

* Build and test on Windows x64. `ScreenTests` and `MonitorTests` need an interactive desktop session; CI skips them.
* Run without a Clevo laptop: `ClevoControl.exe --simulate` / `clevoctl --simulate status`.

Release builds (self-contained, single file):

```bash
dotnet publish src/ClevoControl.App -c Release -r win-x64   --self-contained -p:PublishSingleFile=true -o publish
dotnet publish src/ClevoControl.Cli -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

CI (`.github/workflows/build.yml`) builds and tests on Windows for every pull request.

## How the code is organised

```
src/
  ClevoControl.Core/          Windows x64 library – all logic lives here
    Hardware/                 IClevoHardware + Windows and simulated backends
    Platform/                 Windows APIs for sound, power, capture, input and processes
    Services/                 fans, power, sensors, sound, battery and keyboard hook
    Lighting/                 lighting engine and effects, screen/audio sampling
    Settings/                 settings.json model and store
    ControlCenter.cs          wires services together for the app and `clevoctl daemon`
  ClevoControl.App/           Windows desktop app (WPF)
  ClevoControl.Cli/           Windows x64 `clevoctl` command-line tool
 tests/ClevoControl.Tests/    xUnit tests
 docs/                        PROTOCOL.md (EC commands), OVERCLOCKING.md
```

Guidelines:

* Logic goes into **Core**, and the app presents it. Reach Core functionality through `clevoctl` where appropriate.
* All hardware access goes through **`IClevoHardware`**. Never call the driver DLL from anywhere else.
* The UI is bilingual: use `Loc.T("Deutsch", "English")` for every visible string.
* Keep dependencies minimal. New NuGet packages need a good reason.

## Safety rules for EC commands

The embedded controller runs the fans and power management. A wrong command can make a laptop overheat or misbehave.

1. **Only send commands that are verified** – on real hardware or from Clevo's own software. Document every command in [docs/PROTOCOL.md](docs/PROTOCOL.md) with its source.
2. **Never probe** unknown commands or sub-commands "to see what happens".
3. **Fans must always fall back to the firmware** on exit, sleep, implausible sensor values and errors.
   Do not weaken the safety net in `FanController` (≥ 35 % from 70 °C, ≥ 70 % from 80 °C, 100 % from 88 °C).
4. Do not copy code from projects with incompatible licences. Facts (command numbers, data layouts) are fine;
   write the code yourself and note where the information came from.

## Pull requests

* One topic per pull request; small is good.
* `dotnet build` must have no warnings and the tests must pass.
* Say on which model and OS you tested, or "not tested on hardware".
* Update the docs (README and PROTOCOL.md) when behaviour changes.
* Code, comments, commit messages and docs are in English. UI strings are German + English (`Loc.T`).

By contributing you agree that your contribution is licensed under the [MIT License](LICENSE).
