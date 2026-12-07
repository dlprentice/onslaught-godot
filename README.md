# onslaught-godot

Status: PAUSED / FROZEN FOR LATER — intentionally paused on Godot 4.8 beta4 (`main`) while native Onslaught CE settles into maintenance mode; not a playable release
Last updated: 2026-12-06 (clean freeze: pruned legacy reference projects to annotated tag `archive/pre-freeze-reference-projects-20261206`, moved historical parity logs to `docs/archive/`, kept live Parity + Host buildable and verified)
Summary: a C# reimplementation of *Battle Engine Aquila* (Lost Toys, 2003) on Godot 4.8 .NET, compared Present by Present with recorded runs of the native port and with selected original-game recordings; how to build, test and contribute.

> **Status: PAUSED / FROZEN FOR LATER**
>
> `onslaught-godot` is intentionally paused while native [Onslaught CE](https://github.com/dlprentice/onslaught-ce) settles into maintenance mode. It will be picked back up later as the modern-engine next generation.
> - **Live code remains buildable and verified:** `rebuild/OnslaughtRebuild.Parity`, `rebuild/OnslaughtRebuild.Parity.Tests`, and `rebuild/OnslaughtRebuild.Host` remain cleanly buildable and testable on Godot 4.8 beta4 .NET and .NET 10.0.402.
> - **Historical reference projects preserved in Git:** the 4 pre-freeze non-buildable reference projects (`Core`, `Client`, `Godot`, `Headless`, plus Core/Client tests, `TestSupport`, and the legacy `.slnx` files) were pruned from `main` and are preserved in annotated tag `archive/pre-freeze-reference-projects-20261206`.
> - **To play the game today**, use [Onslaught CE](https://github.com/dlprentice/onslaught-ce). Questions and ideas across the project go to [Onslaught CE Discussions](https://github.com/dlprentice/onslaught-ce/discussions).

onslaught-godot rebuilds *Battle Engine Aquila* in C# on Godot 4.8 .NET. The goal is startup to exit 1:1 with the
original game, with level 100 playable to completion. It has two parts:

- **The parity core** (`rebuild/OnslaughtRebuild.Parity`): the game's simulation, designed to be deterministic given its inputs (a
  replay tape, the retail data files and a virtual clock), compared at every Present with recorded runs of
  [Onslaught CE](https://github.com/dlprentice/onslaught-ce) (the native port) and selected recorded runs of the original
  game; [PARITY.md](rebuild/PARITY.md) states each comparison's fields and Present bounds.
- **The host** (`rebuild/OnslaughtRebuild.Host`): a Godot project, built in code, that runs the parity core and draws
  the game; its drawing is being compared with the native port's frames part by part (milestone M7, paused).

## Where it stands

[rebuild/PARITY.md](rebuild/PARITY.md) is the record; its dated measurements are in
[docs/archive/PARITY-LOG.md](docs/archive/PARITY-LOG.md). In short:

- A recorded whole game (new career, level 100 won, outro, debriefing, quit) equals the native port on every probe
  field at every Present, and the saved career and options file match the port's byte for byte.
- One separately recorded level-100 win equals one of the original game's two debriefing outcomes on every probe at every
  Present of that run, with the saved careers and the options file byte for byte. On 2,477 of that run's Presents, the
  frames with no player, the original's probes record POS and LIFE as null, which the comparison counts as zero; 2 of
  the 8 original processes that reach the debriefing take that path. That was a private harness run with the
  pristine game in Wine, not a suite test, and it admits a sound-pool seed and a goodie-load completion observed in port
  processes. Two other recorded level-100 loss routes match selected probes and modelled battle-engine fields against
  original processes, within each test's stated Present bounds.
- These comparisons do not establish audio, picture or whole-campaign parity. The required reference gate is still
  incomplete; PARITY.md lists the open cases.

## You need your own copy of the game

The repository contains no game executable or game assets. It carries one [game-generated career fixture](tests_shared/fixtures/README.md)
for regression tests. The parity core and the host read the game's data from your own installation of *Battle Engine
Aquila* for PC; the comparison references (recorded runs) are kept outside the repository and named by environment variables.

## Layout

The rebuild keeps its `rebuild/` folder from the repository it was split from: its tools, tests and documents name
their paths from that root (`rebuild/...`), and several find the repository root by it, so moving it would change
dozens of paths for no gain.

| Path | What |
| --- | --- |
| `rebuild/OnslaughtRebuild.Parity`, `.Parity.Tests` | the parity core and its suite; the public build route builds them and runs a selection of authored tests |
| `rebuild/OnslaughtRebuild.Host` | the Godot host; the public build route builds it |
| `rebuild/tools/` | the rebuild's tools: the retail oracle, the asset materializer, captures |
| `rebuild/README.md`, `PARITY.md`, `PROVENANCE.md`, `DETERMINISM.md` | how to run the Host, what is measured, where code comes from, the determinism contract |
| `docs/archive/` | archived dated parity measurements ([PARITY-LOG.md](docs/archive/PARITY-LOG.md)) and the earlier fixed-point rebuild's contract table ([PARITY-EARLIER-LANE.md](docs/archive/PARITY-EARLIER-LANE.md)) and overview ([EARLIER-REBUILD.md](docs/archive/EARLIER-REBUILD.md)); the 4 earlier reference projects are preserved in tag `archive/pre-freeze-reference-projects-20261206` |
| `references/Onslaught` | Stuart Gillam's GPL Onslaught project ([stuart73/Onslaught](https://github.com/stuart73/Onslaught)), pinned as a submodule through David's public fork [dlprentice/Onslaught](https://github.com/dlprentice/Onslaught) |
| `tools/` | measurement and documentation tools the rebuild uses |
| `tests_shared/fixtures/` | the one tracked career save, a test baseline |

## Building and testing

**On Windows (x64), use WSL2 for these contributor checks.** Follow Microsoft's
[WSL installation guidance](https://learn.microsoft.com/en-us/windows/wsl/install). Enabling WSL, changing Windows
features or installing a distribution requires the machine owner's approval. In a Windows terminal, run
`wsl.exe --list --verbose` and confirm that your Linux distribution shows `VERSION` 2, then open that distribution's
Linux terminal. Keep the checkout under its Linux home directory, such as `~/src/onslaught-godot`, following
[Microsoft's file-storage guidance](https://learn.microsoft.com/en-us/windows/wsl/filesystems#file-storage-and-performance-across-file-systems).
Run the setup, build and authored-test commands below inside that Linux terminal.

The public setup route targets Linux x86_64. Start with Python 3.11 or newer with `venv` and pip; the Python tools suite needs
Pillow and NumPy. The npm shortcuts also need Node 26 and npm 11.19 or later in the 11.x series (`package.json`). The setup
command installs the pinned .NET 10.0.402 SDK and Godot 4.8 beta4 .NET into this checkout's ignored `local-data/`.
Your distribution must provide the native dependencies described in Microsoft's
[Linux installation guidance](https://learn.microsoft.com/en-us/dotnet/core/install/linux#manual-installation).

The repository and its pinned submodule use public HTTPS URLs. A contributor can clone them and work on authored
tests, tools, documentation and source without access to the maintainer's computer, private repositories or lab:

```sh
mkdir -p ~/src
cd ~/src
git clone --recurse-submodules https://github.com/dlprentice/onslaught-godot.git
cd onslaught-godot
python3 -m venv local-data/venv
. local-data/venv/bin/activate
python -m pip install Pillow numpy
python tools/public_build.py setup
python tools/public_build.py build
python tools/public_build.py test
python tools/public_build.py host-checks
npm run test:tools && npm run test:docs && npm run test:safety
```

These produce Linux build and authored-test results, including when run under WSL2. Native Windows builds and
applications require their own native Windows acceptance; a WSL2 result does not establish that acceptance.

Setup downloads only the official public archives pinned by URL, licence and hash in
[`tools/rebuild_toolchain.json`](tools/rebuild_toolchain.json). Build and test restore packages from the installed
Godot bundle and `https://api.nuget.org/v3/index.json`. Their child-process home, .NET, NuGet, XDG and temporary state stays inside this
checkout; they do not use the maintainer's profiles, private scripts or local reference paths. Setup is explicit:
build and test fail if the pinned tools are unavailable instead of installing them automatically.

MSBuild's directory resolver prints `MSB4241` with an empty SDK version label on this build route. The installer
checks the exact pinned engine archive and SDK-package hashes before the runner uses that directory.

The default authored selection covers `CrtRandTests`, `LiveAudioOutputStartupTests` and `Flow.SaveGameTests` with no
game data or recorded references. It is a starter check; choose the affected authored tests for your change:

```sh
python tools/public_build.py test --filter FullyQualifiedName~OnslaughtRebuild.Parity.Tests.CrtRandTests
```

The runner rejects empty selections, skipped selected tests and failures, and prints its local log/report folder.
`npm run build`, `npm run test:authored`, `npm run test:host-checks` and `npm run setup:toolchain` are shortcuts for these Python commands.
The tools suite also has retail-corpus checks that report skips when those corpora are absent.

`npm test` is the separate full Parity project, run through the terminal's `dotnet` command. Setup leaves the
terminal's environment unchanged. When you have configured the [reference inputs](rebuild/README.md#working-lane),
the public local SDK can supply that command from the repository root:

```sh
export DOTNET_ROOT="$PWD/local-data/toolchains/rebuild/dotnet"
export DOTNET_ROOT_X64="$DOTNET_ROOT"
export PATH="$DOTNET_ROOT:$PATH"
dotnet --version                         # the pinned 10.0.402 SDK
npm test
```

This full suite uses your configured reference, MSBuild and NuGet environment; it does not inherit the public
runner's isolated settings. Comparisons whose game or reference inputs are missing report skips. Report those
separately from passing authored tests. Before a simulation or Host change merges, a maintainer
must run the required reference-bearing gate on the proposed commit, as [CONTRIBUTING.md](CONTRIBUTING.md#the-gate)
describes. Missing references, an empty selection and new skips do not satisfy that gate.

Running the Host requires your own game installation. Optional film preparation needs NumPy (installed above for the
tools suite) and FFmpeg with `ffprobe` on `PATH`.
[rebuild/README.md](rebuild/README.md#running-the-host) gives the local SDK/runtime environment, game and film paths,
preparation commands and run modes. Its [working lane](rebuild/README.md#working-lane) lists the maintainer's
reference inputs.

## Licence and credits

The code is free software under the GNU General Public License, version 3 only ([LICENSE](LICENSE),
[REUSE.toml](REUSE.toml)); [rebuild/PROVENANCE.md](rebuild/PROVENANCE.md) records which units adapt Stuart Gillam's
GPL Onslaught project ([stuart73/Onslaught](https://github.com/stuart73/Onslaught)). The original game is by Lost Toys.
*Battle Engine Aquila* is a trademark of its owners; this is an unofficial project, not affiliated with or endorsed by
the game's developer, publisher or rights holders.

## Contributing and security

[CONTRIBUTING.md](CONTRIBUTING.md) says [where each kind of work belongs](CONTRIBUTING.md#where-to-contribute) across the
project's public repositories, what to run in your [first hour](CONTRIBUTING.md#your-first-hour), the gate a change has
to pass and the licence of contributions;
[SECURITY.md](SECURITY.md) says how to report a security problem privately;
[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) says how people are expected to behave and where to report otherwise.
For questions and ideas across the project, use
[Onslaught CE Discussions](https://github.com/dlprentice/onslaught-ce/discussions).

## Related projects

- [Onslaught CE](https://github.com/dlprentice/onslaught-ce): the native port, to play the game.
- [onslaught-decomp](https://github.com/dlprentice/onslaught-decomp): the byte-matching decompilation the parity core is
  ported from.
- [onslaught-preservation](https://github.com/dlprentice/onslaught-preservation): the game's documentation (formats,
  mechanics, levels).
- [Onslaught-Career-Editor](https://github.com/dlprentice/Onslaught-Career-Editor) (the Toolkit): Onslaught Companion,
  the app for saves, settings and lore, and the project's goal and plan.
- [Stuart Gillam’s GPL Onslaught project](https://github.com/stuart73/Onslaught).

## Long-term direction

The shared [project goals](https://github.com/dlprentice/Onslaught-Career-Editor/blob/main/docs/GOAL.md) and [program](https://github.com/dlprentice/Onslaught-Career-Editor/blob/main/docs/PROGRAM.md) cover later HD assets, level and mission creation, modding and multiplayer. These are longer-term aims across the project; they do not establish that those features work in this rebuild.

For this rebuild's measured status and open gaps, see [Parity](rebuild/PARITY.md). The [audio notes](rebuild/OnslaughtRebuild.Host/AUDIO.md) describe the sound evidence and its limits, and [Determinism](rebuild/DETERMINISM.md) describes the simulation contract.
