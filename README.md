# Hardware monitor

[![CI](https://github.com/DonMischo/HardwareMonitor/actions/workflows/ci.yml/badge.svg)](https://github.com/DonMischo/HardwareMonitor/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A slim Windows tray app that shows whether anything in your PC is close to its limit.

![The dashboard with CPU, graphics card, memory, drives, fans and network](docs/images/dashboard.png)

* **Dashboard:** the top line says in words whether everything is fine. All charts share one time axis, so pointing at a
  spike in one shows every other value at that moment.
* **All sensors:** searchable and grouped by device, with now, average, lowest and highest. Rename, hide or pin any of them.
* **Tray:** the icon shows the CPU temperature, one click opens the key readings, and a notification appears when a part
  stays too hot.
* **Fan control:** leave a board fan on automatic or set it to a fixed 40 to 100 %. See [Fan control](#fan-control) for
  what is supported.
* **Log:** writes the shown sensors to a CSV file when you start it.
* **Slim:** 0.04 % CPU and about 110 MB of memory in the tray, measured over 30 minutes on an i9-9900K.

The screenshots play a recording of a PC under full load, which is why the CPU is over its limit.

| All sensors | Fans |
|---|---|
| ![The list of all sensors](docs/images/sensors.png) | ![The page for fan control](docs/images/fans.png) |

> [!NOTE]
> So far this has only been tried on one PC: Windows 11, ASUS TUF Z390-PLUS GAMING, i9-9900K and RTX 4090. The sensors come
> from LibreHardwareMonitor, which knows a lot more hardware, but expect rough edges and please
> [report them](https://github.com/DonMischo/HardwareMonitor/issues).

## Install

There is no ready-made download yet, so the script builds the app on your PC.

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Install [PawnIO](https://pawnio.eu), the driver for CPU temperature, power and the board's sensors. The app also runs
   without it and says what is missing.
3. Get the code and run the installer. It asks for admin rights to copy the app to Program Files.

```powershell
git clone https://github.com/DonMischo/HardwareMonitor.git
cd HardwareMonitor
powershell -ExecutionPolicy Bypass -File install.ps1 -StartWithWindows
```

Leave out `-StartWithWindows` if you prefer to start it yourself. To update, end the app through its tray icon, run
`git pull` and then the installer again. `install.ps1 -Uninstall` removes the app and keeps your settings.

**Try it without installing.** This plays a recording and needs neither admin rights nor the driver:

```powershell
dotnet run --project src/App -- --replay tests/fixtures/3-admin-with-driver.json
```

## Fan control

> [!WARNING]
> Setting fans by hand can let parts overheat. Use it at your own risk, and watch the temperatures after a change.

Only boards with the chip **Nuvoton NCT6798D** are supported. On others the fans are shown but cannot be set. Fans of the
graphics card and fan curves are not supported.

* Every fan is on automatic until you change it.
* Fixed fans run at 100 % from 90 °C CPU or 83 °C graphics card, until both have been 10 °C cooler for a minute.
* The board takes over again when a fan stops, when another program changes it, when the CPU temperature is missing
  (unless you chose 100 %), before sleep and when the app ends.
* A small guard process gives the fans back if the app crashes.

## Settings and data

* Settings are in `%APPDATA%\HardwareMonitor`. Limits for alerts can only be changed there, in `settings.json`.
* Logs are in `Documents\Hardware monitor`.
* The app does not contact any server.

## Development

[CONTRIBUTING.md](CONTRIBUTING.md) explains the setup and [PLAN.md](PLAN.md) the decisions and measurements.

## Support

If the app is useful to you, you can [buy me a coffee on Ko-fi](https://ko-fi.com/DonMischo).

## License

[MIT](LICENSE). The app uses these libraries, which NuGet downloads during the build:

* [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), MPL-2.0, and with it
  [DiskInfoToolkit](https://github.com/Blacktempel/DiskInfoToolkit), [RAMSPDToolkit](https://github.com/Blacktempel/RAMSPDToolkit)
  and [BlackSharp](https://github.com/Blacktempel/BlackSharp), all MPL-2.0
* [HidSharp](https://software.seekye.com/hidsharp), Apache-2.0

PawnIO is a separate program with its own license.
