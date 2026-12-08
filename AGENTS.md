# onslaught-godot: agent guide

Status: active — Godot 4.8 .NET rebuild and Forward+ remaster lane alongside native Onslaught CE
Last updated: 2026-12-08
Summary: repository-specific rules for working in `onslaught-godot`.

Read any ancestor `AGENTS.md` files above this Git root first. `rebuild/OnslaughtRebuild.Parity` owns the deterministic
C# simulation and `rebuild/OnslaughtRebuild.Host` owns Godot 4.8 .NET Forward+ presentation (with 1-frame `F1` Classic ↔
Remastered toggle). Earlier non-buildable reference projects stay archived in tag
`archive/pre-freeze-reference-projects-20261206` ([docs/archive/EARLIER-REBUILD.md](docs/archive/EARLIER-REBUILD.md)).
Setup, reference env, and gates: [rebuild/README.md](rebuild/README.md).

## Rules

- **Determinism (`Parity`):** Must be deterministic given its inputs (tape, retail data/options, virtual clock)—no wall
  time, locale, environment, thread scheduling, presentation, network, or GPU dependency ([rebuild/DETERMINISM.md](rebuild/DETERMINISM.md)).
  A missing reference, empty selection, or new skip is not a pass. Measured scope: [rebuild/PARITY.md](rebuild/PARITY.md);
  audio: [rebuild/OnslaughtRebuild.Host/AUDIO.md](rebuild/OnslaughtRebuild.Host/AUDIO.md).
- **Evidence:** Cite a capture, byte comparison, focused test, or pinned source line for behaviour claims.
- **No game files in Git or public releases:** Never commit or publish retail executables, data, saves (beyond the one
  tracked fixture), captures, byte dumps, decompiler output, or instruction listings (`python3 tools/check.py safety`).
  Machine-local reference paths belong in ignored `local-data/rebuild-env.sh`. The program sends nothing over the network.
- **Code & licensing:** C# owns `OnslaughtRebuild.Parity` simulation and gameplay logic (Python for tooling); Godot native
  visual/shader resources (`.gdshader`, `.tres`, `.tscn`) are welcome in `OnslaughtRebuild.Host`—never mix GDScript into
  the C# project. Licence is GPL-3.0-only ([LICENSE](LICENSE), [REUSE.toml](REUSE.toml)); Stuart Gillam adaptations are
  recorded in [rebuild/PROVENANCE.md](rebuild/PROVENANCE.md).
- **Builds & runs:** Public builds/tests run via `python tools/public_build.py` ([README.md](README.md#building-and-testing))
  with no game data or private lab required. Automated Host/GPU runs stay offscreen/headless—never open windows on an
  active desktop. In sandboxes with a read-only `/tmp`, give MSBuild a writable `TMPDIR` or pass
  `-m:1 -nodeReuse:false -p:UseSharedCompilation=false`.
- **Verification & commits:** Pass the narrowest gate that falsifies your change (`tools/check.py docs`, affected Parity
  tests → Parity suite → Host build / `tools/check.py host-checks`; public PRs list unavailable reference gates per
  [CONTRIBUTING.md](CONTRIBUTING.md#the-gate)). Commits are public: keep `Co-Authored-By`, omit internal agent/role names.
