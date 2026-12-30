# Hardware monitor: plan

A small Windows tray app that shows whether anything in the PC is close to its limit. It is cleaner to read than Open Hardware Monitor, and it has one dashboard for the stats that matter.

Status: phases 0 to 4 are built, and the app is installed (2026-12-26). What has not been checked is listed under "Open" in the phase 4 results. The .NET 10 SDK and PawnIO 2.2.0 are installed. Phase 5 (sharing) is optional and has not been started. A clickable mockup is in [docs/dashboard-mockup.html](docs/dashboard-mockup.html).

## Decisions

| # | Decision | Answer |
|---|---|---|
| 1 | Install the PawnIO kernel driver? | Yes, installed |
| 2 | Install the .NET 10 SDK? | Yes, installed |
| 3 | Only for you, or for others too? | First only for you. The source is public since 2026-12-30. A ready-made download would still need an installer, code signing and testing on other hardware. |

## Phase 0 results

Recorded on this PC while other programs kept the CPU at 100 %. The recordings are in `tests/fixtures`.

| Run | Sensors found | What it adds |
|---|---|---|
| No admin, no driver | 285 | CPU load, all GPU readings, memory use, network |
| Admin, no driver | 319 | Both drives |
| Admin, with PawnIO | 446 | CPU temperature, power, clocks and voltage, all fans, board sensors, temperature of two memory sticks |

**The CPU was at its maximum temperature.** The package read 99 to 100 °C at about 134 W, with six of the seven board fan controls at 100 %. This was under full load. The cause has not been diagnosed.

What this means for the app:

- **A fixed 85 °C CPU limit would alarm constantly under load.** Use the CPU's own maximum, which the "Distance to TjMax" sensors give (100 °C here), and warn when little of it is left.
- **A missing reading can look like a real zero.** Without the driver, CPU power reads 0 W. Treat it as unavailable when PawnIO is missing.
- **Opening the sensors took 10 seconds** with the driver, against 2 to 4 without. The cause is the memory sticks, see phase 1.
- **One full read costs roughly 110 ms of CPU time.** That is an estimate from four reads on a busy PC. Reading everything each second would be about 0.7 % of this 16-thread CPU, so separate polling rates should reach the targets.
- **Most network entries are duplicates.** Windows reports 38, mainly filter layers of the same adapters. Show only real adapters that are connected.
- **Some "temperatures" are fixed values.** The 980 PRO lists its own 81 °C warning and 84 °C critical levels. Use them as limits and do not chart them.
- **The first read of a drive is wrong.** It reports 100 % activity and no speed, so discard it.
- **Hide readings that make no sense by default:** fans at 0 rpm on the board, and board temperatures of 7 and 15 °C.

## Phase 1 results

Measured with admin rights and PawnIO while other programs kept the CPU at about 90 %.

**Why the sensors start slowly.** Opening everything takes about 11 seconds, and 8.4 of them go to the memory group. The library reads each memory stick over the SMBus, which is slow, and nearly all of that time is waiting. The app now opens the groups one after another in the background with memory last. CPU and GPU values arrive after 1.6 seconds and everything except memory after 2.1.

| Measure | Target | Core alone, 25 s each |
|---|---|---|
| CPU use, dashboard open | under 2 % | 0.30 % |
| CPU use, in the tray | under 0.5 % | 0.03 % |
| Memory | under 120 MB | 64 to 69 MB |

These numbers leave out the user interface. Phase 2 has the numbers for the whole app.

What phase 2 has to know:

- **System memory use appears about 10 seconds after the start**, because it belongs to the memory group. Show that area as loading.
- **Events arrive on the reading thread.** Window code must hand them over without waiting (`BeginInvoke`, not `Invoke`), or closing the app can lock up. A handler that throws ends the readings.
- **A CPU alert is correct on this PC right now.** The CPU still reads 99 °C under load, with the limit at 95 °C.
- **Two GPU sensors share one id in the library** ("GPU Bus" and "GPU Memory"). The core gives them separate ids.
- **Only adapters with a gateway are listed**, which leaves "Ethernet" of the 38 on this PC.
- **Extra fan and lighting controllers and digital power supplies are not read.** None were found here.

