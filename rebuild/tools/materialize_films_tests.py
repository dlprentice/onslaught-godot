# SPDX-License-Identifier: GPL-3.0-only
"""Tests for materialize_films.py that need no retail data: the Bink header fields and retail's colour conversion."""
import io
import json
import struct
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import numpy as np

import materialize_films as mf


class BinkHeaderTests(unittest.TestCase):
    def test_reads_frames_size_and_rate(self):
        with tempfile.TemporaryDirectory() as d:
            p = Path(d) / "x.vid"
            p.write_bytes(b"BIKi" + struct.pack("<10I", 1000, 229, 25136, 229, 480, 300, 25, 1, 0, 1))
            self.assertEqual(mf.bink_header(p), {"frames": 229, "width": 480, "height": 300, "rate_num": 25,
                                                 "rate_den": 1})


class ManifestAndSelectionTests(unittest.TestCase):
    def test_select_films_rejects_missing_dir_empty_dir_and_unknown_only(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            with self.assertRaises(SystemExit):
                mf.select_films(root / "missing", None)
            video = root / "video"
            video.mkdir()
            with self.assertRaises(SystemExit):
                mf.select_films(video, None)
            (video / "cutscenes").mkdir()
            (video / "cutscenes" / "01.vid").write_bytes(b"BIKi")
            with self.assertRaises(SystemExit):
                mf.select_films(video, [])
            with self.assertRaises(SystemExit):
                mf.select_films(video, ["no-such-film"])
            selected = mf.select_films(video, ["cutscenes/01"])
            self.assertEqual([name for name, _ in selected], ["cutscenes/01"])

    def test_manifest_stores_output_relative_posix_paths(self):
        with tempfile.TemporaryDirectory() as d:
            root = Path(d)
            video = root / "game" / "data" / "video" / "cutscenes"
            video.mkdir(parents=True)
            src = video / "01.vid"
            # 1 frame, 2x2, 25/1
            src.write_bytes(b"BIKi" + struct.pack("<10I", 100, 1, 100, 1, 2, 2, 25, 1, 0, 1))
            out = root / "out"
            raw_frame = bytes([16, 16, 16, 16, 128, 128])  # y(2x2) + u(1x1) + v(1x1)

            class FakePopen:
                def __init__(self, *args, **kwargs):
                    self.stdout = io.BytesIO(raw_frame)

                def wait(self):
                    return 0

            def fake_run(cmd, **kwargs):
                if cmd[0] == "ffprobe" and "stream=pix_fmt" in cmd:
                    return mock.Mock(stdout="yuv420p\n")
                if cmd[0] == "ffprobe" and "stream=index" in cmd:
                    return mock.Mock(stdout="1\n")
                if cmd[0] == "ffmpeg":
                    Path(cmd[-1]).write_bytes(b"OggS")
                    return mock.Mock(returncode=0)
                raise AssertionError(cmd)

            with mock.patch.object(mf.shutil, "which", return_value="/usr/bin/fake"), \
                 mock.patch.object(mf.subprocess, "Popen", FakePopen), \
                 mock.patch.object(mf.subprocess, "run", side_effect=fake_run):
                self.assertEqual(mf.main([str(out), "--game-dir", str(root / "game")]), 0)

            manifest = json.loads((out / "films.json").read_text())
            self.assertEqual(manifest["cutscenes/01"]["archive"], "cutscenes/01.bfa")
            self.assertEqual(manifest["cutscenes/01"]["sound"], "cutscenes/01.ogg")
            self.assertTrue((out / manifest["cutscenes/01"]["archive"]).is_file())
            self.assertTrue((out / manifest["cutscenes/01"]["sound"]).is_file())


class ColourTests(unittest.TestCase):
    def test_retail_tables(self):
        # luma below 16 is black; mid grey stays grey; the terms truncate toward zero
        y = np.array([[0, 15, 16, 128]], dtype=np.uint8)
        u = np.array([[128, 128]], dtype=np.uint8)
        v = np.array([[128, 128]], dtype=np.uint8)
        px = np.frombuffer(mf.to_bgra(y, u, v, None), dtype=np.uint8).reshape(-1, 4)
        self.assertEqual(px[:3, :3].tolist(), [[0, 0, 0]] * 3)
        self.assertEqual(px[3, :3].tolist(), [130, 130, 130])		# ((128-16)*76309)>>16
        self.assertEqual(px[:, 3].tolist(), [0, 0, 0, 0])			# no alpha plane: retail writes 0
        self.assertEqual(int(mf.TABLE_RV[0]), -204)				# 104597 * -128 truncates toward zero (floor: -205)

    def test_chroma_is_nearest_neighbour(self):
        y = np.full((2, 4), 128, dtype=np.uint8)
        u = np.array([[128, 255]], dtype=np.uint8)
        v = np.array([[128, 128]], dtype=np.uint8)
        px = np.frombuffer(mf.to_bgra(y, u, v, None), dtype=np.uint8).reshape(2, 4, 4)
        self.assertEqual(px[0, 0, 0], px[1, 1, 0])			# columns 0-1 share chroma 0
        self.assertNotEqual(px[0, 1, 0], px[0, 2, 0])			# column 2 takes chroma 1


if __name__ == "__main__":
    unittest.main()
