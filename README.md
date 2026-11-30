<p align="center">
  <img src="assets/logo.png" alt="jatotrainer logo" width="128">
</p>

<h1 align="center">jatotrainer</h1>

**The all-in-one osu!mania practice tool: rate changer, marathon maker, pack maker and chart converter in one app.** (osu!stable, Windows)

Instead of a different tool, script or editor for each job, jatotrainer does them all from one window, on the maps already in your osu! Songs folder, and sends the result straight into osu!. No copying files around, no F5.

| Tool | What it does |
|---|---|
| **Rate changer** | Makes faster or slower versions of a map (1.1×, 1.2×, 0.9×…), several at once. Can also turn long notes into normal notes or the other way round, and cut out just the hard section to drill. |
| **Marathon maker** | Joins several songs into one long, continuous map with breaks between them and a collage background. |
| **Pack maker** | Puts many maps (each at its own rate) into one set, for a practice list or to share. |
| **Converter** | Converts charts between osu!mania and StepMania (`.sm` / `.ssc`). |

Every tool has a **live note preview**, so you can see and hear the result, with your own osu! skin, before making it.

![jatotrainer: chart library on the left, rate options in the middle, note preview on the right](docs/screenshot-rates.png)

## Download

1. Go to the [latest release](https://github.com/flasco10/jatotrainer/releases/latest) and download **`jatotrainer-<version>-Setup.exe`**.
2. Run it. No admin rights needed; it installs just for your Windows user.
3. Windows may show **"Windows protected your PC"**, because the app isn't code-signed. Click **More info → Run anyway**.

Needs Windows 10/11 (64-bit) and **osu!stable**. osu!lazer isn't supported (it stores maps differently).

The app updates itself: when a new version is out, an **Update** button appears at the top.

## The basics

When you open jatotrainer it finds your osu! `Songs` folder by itself and lists your osu!mania maps on the left. If it can't find the folder, click **Browse…** and pick it.

Pick a map in two ways:
- click it in the list (search box and key filter at the top), or
- switch on **Follow osu!** (top right), and jatotrainer jumps to whatever map you select in osu!.

Everything you make lands in your osu! Songs folder and is sent to osu! straight away:
- **osu! open:** the map appears right away.
- **osu! closed:** it's imported the next time you start osu!.

The four tabs at the top (**Rates**, **Pack**, **Marathon**, **StepMania**) are the four tools.

## Rates: the same map, faster or slower

A *rate* is a map played at a different speed: **1.2×** is 20% faster, **0.9×** is 10% slower. Practising at higher rates makes the normal speed feel easier.

1. Pick a map.
2. Click the rates you want (e.g. `1.1x`, `1.2x`, `1.3x`), or drag the slider and press **+ Add** for any rate.
3. Click **Create rates**.

Each rate becomes a new difficulty in the same song, named like `Insane x1.2`.

**Options:**
- **Change pitch:** on = the song sounds higher when faster (like DT/nightcore); off = same pitch, just faster.
- **Fixed OD / HP:** use the same judgement and health drain on every rate.
- **Difficulty name:** how new difficulties are named. `{diff}` is the original name and `{rate}` is the speed; **Presets** has ready-made ones.
- **Cut audio after the last note:** keeps files small enough for Bancho/multiplayer.

**LN conversion** (in the same tab) changes the note types:
- **LN → Notes:** long notes become normal notes: just the start (**Head only**), the start and end (**Head + Tail**), or a stream of notes along the hold (**1/1 … 1/6 beat**). Good for practising a map's rhythm without holds.
- **Notes → LN:** normal notes become long notes that hold until just before the next note in that column (full LN); **Gap** sets how early they let go.

You can use LN conversion on its own, or together with a rate.

## Preview: check before you make it

Click **Preview notes** to see the map scroll by with its music, at the rate you picked, using your own osu! skin.

- **Play / Restart / the slider** move through the song. Keys: `Space` play/pause, `←` `→` jump, `F3` `F4` scroll speed.
- **Showing: your rate + LN** switches between your changed version and the original.
- **Skin & speed** sets the skin, scroll speed and background dim.

### Practise just the hard part (section cutter)

<img src="docs/screenshot-section.png" alt="The preview with a section from 0:53.8 to 1:14.0 marked, Loop section on" width="360" align="right">


Under the preview:
1. Play or drag to where the hard part starts and click **Start** (or press `[`).
2. Go to where it ends and click **End** (or press `]`).
3. **Loop section** replays only that part in the preview.
4. **Cut section** saves just that part as its own difficulty, e.g. `Insane (1:05-1:40)`.

In osu!, press **Skip** to jump straight to the section. You can also make rates of the cut section, like any other map.

<br clear="right">

## Pack: several maps in one download

A *pack* is a single set that holds many maps, handy for a practice list or for sharing.

![Pack tab: four maps queued, each with its own rates](docs/screenshot-pack.png)


1. Double-click maps on the left (or select them and click **+ Add selected**).
2. Give each map its own rate if you want.
3. Name the pack and click **Build Pack**.

**Compress backgrounds** makes the pack smaller.

## Marathon: songs back to back in one map

A *marathon* joins several maps into one long map: one song after another, with no menu in between. Good for stamina and warm-ups.

![Marathon tab: four songs with breaks, and the collage background above them](docs/screenshot-marathon.png)


1. Double-click maps on the left to add them (they need the same key count).
2. Set each song's **Rate** and **Break** (seconds of rest after it). **Break for all + Set all** fills every break at once.
3. Arrange the background collage: drag a tile's **title bar** to reorder songs, drag the **picture** to move it.
4. Type a **Marathon name** and click **Build Marathon**.

**Options:**
- **Trim long intros & outros:** cuts long silent starts and endings.
- **End each song right at its last note:** no waiting after the last note.
- **Size tiles by song length:** longer songs get wider background tiles (off = all tiles the same size).

To add another version of a marathon (a different song order, say), keep the same marathon name and change the **Difficulty name**. Both appear in the same set in osu!. Rebuilding a name and difficulty that already exist shows a red **Overwrite** button to replace it.

## StepMania (beta)

Converts charts between osu!mania and StepMania (`.sm` / `.ssc`), one chart or a whole pack folder at a time. Anything that can't be converted exactly is listed in the log.

![StepMania tab: osu!mania charts selected for export to .ssc](docs/screenshot-stepmania.png)


## Compact mode

**Compact** (top right) shrinks jatotrainer into a small window that just makes rates, for keeping it open next to osu!.

<p align="center"><img src="docs/screenshot-compact.png" alt="Compact mode window" width="280"></p>


## Common questions

**The new map doesn't show up in osu!.** Make sure **Send to osu! right away** is ticked (Rates tab). If osu! was closed, the map is imported when osu! starts. As a last resort, press `F5` in osu!'s song select.

**Where are the files?** In your osu! `Songs` folder: rates, cuts and LN versions go in the same folder as the original song; packs and marathons get a new folder named `Various Artists - <name>`.

**Can I upload these maps?** They're practice copies of other people's maps. Keep them for yourself; don't submit them as your own.

**Windows says the app is unsafe.** It isn't code-signed (that costs money). The source code is all here, and every release is built automatically by GitHub from it.

## For developers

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

`dotnet run --project v2/src/Jatotrainer.App` starts the app; `dotnet test v2/tests/Jatotrainer.Core.Tests` runs the tests.

**Releases:** pushing a tag like `v2.0.1` runs [the release workflow](.github/workflows/release.yml). It builds FFmpeg, runs the tests, builds the exe with that version, and publishes the installer, a portable zip and the GPL source zip as a GitHub Release. Installed copies then offer the update.

| Path | What it is |
|---|---|
| `v2/src/Jatotrainer.Core` | The engine: osu! files and osu!.db, rates, LN conversion, packs, marathons, StepMania, FFmpeg, updates. No UI. |
| `v2/src/Jatotrainer.App` | The Avalonia app: windows (`Views`), screen logic (`ViewModels`), custom-drawn controls such as the note preview. |
| `v2/tests` | Unit tests for the engine. |
| `vendor/` | Source archives for FFmpeg/LAME, and Piotrekol's osu! memory reader (GPL). |
| `assets/` | Icon, logo, fonts and third-party license texts. |

## License

GNU GPL v3 or later; see [LICENSE](LICENSE). Earlier MIT grants are kept in [JATOTRAINER-MIT-NOTICE.txt](JATOTRAINER-MIT-NOTICE.txt). Third-party parts and their licenses are in [THIRD_PARTY.md](THIRD_PARTY.md).
