# Building the jatotrainer installer

How to go from a fresh clone to `jatotrainer-Setup.exe` on Windows. The first time takes about 30 minutes (mostly installing tools and compiling FFmpeg); after that a build takes about 2 minutes.

If you just want to publish a release, you don't need any of this: see [Releasing](#releasing) at the bottom. GitHub builds everything.

## 1. Install the tools (once)

Open PowerShell and run:

```powershell
winget install --id Microsoft.DotNet.SDK.8 -e
winget install --id MSYS2.MSYS2 -e
winget install --id JRSoftware.InnoSetup -e
winget install --id Git.Git -e
```

Close and reopen PowerShell afterwards so the new commands are found.

Then open **MSYS2 UCRT64** from the Start menu (not "MSYS2 MSYS") and install the compiler tools:

```sh
pacman -Syu
pacman -S --needed make diffutils mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-nasm mingw-w64-ucrt-x86_64-pkgconf
```

`pacman -Syu` may close the window halfway through. Reopen MSYS2 UCRT64 and run it again until it says there's nothing to do, then run the second line.

## 2. Get the code

```powershell
git clone https://github.com/flasco10/jatotrainer.git
cd jatotrainer
```

## 3. Build FFmpeg (once)

The app ships a small audio-only FFmpeg (about 3 MB) that's built from the source archives in `vendor/audio`. In the **MSYS2 UCRT64** window, go to the repo and run the script:

```sh
cd "/c/path/to/jatotrainer"
./build_ffmpeg.sh
```

(Use your real path; `C:\Users\you\jatotrainer` becomes `/c/Users/you/jatotrainer`.)

It takes 5–15 minutes. When it's done there's a `build-tools/audio/ffmpeg.exe`. You only redo this if `build_ffmpeg.sh` or `vendor/audio` changes.

## 4. Build the app

Back in PowerShell, in the repo folder:

```powershell
.\v2\publish-win-x64.ps1
```

This runs the tests, then builds the app as a single exe and copies FFmpeg and its licenses next to it. The result is in `v2\dist\win-x64`:

```
Jatotrainer.App.exe   ~57 MB
ffmpeg.exe            ~3 MB
FFMPEG-BUILD.txt
licenses\
```

Check the output for `Bundled ffmpeg.exe from ...\build-tools\audio\ffmpeg.exe`. If it says no FFmpeg was found, step 3 didn't finish.

## 5. Build the installer

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" v2\installer.iss
```

If Inno Setup was installed for all users, the path is `C:\Program Files (x86)\Inno Setup 6\ISCC.exe` instead.

The installer is written to `installer-output\jatotrainer-Setup.exe` (about 51 MB).

## Version numbers

The version is written in three places and they should match:

- `v2/Directory.Build.props`: `<Version>`
- `v2/src/Jatotrainer.App/Jatotrainer.App.csproj`: `<Version>`
- `v2/installer.iss`: `#define AppVersion`

The app compares its own version with the newest GitHub release to decide whether to show the Update button. If the app says 2.0.1 but the release is tagged v2.0.2, users get the update; if they're the same, they don't.

To build a specific version without editing files:

```powershell
.\v2\publish-win-x64.ps1 -Version 2.0.2
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" /DAppVersion=2.0.2 v2\installer.iss
```

## Releasing

Releases are built by GitHub, not on your PC. Once the changes are on `main`:

```powershell
git tag v2.0.2
git push origin v2.0.2
```

The tag starts the **Build and release** workflow (Actions tab, about 6 minutes). It builds FFmpeg, runs the tests, builds the exe with the tag's version and publishes a release with the installer, a portable zip and the source zip. Installed copies of the app then show the Update button.

Edit the release afterwards to write the release notes.

## Testing the installer

Be careful running the installer on your own PC: it installs over your real jatotrainer (same app ID and folder). That's fine if you want to update, but to try an installer without touching your install, build one with a different app ID:

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" "/DAppIdGuid={E3A1B2C4-0000-4000-8000-0000A7070001}" /Otest-output /FTestSetup v2\installer.iss
```

and install it into another folder (`TestSetup.exe /DIR=C:\temp\jato-test`). It still creates a Start menu shortcut named jatotrainer, so check that your real shortcut still points to the right place afterwards.

## Problems

**`publish-win-x64.ps1` fails with "file is being used by another process".**
The app is still open. Close jatotrainer (check Task Manager for `Jatotrainer.App.exe`) and run it again.

**`build_ffmpeg.sh` says `sha256sum ... FAILED`.**
The files got Windows line endings (usually from editing or an old clone). Delete `vendor/audio/SHA256SUMS` and `build_ffmpeg.sh`, then get them back from git with `git checkout -- vendor/audio/SHA256SUMS build_ffmpeg.sh`.

**`build_ffmpeg.sh` says a tool is missing, or `gcc -dumpmachine` is wrong.**
You're in the wrong shell. Use **MSYS2 UCRT64**, not MSYS or MINGW64, and install the packages from step 1.

**Tests fail.**
Run them on their own to see the error:

```powershell
dotnet test v2/tests/Jatotrainer.Core.Tests
dotnet test v2/tests/Jatotrainer.App.Tests
```

One UI test (`CardTakesListSpaceAndCollapsesAfterDirectionChanges`) occasionally fails on timing; if it passes when you run it again, it's that. To build without the tests: `.\v2\publish-win-x64.ps1 -SkipTests`.

**Windows SmartScreen blocks the installer.**
Expected, the exe isn't code-signed. More info → Run anyway.
