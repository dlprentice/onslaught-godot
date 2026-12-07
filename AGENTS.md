# onslaught-godot: agent guide

Status: PAUSED / FROZEN FOR LATER — intentionally paused while native Onslaught CE settles into maintenance mode
Last updated: 2026-12-06 (clean freeze: pruned legacy reference projects to tag `archive/pre-freeze-reference-projects-20261206`, moved historical logs to `docs/archive/`, kept live Parity + Host buildable and verified)
Summary: the rules for working in this repository, for people and automated agents alike.

> **Status: PAUSED / FROZEN FOR LATER**
>
> `onslaught-godot` is intentionally paused while native [Onslaught CE](https://github.com/dlprentice/onslaught-ce) settles into maintenance mode, and will be picked back up later as the modern-engine next generation. Live `rebuild/OnslaughtRebuild.Parity`, `rebuild/OnslaughtRebuild.Parity.Tests`, and `rebuild/OnslaughtRebuild.Host` remain buildable and verified. The 4 earlier non-buildable reference projects (`Core`, `Client`, `Godot`, `Headless`, plus Core/Client tests, `TestSupport`, and legacy `.slnx` files) are preserved in annotated tag `archive/pre-freeze-reference-projects-20261206`.

- **What this is:** the C# Godot rebuild of *Battle Engine Aquila*. `rebuild/OnslaughtRebuild.Parity` is the simulation
  owner and `rebuild/OnslaughtRebuild.Host` the presentation owner; the earlier fixed-point rebuild overview is archived in
  [docs/archive/EARLIER-REBUILD.md](docs/archive/EARLIER-REBUILD.md) and its source projects are preserved in tag
  `archive/pre-freeze-reference-projects-20261206`. Setup, the reference environment and the gates are in
  [rebuild/README.md](rebuild/README.md).
- **Determinism:** the parity core must be deterministic given its inputs (the tape, the retail data and options files it
  reads as the game does, and the virtual clock). It must not read wall time, locale, environment or thread scheduling,
  and must have no presentation, process, network or GPU dependency ([rebuild/DETERMINISM.md](rebuild/DETERMINISM.md)).
  Tests compare it with recorded references Present by Present; a missing reference, an empty selection or a new
  skip is not a pass. The contract is the intended behavior; passing tests establish only the exercised inputs and environments. For measured scope and open differences see [Parity](rebuild/PARITY.md) (dated measurements in its [log](docs/archive/PARITY-LOG.md)); for audio evidence see [Audio](rebuild/OnslaughtRebuild.Host/AUDIO.md).
- **Evidence:** every behaviour claim cites a capture, a byte comparison, a focused test, or a pinned source file and
  line. Static evidence establishes identities and structures; only controlled runtime evidence establishes values.
- **No game files, ever:** never commit the game's executables, data, saves (beyond the one tracked fixture),
  captures, byte dumps, decompiler output or instruction listings. `npm run test:safety` checks the boundary.
- **Code:** C# only, built in code: no `.gd` files, no editor-authored scenes or resources, shader source in C#
  strings. Tooling is Python.
- **Licence:** GPL-3.0-only ([LICENSE](LICENSE), [REUSE.toml](REUSE.toml)); units adapting Stuart Gillam's source are
  recorded in [rebuild/PROVENANCE.md](rebuild/PROVENANCE.md).
- **Machine-specific paths** (reference folders, clones) live in an ignored `local-data/rebuild-env.sh`, never in a
  tracked file. The program sends nothing over the network.
- **Public builds and authored tests:** `python tools/public_build.py setup` installs the pinned public tools inside
  this checkout; `build`, `test` and `host-checks` use them with local .NET/NuGet state. They require no game data, private lab,
  machine wrapper or reference environment script. Setup and restore contacts are documented in the
  [README](README.md#building-and-testing); the application itself still sends nothing.
  The runner targets Linux x86_64; Windows contributors use that README's WSL2 route. Enabling or installing WSL
  requires the approval of the machine's owner, which on a contributor's own computer is the contributor. WSL2 checks are Linux evidence; native Windows acceptance stays separate.
- The live `rebuild/` is developed in this repository. Onslaught-Career-Editor's `rebuild/` was replaced with a pointer page on 2026-11-11 (the former frozen reference copy is archived at tag `archive/20261111-rebuild-frozen-copy` in that repository). Build and test here.
- **Windowed runs on the maintainer's machine:** runs that open a window (Host runs and captures, and the `capture` and `run` commands of the earlier launcher, `rebuild/tools/first_flight.py`) never
  open on a visible desktop: they go through an offscreen wrapper that renders on a hidden output, or through the engine's
  headless mode. The wrapper, its flags, the engine build and the capture folders are the machine's own and are set in the
  ignored `local-data/rebuild-env.sh`; for example
  `cd rebuild/OnslaughtRebuild.Host && HOST_PRESENT=150 HOST_CAPTURE=<capture file> <offscreen wrapper> --path .
  --qa local-data/qa/run --pass HOST_ --timeout 600 --done-marker '^HOST_CAPTURED' --done-grace 20 -- --audio-driver Dummy`.
  The earlier launcher's retail inputs come from an ignored lab folder named by `BEA_LOCAL_LAB`; worktrees reuse it,
  never a copy.
  Contributors elsewhere use their own headless or offscreen setup for automated runtime checks; a manual preview
  can use their own display. Public builds and authored tests need none of these desktop wrappers.
- **Sandboxed builds:** MSBuild's worker nodes open named pipes in the temporary folder. In a sandbox whose `/tmp` is
  read-only every worker aborts (SIGABRT, one core dump each). Give a sandboxed build a writable private `/tmp` (or
  `TMPDIR`), or build with `-m:1 -nodeReuse:false -p:UseSharedCompilation=false`.
- **Done means:** the smallest gate that could falsify the change passed (docs: `npm run test:docs`; tools: the
  affected `_tests.py`; rebuild code: the affected Parity tests, then the Parity suite, the Host build and `npm run test:host-checks` for Host changes).
  For a public contribution, run the available authored/build checks and list unavailable reference gates in the
  pull request as [CONTRIBUTING.md](CONTRIBUTING.md#the-gate) describes. Preparing that pull request does not require
  private access; maintainers complete the required reference gates on its proposed commit before merge.
- **Commit messages:** Commits here are public: keep the Co-Authored-By line, add no Claude-Session line, and describe the change itself, not which agent or role made it.

## Cross-project progress

The Toolkit's [definition of progress](https://github.com/dlprentice/Onslaught-Career-Editor/blob/main/GOAL.md#how-progress-is-measured) and [dated cross-project chart](https://github.com/dlprentice/Onslaught-Career-Editor/blob/main/PROGRAM.md#cross-project-progress-and-priorities) provide shared context, subject to the maintainer's current direction. This repository's [parity record](rebuild/PARITY.md) owns the Godot rebuild's measured evidence and limitations.
