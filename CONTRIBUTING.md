# Contributing

Thanks for helping. The app has one rule that matters more than the others: **it stays slim.** The targets are in
[PLAN.md](PLAN.md): under 0.5 % CPU and 120 MB in the tray.

## Setup

You need Windows 10 or 11 (64-bit) and the .NET 10 SDK.

```powershell
dotnet build
dotnet test
dotnet run --project src/App -- --replay tests/fixtures/3-admin-with-driver.json --settings test-settings.json
```

`--replay` shows a recording instead of your PC, so you need neither admin rights nor the driver. `--settings` keeps your
own settings untouched.

## How the code is laid out

* `src/Core` reads sensors and holds history, alerts, fan control, log and settings. It has no user interface.
* `src/App` is the WPF window, the tray icon and the charts.
* `src/Probe` is a console tool that lists every sensor and measures the running cost.
* `tests` runs against recorded sensor data.

## Pull requests

* Add or adjust a test when behaviour changes.
* Say what you tried on real hardware, and on which board.
* **Fan control needs extra care.** Support for another chip has to be tried on a real board: set a fan, give it back, and
  do the same after a crash. `Probe --fan` and `Probe --fan-control` help with that.
* A recording made with `Probe --out` holds the names and ids of your network adapters. Remove them before you share it.
* By contributing you agree that your work is released under the MIT license of this project.