## Phase 2 results

The dashboard is in `src/App`. It was checked with recordings and with live values as admin.

| Measure | Target | Whole app with admin rights, 15 to 20 s each |
|---|---|---|
| CPU use, dashboard open | under 2 % | 0.30 % and 1.33 % in two runs |
| CPU use, minimised | under 0.5 % | 0.03 % |
| Memory, minimised | under 120 MB | 101 MB |
| App size, without the .NET runtime | under 15 MB | 5 MB, also after phase 3 |

Memory here means private memory, as in phase 1. With the dashboard open it was 104 to 107 MB. The working set, which also counts files shared with other programs, was 175 to 188 MB.

What was decided along the way:

- **Drawing runs on the CPU, not the graphics card.** It costs no more and saves about 45 MB of private memory for the graphics driver. The app also puts no drawing load on the GPU it measures.
- **The app starts without admin rights** and offers "Restart as admin". Areas without values say what they need. Installed and started with Windows, it has them from the start (phase 4).
- **The status line never says all is fine while the CPU temperature is unknown.**
- **Colours follow Windows** or stay on light or dark. The choice is saved.
- **Charts keep the lowest and highest value per pixel**, so a one-second spike stays visible over an hour. Sleep leaves a gap in the line.
- **CommunityToolkit.Mvvm was not needed.** The window gets one finished view per update.
- **The interface is in English**, as in the mockup.

For development, `HardwareMonitor.exe --replay tests/fixtures/3-admin-with-driver.json` shows a recording instead of this PC. `--settings file` uses another settings file.

Differences from the mockup:

- The colour choice sits next to the time ranges at the right of the bar.
- Drives keep their maker, and fans have the board's names ("Fan #1") until you rename them.
- Speeds under 1 MB/s are shown in KB/s.
- The CPU limit is 95 °C, not 85 °C.

## Phase 3 results

Closing the window now leaves the app in the tray. "Exit" in the icon's menu ends it.

| Measure | Target | Result |
|---|---|---|
| Tray click to visible panel | under 200 ms | 10 to 17 ms in six clicks |
| CPU use, only in the tray | under 0.5 % | 0.06 % (20 s, with admin rights) |
| CPU use, dashboard open | under 2 % | 1.84 % (12 s, with admin rights, while the sensors were still opening) |
| CPU use, All sensors open | under 2 % | 1.09 % (12 s, without admin rights) |
| Memory, only in the tray | under 120 MB | 111 MB private (with admin rights) |

What was decided along the way:

- **One notification per sensor every 15 minutes.** This CPU keeps crossing its limit under load, and would otherwise report all day. The icon turns red for every alert. The open window counts as told, so nothing pops up then.
- **The icon shows the CPU temperature**, or the app's own icon when there is none. Both this and the notifications can be turned off in the icon's menu.
- **Pinning shows a hidden sensor, and hiding unpins.** Pinned sensors get a row of their own on the dashboard.
- **A renamed sensor also shows the name from the board**, instead of the separate column in the mockup. The kind of value is shown too, because names such as "CPU Core #1" exist several times. Since phase 4 it is a group of its own instead of a column.
- **One copy per settings file.** Starting the app again shows the window of the running copy, also when that one has admin rights.
- **Values older than 20 seconds disappear** from the icon and the panel.

## Phase 4 results

The app is installed in `C:\Program Files\HardwareMonitor` and starts with Windows, in the tray and with admin rights.

- Install or update: `install.ps1`, with `-StartWithWindows` for the start at login. End the app first.
- Remove: `install.ps1 -Uninstall`. Your settings stay.

