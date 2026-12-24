# WinRedline

A redline for your PC. This small Windows app watches free memory and the temperature of the processor and graphics card. When the needle reaches the yellow zone it warns you with a sound. In the red zone it closes the apps you chose, before everything freezes.

![WinRedline window](docs/screenshot.png)

## Install

Download `WinRedlineSetup.exe` from the [website](https://t-shai.github.io/winredline/) or the [releases](https://github.com/T-Shai/winredline/releases), then run it. It installs for your user only and needs no administrator rights. Remove it from Windows Settings > Apps.

The installer is not signed, so Windows SmartScreen may show a warning the first time.

Needs 64-bit Windows 10 or 11.

## How it works

- **Two limits for each reading.** Yellow is the warning, red closes apps. Drag them to change them.
- **You choose the apps.** Only the apps in your list are ever closed. The list starts empty. The picker shows how much RAM and graphics card each app uses.
- **One app at a time.** It closes the app using the most memory first. If the graphics card is too hot, it closes the app using the card most. It moves on to the next one only if that was not enough.
- **Closing normally first.** The app gets a normal close request so it can save, then is forced to stop if it takes too long: 10 seconds when memory is still short, 60 seconds otherwise. Unsaved work can be lost.
- **Logs.** Readings are written every second while a chosen app is running, so you can see what happened just before a freeze. Logs older than 14 days are removed.

Default limits depend on the PC: 10% and 5% of memory, and just under the temperature where the graphics card slows itself down.

## Limits

- Processor temperature comes from the sensor Windows exposes. Some desktops do not have one.
- It cannot close an app that runs as administrator.
- It cannot help if the freeze comes from a driver or from faulty hardware, but the log can help you tell.

Settings and logs are in `%LOCALAPPDATA%\WinRedline`. Nothing is sent over the network.

WinRedline is an independent project, not affiliated with Microsoft.

## Translate

Languages are gettext files in `lang`. Copy `lang/fr.po`, translate the `msgstr` lines and name the file after the language, for example `de.po`. It then appears in the language menu, no rebuild needed.

## Build

Nothing to install: it uses the C# compiler that ships with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This creates `WinRedline.exe` and `dist\WinRedlineSetup.exe`.
