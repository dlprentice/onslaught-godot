#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""The rebuild gate's report readers."""

from __future__ import annotations

import contextlib
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import rebuild_gate  # noqa: E402


class RebuildGateReaderTests(unittest.TestCase):
    def test_reads_the_last_dotnet_summary(self) -> None:
        log = ("Passed!  - Failed:     0, Passed:    10, Skipped:     0, Total:    10, Duration: 1 s - A.dll\n"
               "Failed!  - Failed:     3, Passed:  1482, Skipped:     2, Total:  1487, Duration: 1 m - B.dll\n")
        self.assertEqual({"failed": 3, "passed": 1482, "skipped": 2, "total": 1487}, rebuild_gate.dotnet_counts(log))
        self.assertIsNone(rebuild_gate.dotnet_counts("no summary"))

    def test_reads_the_replayer_report_after_npm_noise(self) -> None:
        output = ('> npm run\n{\n  "ticks": 2148,\n  "repeats": 2,\n  "traceHash": "aa",\n'
                  '  "finalStateHash": "bb",\n  "traceHashVerified": true,\n  "finalStateHashVerified": true,\n'
                  '  "hull": 20000,\n  "comparison": {"x": 1}\n}\n')
        self.assertEqual({"ticks": 2148, "repeats": 2, "traceHash": "aa", "finalStateHash": "bb",
                          "traceHashVerified": True, "finalStateHashVerified": True, "hull": 20000},
                         rebuild_gate.replay_hashes(output))

    def test_selects_known_steps_and_rejects_empty_unknown_or_unproducible_only(self) -> None:
        self.assertEqual(rebuild_gate.STEPS, rebuild_gate.select_steps(None))
        self.assertEqual(("build", "parity"), rebuild_gate.select_steps("parity, build"))
        self.assertEqual(("core", "replay"), rebuild_gate.select_steps("core,replay"))
        self.assertEqual(("smoke", "replay"), rebuild_gate.select_steps("smoke,replay"))
        for bad in ("", " , ", "typo", "build,typo", "replay", "build,replay"):
            with self.subTest(only=bad), self.assertRaises(ValueError):
                rebuild_gate.select_steps(bad)

    def test_only_replay_exits_nonzero_without_creating_run_dir(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            stderr = io.StringIO()
            with mock.patch.object(rebuild_gate, "ROOT", root), contextlib.redirect_stderr(stderr):
                with self.assertRaises(SystemExit) as exited:
                    rebuild_gate.main(["--only", "replay"])
            self.assertEqual(2, exited.exception.code)
            self.assertFalse((root / "local-data").exists())

    def test_replay_fails_when_selected_producer_does_not_write_tape(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)

            def fake_run(command, **kwargs):
                return mock.Mock(
                    returncode=0,
                    stdout="Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: 1 s - Core.dll\n",
                    stderr="",
                )

            stdout, stderr = io.StringIO(), io.StringIO()
            with mock.patch.object(rebuild_gate, "ROOT", root), \
                 mock.patch.object(rebuild_gate.subprocess, "run", side_effect=fake_run), \
                 contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                code = rebuild_gate.main(["--only", "core,replay"])
            self.assertEqual(1, code)
            self.assertIn("expected tape was not written", stderr.getvalue())

    def test_replay_succeeds_when_selected_producer_writes_tape(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)

            def fake_run(command, **kwargs):
                if command[:3] == ["npm", "run", "ref:core-tests"]:
                    Path(kwargs["env"]["ONSLAUGHT_WON_TAPE_PATH"]).write_text("{}", encoding="utf-8")
                    return mock.Mock(
                        returncode=0,
                        stdout="Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: 1 s - Core.dll\n",
                        stderr="",
                    )
                if command[:3] == ["npm", "run", "ref:headless"]:
                    report = {
                        "ticks": 10, "repeats": 2, "traceHash": "aa", "finalStateHash": "bb",
                        "traceHashVerified": True, "finalStateHashVerified": True, "hull": 20000,
                    }
                    return mock.Mock(returncode=0, stdout=json.dumps(report) + "\n", stderr="")
                raise AssertionError(command)

            stdout, stderr = io.StringIO(), io.StringIO()
            with mock.patch.object(rebuild_gate, "ROOT", root), \
                 mock.patch.object(rebuild_gate.subprocess, "run", side_effect=fake_run), \
                 contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                code = rebuild_gate.main(["--only", "core,replay"])
            self.assertEqual(0, code, stderr.getvalue())
            self.assertIn("won-replay", stdout.getvalue())


if __name__ == "__main__":
    unittest.main()