| Measure | Target | Installed app, with admin rights |
|---|---|---|
| CPU use, in the tray | under 0.5 % | 0.04 % (30 minutes) |
| CPU use, dashboard open | under 2 % | 0.41 % (1 minute) |
| Memory, in the tray | under 120 MB | 98 to 112 MB private (30 minutes) |
| App size, without the .NET runtime | under 15 MB | 5.0 MB |
| Tray click to visible panel | under 200 ms | 10 to 17 ms, measured in phase 3 |

**Nothing grew in 30 minutes in the tray:** 109 MB at the start and 108 MB at the end, 571 and 554 handles. The window was closed the whole time.

What was decided along the way:

- **"Start with Windows" is in the icon's menu.** It only works from Program Files, because the task has admin rights. From any other folder the app says that it has to be installed first.
- **After sleep the app opens all sensors again**, as the library's own app does, because some chips answer wrongly until they are set up again. It notices sleep by waking up more than 20 seconds late.
- **Five seconds after the window closes the app gives its memory back.** Before that change the installed app stayed at 130 MB in the tray after the window had been open. Without admin rights it now drops from 106 to 88 MB.
- **The driver page appears when PawnIO is missing or older than 2.0**, which is the oldest version the library's own app accepts. It notices when the driver has been installed. "Go on without the driver" is remembered, and the status line still leads back to the page.

How sleep was checked: the app was paused for 30 seconds, and it showed new values 1.4 seconds after it went on (without admin rights). With admin rights, opening all sensors three times in a row lost none of the 260 with a value.

**Open:**

- A real sleep and resume of the PC.
- `install.ps1 -Uninstall` has not been run. Updating an installed copy works: all files were replaced, and the settings and the start with Windows stayed.
- The driver page was checked with recordings. The driver was not removed for it.
- What happens to the icon when Explorer restarts, and a whole day of running.
- That the installed app gives its memory back after its window closes. This was only measured without admin rights.

Limits can still only be changed in `settings.json`.

## Technology

| Part | Choice | Reason |
|---|---|---|
| Sensors | LibreHardwareMonitorLib 0.9.6 (stable, MPL-2.0) | Covers CPU, GPU, board, memory, drives and network, and supports .NET 10. |
| Low-level driver | Current PawnIO release (2.2.0 today), installed separately | The library uses it in place of WinRing0. We detect it and link to the official installer, and do not bundle it. |
| App | C#, .NET 10, WPF | Native, no embedded browser, and it uses the sensor library directly. |
| Charts | Drawn by our own small control | The dashboard only needs simple line charts, so a chart library would be dead weight. |
| Tray icon | `NotifyIcon` from Windows Forms | Included with .NET, so no extra package. |

That is one NuGet package, plus what it pulls in.

I ruled out Electron and Tauri. Electron ships a whole browser. Tauri would need Rust, which isn't installed, plus a separate .NET process for the sensors.

## What "slim" means

These are the targets. The results are under phase 4.

| Measure | Target |
|---|---|
| CPU use, in the tray | under 0.5 % |
| CPU use, dashboard open | under 2 % |
| Memory, in the tray | under 120 MB |
| App size, without the .NET runtime | under 15 MB |
| Tray click to visible panel | under 200 ms |

Polling is the main cost, so each sensor group gets its own rate:

| Group | Window open | In the tray |
|---|---|---|
| CPU, GPU | 1 s | 5 s |
| Memory, fans, network | 2 s | 10 s |
| Drives | 2 s | 60 s |

The library reads a drive's speed, temperature and health together, so they share one rate.

## Dashboard

The main idea is **headroom**. The top line says in words whether everything is fine and which part is closest to its limit. All charts share one time axis, so pointing at a spike in one shows the CPU and GPU values in all the others at that same moment.

