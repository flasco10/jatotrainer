# jatotrainer

A Windows practice tool for **osu!mania** (osu!stable). Make rates of a chart in one click, turn LNs into notes or notes into LNs, cut out the hard part of a map, build practice packs and marathons, and convert charts to and from StepMania. New maps go straight into osu!, no F5.

![jatotrainer: chart library, rate options and the note preview](docs/screenshot-rates.png)

## Features

- **Rates:** make several rates of a chart at once (0.8×–2×, or any rate you type). BPM, timing, preview point, Kiai and bookmarks are scaled. Choose pitch change (nightcore/DT style) or keep the pitch, fix OD/HP, and name difficulties your way with `{diff} x{rate}` style templates. Rate audio stops 3 s after the last note, so sets stay small enough for Bancho.
- **LN conversion:** turn LNs into notes, or notes into LNs (full LN or inverse LN), with density and gap options, alone or together with a rate.
- **Note preview:** see and hear the chart before making it, at any rate, with your own osu! skin. Compare the original with your rate and LN settings.
- **Section cutter:** set **Start** / **End** in the preview (or press `[` and `]` while it plays), **Loop section** to practise it, then **Cut section** to save just that part as its own difficulty.
- **Pack maker:** put several charts (each with its own rate) into one practice pack.
- **Marathon maker:** join charts into one continuous map with breaks between songs and a collage background. Drag tiles to reorder, trim long intros and outros, end each song at its last note, and add more difficulties to the same marathon set.
- **StepMania (beta):** convert charts or whole packs between osu!mania and StepMania (`.sm` / `.ssc`), with timing checks and a log of anything unsupported.
- **Follow osu!:** the app follows the chart you have selected in osu!stable (no tosu needed).
- **Straight into osu!:** finished sets import into a running osu! instantly. If osu! is closed, they import the next time it starts. No F5 rescan either way.
- **Compact mode:** a small window for quick rates.
- **Updates itself:** when a new version is out, an **Update** button appears in the header.

## Install

1. Download `jatotrainer-<version>-Setup.exe` from the [latest release](https://github.com/flasco10/jatotrainer/releases/latest).
2. Run it. It installs per user, with no admin rights needed.
3. The exe isn't code-signed, so Windows SmartScreen may warn: choose **More info → Run anyway**.

A portable zip is on the same page: unzip it and run `jatotrainer\jatotrainer.exe`. A portable copy can't update itself; it points you to the download page instead.

**Coming from v1?** Your v1 app will offer the update by itself, or you can just run the new installer. It replaces v1 in the same folder, removes v1's old Python files and keeps your settings.

Needs Windows 10/11 x64 and osu!stable. osu!lazer stores maps differently and isn't supported.

## Quick start

1. Open jatotrainer. It finds your osu! `Songs` folder (or click **Browse…**).
2. Pick a chart in the library, or turn on **Follow osu!** and select it in osu!.
3. **Rates:** click the rates you want, then **Create rates**.
4. Click **Preview notes** to check the result before or after making it.

The other tabs (**Pack**, **Marathon**, **StepMania**) work the same way: add charts from the library, adjust, build.

## Build from source

The app is C# / .NET 8 with Avalonia, in [`v2/`](v2).

**Needs:** the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0); for the bundled FFmpeg, [MSYS2](https://www.msys2.org/); for the installer, [Inno Setup 6](https://jrsoftware.org/isdl.php).

1. **FFmpeg** (once, about 10 minutes). In the MSYS2 **UCRT64** shell:
   ```sh
   pacman -S --needed make diffutils mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-nasm mingw-w64-ucrt-x86_64-pkgconf
   ./build_ffmpeg.sh
   ```
   This builds a 3 MB audio-only FFmpeg from the source archives in `vendor/audio` into `build-tools/audio`.
2. **App:** run the tests and publish the single-file exe to `v2/dist/win-x64`:
   ```powershell
   .\v2\publish-win-x64.ps1
   ```
3. **Installer** (optional): writes `installer-output\jatotrainer-Setup.exe`.
   ```powershell
   & "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" v2\installer.iss
   ```

For development, `dotnet run --project v2/src/Jatotrainer.App` starts the app, and `dotnet test v2/tests/Jatotrainer.Core.Tests` runs the tests.

**Releases:** pushing a tag like `v2.0.1` runs [the release workflow](.github/workflows/release.yml). It builds FFmpeg, runs the tests, publishes the exe with that version, and attaches the installer, a portable zip and the GPL source zip to a GitHub Release. Installed copies then offer the update.

## Project layout

| Path | What it is |
|---|---|
| `v2/src/Jatotrainer.Core` | Everything that does the work: reading osu! files and osu!.db, rates, LN conversion, packs, marathons, StepMania, FFmpeg, updates. No UI. |
| `v2/src/Jatotrainer.App` | The Avalonia app: windows (`Views`), screen logic (`ViewModels`), custom-drawn controls such as the note preview. |
| `v2/tests` | Unit tests for the core. |
| `vendor/` | Source archives for FFmpeg/LAME, and Piotrekol's osu! memory reader (GPL). |
| `assets/` | Icon, logo, fonts and third-party license texts. |

## License

GNU GPL v3 or later; see [LICENSE](LICENSE). Earlier MIT grants are kept in [JATOTRAINER-MIT-NOTICE.txt](JATOTRAINER-MIT-NOTICE.txt). Third-party parts and their licenses are listed in [THIRD_PARTY.md](THIRD_PARTY.md).
