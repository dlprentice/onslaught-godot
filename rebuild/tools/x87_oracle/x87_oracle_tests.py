#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""CLI validation tests for x87_oracle.py; never invokes Wine or VC6."""
from __future__ import annotations

import contextlib
import io
import sys
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import x87_oracle  # noqa: E402


class X87OracleValidationTests(unittest.TestCase):
    def test_parse_ops_accepts_known_ops_and_trims_whitespace(self) -> None:
        self.assertEqual(["add_f", "mul_f_sub"], x87_oracle.parse_ops(" add_f , mul_f_sub "))
        self.assertEqual(list(x87_oracle.OPS), x87_oracle.parse_ops(",".join(x87_oracle.OPS)))

    def test_parse_ops_rejects_empty_and_unknown_selections(self) -> None:
        for bad in ("", " , ", ",,,", "no_such_op", "add_f,no_such_op"):
            with self.subTest(ops=bad), self.assertRaises(ValueError):
                x87_oracle.parse_ops(bad)

    def test_generate_cli_rejects_empty_ops_unknown_ops_and_nonpositive_count(self) -> None:
        cases = (
            ["generate", "--ops", ""],
            ["generate", "--ops", ",,,"],
            ["generate", "--ops", "no_such_op"],
            ["generate", "--count", "0", "--ops", "add_f"],
            ["generate", "--count", "-5", "--ops", "add_f"],
        )
        for argv in cases:
            with self.subTest(argv=argv), \
                 mock.patch.object(x87_oracle, "generate", side_effect=AssertionError("must not run")), \
                 contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as exited:
                    x87_oracle.main(argv)
                self.assertEqual(2, exited.exception.code)

    def test_generate_direct_call_validates_count_and_ops(self) -> None:
        with self.assertRaises(ValueError):
            x87_oracle.generate(0, ["add_f"], 1)
        with self.assertRaises(ValueError):
            x87_oracle.generate(1, [], 1)
        with self.assertRaises(ValueError):
            x87_oracle.generate(1, ["bad_op"], 1)


if __name__ == "__main__":
    unittest.main()