| Area | Shows | Needs |
|---|---|---|
| CPU (i9-9900K) | Temperature, load, power | PawnIO, except load |
| GPU (RTX 4090) | Temperature, load, power | Nothing extra |
| Memory | System memory of 64 GB, graphics memory of 24 GB | Nothing extra |
| Drives (980 PRO, 870 EVO) | Temperature, read and write speed | Admin rights |
| Fans | Five board fan headers that report a speed, two GPU fans | PawnIO for the board fans |
| Network | Download and upload | Nothing extra |

Other views:

- **All sensors:** a searchable table with now, average, lowest and highest. The average covers the last 5, 10, 15 or 30 seconds, chosen at the top. Lowest and highest go back to the start of the app. You can rename, hide, or pin any sensor to the dashboard. Sensors are grouped by device and then by kind. Every group opens and closes with a click or the arrow keys, and the app remembers which ones are closed. A search opens every group with a match until it ends.
- **Tray panel:** five key readings on one click. The tray icon can show a live temperature.
- **Settings:** light or dark theme in the window, start with Windows in the icon's menu, limits only in `settings.json`.

Alerts fire only after a reading stays over its limit for 10 seconds, and clear once it drops 5 °C below. That avoids a flood of notifications from short spikes. The CPU limit is 5 °C below the CPU's own maximum, so 95 °C here and not the 85 °C shown in the mockup. The GPU starts at 83 °C, the 980 PRO at its own 81 °C and the 870 EVO at 70 °C. You can change all of them.

## Structure

```
HardwareMonitor.sln
  src/Core    sensor reading, history, alerts, settings (no UI)
  src/App     WPF window, tray panel, charts
  src/Probe   console tool: lists every sensor, times the start, measures the running cost
  tests/      tests for Core and App, run against recorded sensor data
  install.ps1 builds the app and installs, updates or removes it
```

