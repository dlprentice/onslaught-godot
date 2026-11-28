#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""Public runner regressions with authored reports and fake tool bundles only."""
from __future__ import annotations

import contextlib
import io
import subprocess
import tempfile
from pathlib import Path
import unittest
from unittest import mock
import xml.etree.ElementTree as ET
import zipfile

import public_build as runner


class PublicEnvironmentTests(unittest.TestCase):
    def test_machine_feeds_profiles_and_retail_inputs_do_not_reach_authored_checks(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            inherited = {
                "PATH": "/usr/bin", "HOME": "/unchanged-user-home", "LANG": "C.UTF-8",
                "DOTNET_ROOT": "/unrelated-dotnet", "MSBuildSDKsPath": "/unrelated-sdk",
                "NuGetPackageSourceCredentials_Private": "not-for-the-child",
                "NUGET_PLUGIN_PATHS": "/unrelated-plugin", "HOST_LIVE": "flow", "DISPLAY": ":42",
                "ONSLAUGHT_GAME_DIR": "/unrelated-install", "ONSLAUGHT_PORT_REFS": "/unrelated-recordings",
            }
            env = runner.child_environment(root, root / "run", root / "dotnet/dotnet", root / "sdks", inherited)
            self.assertEqual(str(root / "run/home"), env["HOME"])
            self.assertTrue(Path(env["HOME"]).is_dir())
            self.assertEqual("/unchanged-user-home", inherited["HOME"])
            self.assertNotIn("NuGetPackageSourceCredentials_Private", env)
            self.assertNotIn("NUGET_PLUGIN_PATHS", env)
            self.assertNotIn("HOST_LIVE", env)
            self.assertNotIn("DISPLAY", env)
            self.assertEqual(str(root / "dotnet"), env["DOTNET_ROOT"])
            self.assertEqual(str(root / "dotnet") + "/", env["NetCoreRoot"])
            self.assertEqual("1", env["MSBUILDDISABLENUGETSDKRESOLVER"])
            self.assertEqual("false", env["DOTNET_GENERATE_ASPNET_CERTIFICATE"])
            for name in runner.REFERENCE_VARIABLES:
                self.assertEqual(str(root / "run/unavailable-reference-inputs"), env[name])
                self.assertFalse(Path(env[name]).exists())
            for name in ("DOTNET_CLI_HOME", "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "TMPDIR"):
                self.assertTrue(Path(env[name]).is_relative_to(root))

    def test_restore_config_has_only_public_and_supplied_bundle_sources(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            path = root / "NuGet.Config"
            runner.write_nuget_config(path, root / "Godot & tools/godot")
            config = ET.parse(path)
            sources = config.findall("./packageSources/add")
            self.assertIsNotNone(config.find("./packageSources/clear"))
            self.assertEqual([
                str(root / "Godot & tools/GodotSharp/Tools/nupkgs"),
                "https://api.nuget.org/v3/index.json",
            ], [source.get("value") for source in sources])
            self.assertIsNotNone(config.find("./fallbackPackageFolders/clear"))


class SdkBundleTests(unittest.TestCase):
    def make_bundle(self, root: Path, entry: str = "Sdk/Sdk.props"):
        dotnet = root / "dotnet/dotnet"
        (dotnet.parent / "sdk/10.0.402/Sdks/Microsoft.NET.Sdk/Sdk").mkdir(parents=True)
        (dotnet.parent / "sdk/10.0.402/Microsoft.NETCoreSdk.BundledVersions.props").write_text("version metadata")
        engine = root / "godot/godot"
        packages = engine.parent / "GodotSharp/Tools/nupkgs"
        packages.mkdir(parents=True)
        with zipfile.ZipFile(packages / "Godot.NET.Sdk.4.8.0-beta.4.nupkg", "w") as archive:
            archive.writestr(entry, "<Project />")
        return dotnet, engine

    def test_pinned_bundle_sdk_is_used_without_changing_the_dotnet_install(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            dotnet, engine = self.make_bundle(root)
            combined = runner.sdk_directory(root, dotnet, engine, "10.0.402", "4.8.0-beta.4")
            self.assertEqual(dotnet.parent / "sdk/10.0.402/Sdks/Microsoft.NET.Sdk",
                             (combined / "Microsoft.NET.Sdk").resolve())
            self.assertEqual("<Project />", (combined / "Godot.NET.Sdk/Sdk/Sdk.props").read_text())
            self.assertEqual("version metadata", (combined.parent / "Microsoft.NETCoreSdk.BundledVersions.props").read_text())
            self.assertFalse((dotnet.parent / "sdk/10.0.402/Sdks/Godot.NET.Sdk").exists())
            self.assertEqual(combined, runner.sdk_directory(root, dotnet, engine, "10.0.402", "4.8.0-beta.4"))
            (combined / "Godot.NET.Sdk/Sdk/Sdk.props").write_text("changed")
            with self.assertRaisesRegex(ValueError, "changed"):
                runner.sdk_directory(root, dotnet, engine, "10.0.402", "4.8.0-beta.4")

    def test_bundle_cannot_write_outside_its_extraction_root(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            dotnet, engine = self.make_bundle(root, "../escape")
            with self.assertRaisesRegex(ValueError, "package path"):
                runner.sdk_directory(root, dotnet, engine, "10.0.402", "4.8.0-beta.4")

    def test_linked_sdk_cache_is_refused_without_writing_its_target(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            dotnet, engine = self.make_bundle(root)
            cache = root / "local-data/public-build/cache/godot-sdk"
            cache.mkdir(parents=True)
            target = root / "retained"
            target.mkdir()
            (cache / "4.8.0-beta.4").symlink_to(target, target_is_directory=True)
            with self.assertRaisesRegex(ValueError, "linked SDK cache"):
                runner.sdk_directory(root, dotnet, engine, "10.0.402", "4.8.0-beta.4")
            self.assertEqual([], list(target.iterdir()))


class AuthoredResultsTests(unittest.TestCase):
    def report(self, root, *, total=1, executed=1, passed=1, outcomes=("Passed",)):
        document = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
        summary = ET.SubElement(document, "ResultSummary")
        ET.SubElement(summary, "Counters", total=str(total), executed=str(executed), passed=str(passed))
        results = ET.SubElement(document, "Results")
        for outcome in outcomes:
            ET.SubElement(results, "UnitTestResult", outcome=outcome)
        path = root / "authored.trx"
        ET.ElementTree(document).write(path)
        return path

    def test_a_nonempty_passing_selection_is_accepted(self):
        with tempfile.TemporaryDirectory() as temporary:
            self.assertEqual(1, runner.check_authored_results(self.report(Path(temporary))))

    def test_empty_skipped_failed_and_incomplete_reports_fail(self):
        for values in (
            {"total": 0, "executed": 0, "passed": 0, "outcomes": ()},
            {"executed": 0, "passed": 0, "outcomes": ("NotExecuted",)},
            {"passed": 0, "outcomes": ("Failed",)},
            {"outcomes": ()},
        ):
            with self.subTest(values=values), tempfile.TemporaryDirectory() as temporary:
                with self.assertRaises(ValueError):
                    runner.check_authored_results(self.report(Path(temporary), **values))


class HostChecksOutputTests(unittest.TestCase):
    def test_accepts_single_positive_pass_line(self):
        output = "Godot Engine v4.8.beta4.mono.official\nHOST_CHECKS_PASS check=input cases=19\n"
        self.assertEqual(19, runner.check_host_checks_output(output, "input"))

    def test_rejects_missing_zero_duplicate_or_wrong_check(self):
        for bad in (
            "",
            "HOST_CHECKS_FAILED: boom\n",
            "HOST_CHECKS_PASS check=input cases=0\n",
            "HOST_CHECKS_PASS check=other cases=19\n",
            "HOST_CHECKS_PASS check=input cases=19\nHOST_CHECKS_PASS check=input cases=19\n",
        ):
            with self.subTest(output=bad), self.assertRaises(ValueError):
                runner.check_host_checks_output(bad, "input")


class CommandLoggingTests(unittest.TestCase):
    def test_command_writes_stdout_and_stderr_on_success(self):
        with tempfile.TemporaryDirectory() as temporary:
            run = Path(temporary)
            completed = subprocess.CompletedProcess(["tool"], 0, stdout="line on stdout", stderr="warning on stderr\n")
            stdout, stderr = io.StringIO(), io.StringIO()
            with mock.patch.object(runner, "run_process", return_value=completed), \
                    contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
                result = runner.command(["tool"], root=run, env={}, run=run, name="build")
            self.assertIs(completed, result)
            self.assertEqual("line on stdout\nwarning on stderr\n", (run / "build.log").read_text(encoding="utf-8"))
            self.assertIn("line on stdout", stdout.getvalue())
            self.assertEqual("warning on stderr\n", stderr.getvalue())

    def test_command_writes_stderr_on_called_process_error(self):
        with tempfile.TemporaryDirectory() as temporary:
            run = Path(temporary)
            error = subprocess.CalledProcessError(
                1,
                ["godot"],
                output="Godot Engine banner\n",
                stderr="HOST_START_FAILED: bad check\nHOST_CHECKS_FAILED: boom\n",
            )
            with mock.patch.object(runner, "run_process", side_effect=error), contextlib.redirect_stdout(io.StringIO()):
                with self.assertRaises(subprocess.CalledProcessError):
                    runner.command(["godot"], root=run, env={}, run=run, name="host-checks")
            log = (run / "host-checks.log").read_text(encoding="utf-8")
            self.assertIn("Godot Engine banner\n", log)
            self.assertIn("HOST_START_FAILED: bad check\n", log)
            self.assertIn("HOST_CHECKS_FAILED: boom\n", log)

    def test_command_writes_decoded_bytes_and_notes_on_timeout(self):
        with tempfile.TemporaryDirectory() as temporary:
            run = Path(temporary)
            error = subprocess.TimeoutExpired(
                ["godot"],
                120,
                output=b"partial stdout",
                stderr=b"HOST_CHECKS_FAILED: timed out\n",
            )
            error.add_note("Owned process group stopped.")
            with mock.patch.object(runner, "run_process", side_effect=error), contextlib.redirect_stdout(io.StringIO()):
                with self.assertRaises(subprocess.TimeoutExpired):
                    runner.command(["godot"], root=run, env={}, run=run, name="host-checks")
            log = (run / "host-checks.log").read_text(encoding="utf-8")
            self.assertEqual(
                "partial stdout\nHOST_CHECKS_FAILED: timed out\nOwned process group stopped.\n",
                log,
            )


if __name__ == "__main__":
    unittest.main()
