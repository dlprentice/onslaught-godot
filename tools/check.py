#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""Run repository checks without Node/npm (docs, safety, tools, build, authored, host-checks)."""

from __future__ import annotations

import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PY = sys.executable

TARGETS: dict[str, list[list[str]]] = {
    "docs": [
        [PY, "tools/md_link_check.py", "--self-test"],
        [PY, "tools/md_link_check.py", "--check-only"],
        [PY, "tools/doc_header_check.py", "--self-test"],
        [PY, "tools/doc_header_check.py"],
    ],
    "safety": [
        [PY, "tools/public_allowlist_safety_check.py", "--self-test"],
        [PY, "tools/public_allowlist_safety_check.py", "--include-submodules"],
    ],
    "tools": [
        [PY, "tools/run_tool_tests.py", "--self-test"],
        [PY, "tools/run_tool_tests.py"],
    ],
    "build": [[PY, "tools/public_build.py", "build"]],
    "authored": [[PY, "tools/public_build.py", "test"]],
    "host-checks": [[PY, "tools/public_build.py", "host-checks"]],
}


def main(argv: list[str]) -> int:
    selected = list(TARGETS) if not argv or argv == ["all"] else argv
    unknown = [name for name in selected if name not in TARGETS]
    if unknown:
        print(f"Unknown target(s): {', '.join(unknown)}. Valid: {', '.join(TARGETS)}, all", file=sys.stderr)
        return 2
    for name in selected:
        for cmd in TARGETS[name]:
            print(f"==> [{name}] {' '.join(cmd[1:])}", flush=True)
            rc = subprocess.run(cmd, cwd=ROOT).returncode
            if rc != 0:
                return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
