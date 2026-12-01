The combined Jatotrainer build is distributed under GNU GPLv3 or later; see
LICENSE. Earlier MIT grants are preserved in JATOTRAINER-MIT-NOTICE.txt.

The osu!stable reader (Follow osu!) uses Piotrekol's ProcessMemoryDataFinder
and OsuMemoryDataProvider, GPL-3.0-or-later. Unmodified library source and its
original license are in vendor/piotrekol. The adapter is
v2/src/Jatotrainer.Core/Osu/OsuMemoryService.cs.
Upstream: https://github.com/Piotrekol/ProcessMemoryDataFinder
Pinned commit: 37f67c010dc51ecab8e550ab6325d6899272bc2c

.NET libraries (NuGet), all bundled into the single exe:
- Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent 11.2.5 (MIT):
  https://github.com/AvaloniaUI/Avalonia
- Avalonia.Fonts.Inter 11.2.5 (MIT; the Inter font is SIL OFL 1.1)
- CommunityToolkit.Mvvm 8.4.0 (MIT): https://github.com/CommunityToolkit/dotnet
- NAudio 2.2.1 (MIT): https://github.com/naudio/NAudio
- SkiaSharp 2.88.9 (MIT), the image engine Avalonia already uses:
  https://github.com/mono/SkiaSharp

The Poppins font in assets is SIL OFL 1.1 (assets/OFL.txt).
assets/licenses keeps the license texts of the Python libraries that v1
releases bundled (simfile, msdparser, fs, appdirs, six, setuptools).

StepMania conversion is a C# port of v1's behaviour, which was checked against
simfile's timing/note-data engine and StepMania's source:
https://github.com/garcia/simfile
https://github.com/stepmania/stepmania/blob/master/src/TimingData.cpp
https://github.com/stepmania/stepmania/blob/master/src/NotesLoaderSSC.cpp
https://github.com/stepmania/stepmania/blob/master/src/NoteDataUtil.cpp
Reference revision: 825467bcd81c812b33ad684dc04dd151b2d5dec3
osu! chart syntax reference:
https://osu.ppy.sh/wiki/en/Client/File_formats/osu_(file_format)

The bundled FFmpeg 7.1.5 executable is compiled with --enable-gpl and
--enable-version3, as a GPLv3-or-later build, with only the audio parts
jatotrainer uses. It includes the LAME 3.100 MP3 encoder (LGPL). Exact source
archives and checksums are in vendor/audio. build_ffmpeg.sh contains the build
configuration; the installer ships the build configuration report
(FFMPEG-BUILD.txt) and the upstream license texts (licenses/).
https://ffmpeg.org/releases/ffmpeg-7.1.5.tar.xz
https://downloads.sourceforge.net/project/lame/lame/3.100/lame-3.100.tar.gz

The StepMania-to-osu! converter bundles Etterna MinaCalc (MIT), built as three
independent native libraries. Source snapshots, original licenses, provenance
and the standalone build recipe are in vendor/minacalc. See its README.md for
the exact 0.72.3, 0.73.0 test-build and 0.75.0 commits. Upstream:
https://github.com/etternagame/etterna
