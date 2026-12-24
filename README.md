# UPS Mode

English | [Русский](README.ru.md)

A Windows program for the time when the power is out and the PC runs on a UPS. One button makes the PC use less power, so that the battery lasts longer and you can finish your work. When the power is back, another button restores everything. It can also hibernate the PC, so that nothing that is open gets lost.

**You press the button yourself.** The program does not talk to the UPS: it does not notice a power cut and does not show the battery charge. That is why it works with any UPS, even one without a USB cable.

## Download

**[Download UpsMode-portable.exe](https://github.com/loollolka/UpsPowerSaver/releases/latest/download/UpsMode-portable.exe)** (59 MB, Windows 10 or 11, 64-bit)

1. Put the file in a folder of its own where it will stay: the program keeps its settings next to it. There is nothing to install.
2. Run it. The file has no paid signature, so Windows may show "Windows protected your PC": click "More info", then "Run anyway". The SHA-256 of every file is in the release notes, and you can build the program yourself, see below.
3. To update, press "Restore everything" if power saving is on, close the window and replace the file. Your settings stay.
4. To remove it, press "Restore everything" if power saving is on, close the window, then delete the file together with `profiles.json`, `upsmode.json` and `upsmode.log` next to it.

There is also a small [UpsMode.exe](https://github.com/loollolka/UpsPowerSaver/releases/latest/download/UpsMode.exe) (0.4 MB). It needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

The program starts in English. To switch to Russian, press RU at the top of the window.

## Screenshots

| | |
|---|---|
| **Normal mode**<br>[![Normal mode](docs/normal-en.jpg)](docs/normal-en.jpg) | **Power saving is on**<br>[![Power saving is on](docs/active-en.jpg)](docs/active-en.jpg) |
| **Settings of your own**<br>[![Settings of your own](docs/custom-en.jpg)](docs/custom-en.jpg) | **No NVIDIA card, no power sensor, hibernation is off**<br>[![No NVIDIA card](docs/without-en.jpg)](docs/without-en.jpg) |

The monitors, the graphics card and the watts in the pictures are made up.

## What is inside

- **Power use now**: watts of the processor and the graphics card, updated every 2 seconds. While power saving is on, you also see how much it was before.
- **Turn on power saving** does this with the built-in settings:
  - the processor works without turbo and at no more than 70% of its speed;
  - the graphics card gets a power limit of 100 W (NVIDIA only);
  - the main monitor goes down to 60 Hz;
  - the screen turns off after 5 minutes without activity, and after 10 minutes the PC hibernates. Ordinary sleep is off meanwhile: if the battery runs out, a sleeping PC loses everything that was open.
- **Restore everything** brings all of this back. The original settings are written to the disk before the first change, so the button also works after a restart or if the battery ran out. While power saving is on, the program opens when you sign in to Windows, as a reminder.
- **Hibernate** and **Shut down** both ask first.
- **The log** shows every change, and also what did not work and why.
- **Off by default**, can be turned on in the settings: lower brightness, turning off the second monitor, closing or pausing programs and starting them again later.

## Requirements

- **Windows 10 or 11, 64-bit.**
- **Administrator rights only for the power limit of the graphics card.** Windows asks once when you turn power saving on and once when you restore everything. It says "Unknown publisher" because the file has no paid signature. If you decline, the limit stays as it is and everything else still works.
- **Graphics card**: watts and the power limit need an NVIDIA card with its driver. If there are several, the program uses the first one. The limit of many laptop cards cannot be changed. With AMD or Intel graphics you see a dash instead of watts.
- **Processor watts** come from the "Energy Meter" counter of Windows. Not every PC has it, then you see a dash.
- **Hibernation** must be on in Windows. If it is off, the window says so. To turn it on, run this as administrator: `powercfg /hibernate on`
- **Brightness** can be changed only on monitors that take commands over DDC/CI. Laptop screens do not.

The program was made on a desktop PC with Windows 11, an AMD processor and an NVIDIA card. Windows 10, laptops and PCs without NVIDIA were not checked, except on made-up hardware in the tests.

## Good to know

- The watts do not include the monitor, disks and fans, so the real load on the UPS is higher.
- The program only lowers the power limit of the graphics card and never raises it above what it was. If the card does not go down to 100 W, it gets the lowest limit it allows. After a restart of the PC the limit is back to normal by itself.
- Your own power plans are not changed. The program adds a plan named "UPS Mode" and deletes it when everything is restored.
- Closing the window does not turn power saving off. Open the program again and press "Restore everything".
- Only the monitors that the program has turned off itself are turned on again.
- If the program cannot write to its folder, it keeps its files in `%LOCALAPPDATA%\UpsMode`.
- The program does not go online.

## Settings

The Settings button opens `profiles.json` in Notepad. Every field is explained there. The window uses the first profile in the file. You can add more and turn them on from a shortcut or a script with `--apply`.

## Command line

```
UpsMode.exe --status         what the program sees on this PC, changes nothing
UpsMode.exe --plan           what power saving would do, changes nothing
UpsMode.exe --apply write    turn on the profile with the id "write"
UpsMode.exe --restore        restore everything
UpsMode.exe --help           all commands
```

If you use the portable version, write `UpsMode-portable.exe`. The command prompt does not wait for programs with a window. If the next command has to wait, put `start /wait` in front: `start /wait UpsMode.exe --status`.

## Building

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Double-click `build.cmd`. Both versions appear in the `dist` folder.

The tests turn power saving on and restore everything on a made-up PC, nothing on the real one is changed: `dotnet run --project tests`. The pictures for this page are made the same way: `dotnet run --project tests -- --shots <folder>`.

Every visible text is written in place as a pair, `Loc.T("русский", "English")` in C# and `{l:T Ru='…', En='…'}` in XAML, see `Loc.cs`.

The portable version contains .NET, see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). UPS Mode is not affiliated with or endorsed by NVIDIA.
