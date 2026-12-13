<p align="center">
  <img src="assets/logo.png" alt="jatotrainer logo" width="128">
</p>

<h1 align="center">jatotrainer</h1>

Rate changer, marathon maker, pack maker and StepMania converter for osu!mania, in one app. Works with osu!stable on Windows.

![jatotrainer](docs/screenshot-rates.png)

## Install

Download `jatotrainer-<version>-Setup.exe` from [releases](https://github.com/flasco10/jatotrainer/releases/latest) and run it. If Windows SmartScreen complains, click More info, then Run anyway (the exe isn't signed).

There's also a portable zip if you don't want to install it.

The app checks for updates on launch and shows an Update button when there's a new version.

osu!lazer isn't supported.

## How it works

jatotrainer reads your osu! Songs folder and lists your mania maps. Pick one from the list, or turn on Follow osu! and it picks whatever you have selected in game.

Whatever you make is saved into your Songs folder and imported into osu! automatically. If osu! is closed, it gets imported the next time you open it.

## Rates

Pick a map, click the rates you want, press Create rates. Each rate is added as a new difficulty to the same beatmap set.

- Change pitch: nightcore style when on, same pitch when off.
- Fixed OD / HP: same OD and HP on every rate.
- Difficulty name: `{diff}` is the original name, `{rate}` is the rate. There are presets.
- Cut audio after the last note: keeps the file small.

The same tab can convert note types, on its own or together with a rate:

- LN → Notes: long notes become normal notes (only the head, head and tail, or a stream along the hold).
- Notes → LN: notes become long notes that last until the next note in the column. Gap sets how early they end.

### Lanes

Moves the chart's columns to other lanes. Orders are read left to right as the new lanes: on 4K, `2143` means lane 1 plays what column 2 had. Column ten is written `10`, so a 10K order needs no spaces (`21436587109`).

- Pick a built-in: Mirror, Swap hands, Flip each hand, Swap pairs, Rotate left/right, Random (with Reroll) or Random per hand. Each one is worked out for the chart's key count; odd key counts keep the middle column.
- Or type your own order, or click two lane squares to swap them. Mistakes are explained as you type.
- Save as stores an order for its key count; saved orders can be renamed or deleted.
- Whole map or a section only. Different random per rate gives each rate its own random order.
- 8K special-style maps keep the scratch column in place unless you untick Keep scratch column.
- The difficulty name gets `[Mirror]` or `[Lanes 2143]`, the preview plays the moved chart, and MSD is calculated on it.

Lanes always start off when the app opens; only your saved orders are kept. Pack and Marathon cards each have their own Lanes button, and Lanes for all sets every card it fits.

### MSD names and base difficulty

Add `{msd}` to the rate changer's difficulty-name format, for example `{diff} ({rate}x) [{msd} MSD]`. Click **Add MSD**, immediately to the left of **Presets**, to insert the placeholder and open the MSD options panel. Adding `{msd}` manually or selecting a preset containing it opens the same panel automatically. The panel stays visible while the placeholder is present; **Remove** removes the MSD placeholder/label and hides the panel. Calculator and base-difficulty options live inside this panel rather than taking extra rows in the audio settings. Choose 0.72.3 (default), 0.73.0 or 0.75.0; the latter shows the chordjack warning. Each 4K rating is calculated from the generated notes after rate and LN transformations.

Enable **Include base difficulty (1.0x)** to update the selected source difficulty's name in place, using its separate preset or custom name format. It preserves the original notes, timing, audio reference, IDs and other settings. With no rates selected, **Update base MSD** changes only that source name. A small metadata history comment allows later updates to replace the previous MSD name, including custom formats, rather than nesting labels. If the source file changes during generation, the base update is refused so that edit is kept.

The Rates selection card and the StepMania converter's Follow osu! card show the current chart's base MSD without the calculator version. MSD always uses a decimal point, including on systems configured to use decimal commas. Calculation runs in the background, with cached results keyed by note data and calculator version. Unsupported key counts show **4K only** instead of a rating. Naming options and the base-name format are saved between sessions.

## Preview

Preview notes plays the map with your osu! skin, at the rate you picked. Space plays and pauses, the arrow keys seek, F3 and F4 change scroll speed.

### Cutting a section

<img src="docs/screenshot-section.png" alt="Section cutter in the preview" width="360" align="right">

To practise one part of a map:

1. Go to where it starts and press Start (or `[`).
2. Go to where it ends and press End (or `]`).
3. Loop section replays just that part.
4. Cut section saves it as its own difficulty, for example `Insane (1:05-1:40)`.

In osu!, hit Skip to jump to it.

<br clear="right">

## Pack

Puts several maps into one beatmap set, each at whatever rate you want.

![Pack tab](docs/screenshot-pack.png)

Double-click maps in the list to add them, set the rates, name the pack and press Build Pack. Compress backgrounds makes it smaller.

## Marathon

Joins several maps into one long map with breaks in between and a collage as the background.

![Marathon tab](docs/screenshot-marathon.png)

Double-click maps to add them (same key count only). Set a rate and a break for each song, or use Break for all. Drag a tile by its title bar to change the order, drag the picture to move it. Name it and press Build Marathon.

- Trim long intros & outros: cuts the silence at the start and end of each song.
- End each song right at its last note: no gap after the last note.
- Size tiles by song length: off means all tiles are the same size.

Same name with a different difficulty name adds another difficulty to the same marathon. If that difficulty already exists, you get an Overwrite button.

## Convert

Converts between osu!mania and StepMania (`.sm`, `.ssc`), one chart or a whole folder. Anything that doesn't convert exactly shows up in the log.

Each direction remembers its own source, scanned charts, checked selections, filter, destination and conversion options. These settings survive restarts and app updates in the existing user settings file.

- **.sm / .ssc → .osz:** select a StepMania pack laid out as `Pack/Song/chart.ssc` (or a Songs folder containing several packs). Each pack exports as one `.osz` plus a collection file by default. Enable **Export each song separately** for one `.osz` per song. **Open in osu!** sends the archive to osu!stable for import into Songs. Repeat exports with the same contents reuse the existing archive.
- **.osu → .ssc:** choose a StepMania pack folder; each beatmap set is exported into its own song folder with its assets. The chart list uses the same loaded osu! library as Rates, Pack and Marathon. The **Follow osu!** card shows the chart selected in osu!stable. Click **ADD** on the card to put that difficulty at the top of the list, already checked.

For **.sm / .ssc → .osz**, **Add MSD to difficulty name** rates 4K charts with a bundled Etterna calculator. Choose **0.72.3** (default), **0.73.0**, or **0.75.0**. The 0.75.0 option shows a warning that it is not recommended for chordjack. Other key counts export without MSD and show a warning.

For the pack collection, import the `.osz` in osu!stable first. Then open [Piotrekol's Collection Manager](https://github.com/Piotrekol/CollectionManager), load your existing osu! collections, and use **File → Open → Collection (.db/.osdb)** to add the exported pack's `.db`. Save the combined collections to osu! with the game closed. **Collection files** opens the folder that contains the sidecar. The collection uses the hashes of the exported difficulties, so import the matching archive and collection file together.

Choose **Prefix**, **Suffix**, or **Custom template** to place the rating. Templates use `{msd}` for the rating to two decimal places and `{diff}` for the original difficulty name. For example, `{diff} [{msd} MSD]` produces `Hard [24.56 MSD]`.

Both converter directions export at 1.0×. OD and HP are available for osu!mania output. Enable **Remove mini LNs** to turn holds shorter than the entered millisecond threshold into taps at their original start times. The setting starts off, with 50 ms prefilled, and is saved separately for each direction.

When exporting to osu!mania, the converter checks whether BPM changes would alter scroll speed. If so, it lists the affected difficulties and asks whether to keep just their first BPM. **Yes** removes later BPMs and inherited scroll changes from those difficulties. Their editor grid and barlines then follow the first BPM. **No** keeps their converted timing and scroll changes. Either choice preserves note and hold timestamps.

For **.osu → .ssc**, the song folder uses `Title [Difficulty]` and the file uses `Title.ssc`. Both prefer the transliterated title and fall back to the original. Unicode titles and difficulty names stay in the chart.

The following saved options are enabled by default. **Correct timing drift** rebuilds a steady grid when repeated points at the same BPM and meter differ from whole beats by at most 1 ms per interval and 15 ms overall. **Auto-sync with audio** checks three sections during export and adjusts the offset by up to 35 ms only when the beats agree. With both options enabled, the converter also checks for a same-BPM reset after the intro. It aligns the two sections only if the audio confirms one steady beat before and after the reset. For less precise drum hits, a second pass checks the median attack in each third of the song. On mixed-tempo charts, drift correction also checks small same-BPM resets against the following section. It preserves genuine fractional timing points. A repaired multi-tempo chart gets an audio offset adjustment only when at least three long sections support a consistent shift. Short or ambiguous charts keep their offset. For multiple same-tempo resets near fractional beats, the converter checks that the same audio pulse repeats across every section before aligning the notes.

If a steady grid cannot be verified, the converter checks the subdivisions after each reset. It can adjust the tempo briefly between note rows to preserve the original note times.

**Export audio** defaults to OGG Vorbis for compact files. Existing OGG files are copied. Choose WAV for uncompressed audio or Original to copy the source directly. The new setting replaces the previous WAV checkbox. Users who disabled WAV keep Original.

Turn off drift correction and audio sync to keep the original timing behavior. Strict sync checks grid rounding separately from these corrections, using the source chart’s whole-millisecond precision for repaired grids.

**Include external attachments within pack** and **Allow gameplay approximations** are enabled by default. This update applies the new defaults once to existing converter profiles; subsequent changes remain saved. The SM Meter control has been removed, and exported StepMania charts use the converter's standard meter value.

If an export fails, a warning panel appears above the export button with the error details and relevant recovery advice. Timing-drift failures recommend disabling **Strict sync**; note collisions and unsupported keysounds receive different advice. **Apply suggested options** changes only the recommended options and leaves the retry to you. Successful exports from a partially failed batch remain available.

**Import…** accepts multiple `.osz` packages in Pack Maker and in osu!mania → StepMania. Imported mania difficulties go to the top of the list and are ready to build or convert.

![StepMania tab](docs/screenshot-stepmania.png)

## Compact mode

A small window with just the rate controls.

<p align="center"><img src="docs/screenshot-compact.png" alt="Compact mode" width="280"></p>

## FAQ

**The map isn't showing up in osu!**
Check that Send to osu! right away is on. If osu! was closed, it's imported when you open it. F5 in song select also works.

**Where do the files go?**
Rates, cuts and LN versions go into the original map's folder. Packs and marathons get their own folder called `Various Artists - <name>`.

**Can I upload these?**
No, they're edits of other people's maps. Keep them for practice.

## Building

C# / .NET 8 with Avalonia. The code is in [`v2/`](v2). Step-by-step instructions for building the installer are in [docs/BUILDING-INSTALLER.md](docs/BUILDING-INSTALLER.md).

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). [MSYS2](https://www.msys2.org/) for building FFmpeg, [Inno Setup 6](https://jrsoftware.org/isdl.php) for the installer.

```sh
# MSYS2 UCRT64 shell, once
pacman -S --needed make diffutils mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-nasm mingw-w64-ucrt-x86_64-pkgconf
./build_ffmpeg.sh
```

```powershell
.\v2\publish-win-x64.ps1                                          # tests + exe in v2\dist\win-x64
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" v2\installer.iss   # installer
```

Run from source with `dotnet run --project v2/src/Jatotrainer.App`, tests with `dotnet test v2/tests/Jatotrainer.Core.Tests`.

Pushing a `v*` tag builds everything on GitHub Actions and publishes a release.

## License

GPL-3.0-or-later, see [LICENSE](LICENSE). Older MIT grants are in [JATOTRAINER-MIT-NOTICE.txt](JATOTRAINER-MIT-NOTICE.txt), third-party licenses in [THIRD_PARTY.md](THIRD_PARTY.md).

StepMania conversion resolves tagged audio and artwork relative to the chart file.
Turn on **Include external attachments within pack** to also use shared files in
its parent pack folder. External attachments are skipped by default. Missing or
unreadable artwork produces a warning. Required audio must resolve successfully.
Filename searches accept a unique match only and exclude symbolic links and
junctions. When artwork tags are empty, a local image with `bg` or `background`
in its name is preferred, followed by the largest image by file size. Artwork is
copied into the package and its event filename is updated automatically.
