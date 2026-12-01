# Bundled MinaCalc versions

These are separate native builds of Etterna's real MinaCalc, using the unmodified calculation formulas and the default parameters from each pinned source snapshot.

| UI version | Etterna source commit | Internal calc version |
| --- | --- | --- |
| 0.72.3 (default) | `9a0b9fb94ea0c1f4d24b707bd00fad24d94d22ec` (`v0.72.3`) | 505 |
| 0.73.0 | `8deab331e6c0e9b34eeeda363863193b26c221a4` (0.73 test build source) | 514 |
| 0.75.0 | `989bb7987042ffe659c7894cbd1e8628b770e2ec` (`v0.75.0`) | 527 |

Upstream: https://github.com/etternagame/etterna

0.73.0 was a test release, without an upstream `v0.73.0` tag. Its source snapshot is the commit linked in the official 0.73 test-client announcement:
https://etternaonline.com/news/new-clients-part-4
https://github.com/etternagame/etterna/blob/8deab331e6c0e9b34eeeda363863193b26c221a4/.changelog/Release_0-73-0.md

Each version directory preserves the upstream MIT license and source files. `sources.json` records the pins. `bridge.cpp`, `prelude.h` and the root `build_minacalc.py` adapt these sources for the app.

## Calculation

The adapter currently rates 4K charts. Other key counts still convert, with an explicit warning that MSD naming was skipped. It computes overall MSD at Etterna's default 93% score goal, with `ssr = false`, using the exported note timestamps at the chosen conversion rate. Hold heads count; hold tails do not. Simultaneous note heads are combined into one bitmask row. The rate is already applied by the converter and is not applied twice. The normal Etterna MSD calculation is used, rather than the capped score-specific SSR calculation.

The 0.75.0 option displays the requested chordjack recommendation in the app.

## Build

From the repository root, with Python 3 and a C++20 compiler:

```sh
python build_minacalc.py                         # Linux x64 with g++
python build_minacalc.py --target win-x64 --cxx g++ # Windows/MSYS2 UCRT64
```

The compiler command can also contain target arguments. The bundled Windows x64 DLLs were cross-compiled with Zig 0.13.0:

```sh
python build_minacalc.py --target win-x64 --cxx 'zig c++ -target x86_64-windows-gnu'
```

Outputs go to `native/<target>/`. These prebuilt libraries are copied to the app's `minacalc` directory by the Core project. Release CI rebuilds the Windows DLLs and the installer includes the native libraries and their licenses. They remain alongside the single-file application, so `NativeLibrary.Load` resolves them by an absolute application-relative path. No Etterna installation or network download is needed at runtime.

The build stages copies under `build-tools/minacalc`. In 0.72.3, only Etterna's XML parameter read/write helpers are replaced with no-ops, and its debug-only file existence test is removed. Later versions use upstream's `STANDALONE_CALC` build separation; their corresponding XML-load call is omitted as well. This isolates the calculator from game filesystem services and user parameter overrides. No skill formulas or default parameter constants are changed. The source snapshots themselves remain intact.