- `ISensorSource` has two versions: the live one, and one that replays a recorded file. UI work and tests can then run without admin rights or the driver.
- Reading runs on one background thread and hands the UI a finished snapshot, so a slow sensor cannot freeze the window.
- History stays in memory: one hour in full detail, then 24 hours as one-minute lowest, average and highest. For about 150 sensors that is roughly 5 MB.
- Settings are one JSON file in `%APPDATA%`. The CSV log is off by default, see [Log](#log).

**Admin rights.** By default, only administrators can use PawnIO, so the app runs elevated as a single process. Starting with Windows uses a scheduled task with highest privileges, which avoids a prompt at every login. The app must be installed under Program Files, because an elevated task pointing to a user-writable folder would let other programs gain admin rights.

## Phases

| Phase | Work | Done when |
|---|---|---|
| 0. Probe (done) | Console tool that lists all sensors, run with and without PawnIO | Done. Only PawnIO 2.2.0 was tested, so the oldest version that works is unknown. |
| 1. Core (built) | Polling, history, alerts, settings, replay source, and the cause of the slow sensor start | All 52 tests pass and a 25-second run is within the CPU target. The one-hour run was replaced by 30 minutes with the installed app, see phase 4. |
| 2. Dashboard (done) | Window, charts, shared time axis, light and dark themes | Done. It matches the mockup with live data. "All sensors" joined the window in phase 3. |
| 3. Tray and sensors (built) | Tray panel, notifications, All sensors view with rename, hide and pin | Built and checked in short runs. **Open:** a whole day without opening the main window. |
| 4. Finish (built) | Start with Windows, missing-driver screen, measurements | Built, and every "slim" target is measured on the installed app. A real login on 2026-12-29 started the app by itself. **Open:** a real sleep and resume. |
| 5. Sharing (optional) | Installer, code signing, other hardware | Depends on decision 3. |

## Risks on this PC

| Risk | What I found | Plan |
|---|---|---|
| Board sensors have generic names | Confirmed. The chip (Nuvoton NCT6798D) is read, but fans are "Fan #1" to "Fan #7" and most voltages are unnamed. | Name each fan once in the app. Do not show unnamed voltages on the dashboard. |
| 870 EVO temperature may be missing | Resolved. It reads 34 °C behind the Intel RAID driver. | Nothing to do. |
| PawnIO may conflict with Memory Integrity | Resolved. The driver runs and returns readings with Memory Integrity on. | Leave Memory Integrity on. |
| FACEIT blocks PawnIO | Its anti-cheat rejects the certificate the driver is signed with. | If you play there, remove it with `winget uninstall namazso.PawnIO`. |
| Recordings name your network adapters | They hold 38 adapter names and IDs. | Done before publishing: the ids and the hardware addresses in them are replaced by placeholders. |
| Driver missing or removed | CPU temperature and board sensors would be unavailable. | The app still runs, and those areas explain what is missing and how to fix it. |
| Two monitors reading at once | Tools that share board sensors can disturb each other. | Compare readings with HWiNFO one at a time, not side by side. |

## Not in the first version

Overclocking, remote or phone access, Linux support, in-game overlay.

## Fan control

Built on 2026-12-26 and tried on the real board with "Fan #5", and part of the installed app since then. With all fans on automatic the app uses 0.11 % CPU and 105 MB in the tray (1 minute). The rules for heat, missing values, stopped fans and sleep are only covered by tests with a pretended board.

- **The page "Fans"** leaves each board fan on automatic, which is the default, or runs it at a fixed 40 to 100 %. One button switches all of them between 100 % and automatic.
- **Fixed fans run at 100 %** from 90 °C CPU or 83 °C graphics card until both have been 10 °C cooler for a minute. The first version gave them back to the board instead, which made them slower: the board ran them at 69 % at that heat.
- **The board takes over** when the CPU temperature is missing for 20 seconds (unless 100 % is chosen), when a fan stops, when another program keeps changing it, before sleep, and when the app ends.
- **A guard process** gives the fans back when the app crashes or is silent for a minute. It runs only while a fan is set and uses 6 MB. Without it no fan is touched.
- **A note on disk** (`fans.json` beside the settings) lets the next start give the fans back if app and guard were ended together. Ending the scheduled task by hand leaves the guard running, so this is only the second net.
- **"Fan #6" may not obey.** The board had it at a fixed 100 % already, yet its speed rises and falls with "Fan #1". It probably hangs on a connector that follows the CPU fan. Not checked.
- **Only the chip NCT6798D** can be set, because no other was tried. Graphics card fans and curves are left out.
- **The check on the board:** `Probe --fan-control 5 HardwareMonitor.exe result.txt` as admin sets one fan to 80 %. The chip showed the board's own mode again after a normal end (2.1 s), after a crash (0.2 s, by the guard), and after a crash together with the guard (by the next start).

### What the first test showed

`Probe --fan 5 result.txt` (as admin) sets one board fan to another speed for 10 seconds and gives it back.

- **The board obeys.** On 2026-12-26 "Fan #5" went from 100 % to 80 %, and from about 950 to 790 rpm within 5 seconds. It was the only fan set, and the other fans kept following their own curves.
- **Giving it back works.** The chip was in its automatic mode again (40), and the fan was back at about 950 rpm after 4 seconds.
- **The library first writes 0 %** when a fan is set for the first time, unless it already knows the value.
- **The library does nothing, without an error, when the bus is busy** for more than 10 ms. This also applies to giving a fan back. So every write has to hold the bus, and the result has to be read in the chip.
- **After a crash a fan stays at its last value** until something gives it back. The later check on the board confirmed this.

Not tested: the other board fans, the graphics card's fans, low speeds, and sleep while a fan is set.

## Log

Built on 2026-12-26 and part of the installed app. It is off until the user starts it with "Start log" in All sensors or "Record a log" in the icon's menu, and it is off again after a restart. Each start makes a new CSV file in `Documents\Hardware monitor` with one column per shown sensor, and one line per reading: every second with the window open, every 5 seconds in the tray. Numbers and separators follow the Windows region, so Excel opens it directly.
