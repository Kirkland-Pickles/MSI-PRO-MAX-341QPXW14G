import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from advanced import CURVES, curve_state, hdr_curve_report, preset_defaults
from unittest.mock import patch
from firmware import (MODEL_MARKER, REVISION_2_HEADER, VERSION_MARKER, inspect_image,
                      prepare_programmer, programmer_args, result_code)


class AdvancedTests(unittest.TestCase):
    def test_hdr_payload_matches_vendor_layout(self):
        packet = hdr_curve_report("true-black", [300] * 14)
        self.assertEqual(len(packet), 256)
        self.assertEqual(packet[:66], b"5b001r0" + b"0244" * 14 + b"00\r")
        self.assertEqual(packet[66:], b"\xff" * 190)
        peak = hdr_curve_report("peak", [1300, 600] + [320] * 12)
        self.assertEqual(peak[:19], b"5b001r1102304720251")

    def test_hdr_limits_and_count(self):
        for points in ([300], [1300] * 14, [True] * 14, [1301] + [300] * 13):
            with self.subTest(points=points), self.assertRaises(ValueError):
                hdr_curve_report("peak", points)

    def test_sdr_and_hdr_target_distinct_preset_slots(self):
        self.assertEqual(preset_defaults("BT.709"),
                         dict(CreatorMode=12, Brightness=25, ColorTemp=2, Gamma=7))
        self.assertEqual(preset_defaults("PQ P3 DCI"), dict(HDRMode=4, Brightness=100, ColorTemp=1))

    def test_custom_curve_defaults_fit_the_wire_limits(self):
        with TemporaryDirectory() as directory, patch.dict("os.environ", {"LOCALAPPDATA": directory}):
            for display_hdr, kind in ((3, "true-black"), (4, "peak")):
                settings = {"DisplayHDR": display_hdr, "HDRMode": 0}
                state = curve_state(settings, True)
                self.assertIsNone(curve_state(settings, False))
                self.assertEqual((state["kind"], len(state["levels"])), (kind, 14))
                packet = hdr_curve_report(kind, state["points"])
                points = [int(packet[offset:offset + 4]) for offset in range(7, 63, 4)]
                self.assertTrue(all(value <= cap for value, cap in zip(points, CURVES[kind])))

    def test_firmware_metadata_by_scaler_revision(self):
        image = MODEL_MARKER + bytes([150]) + VERSION_MARKER + b"\x00\x13"
        for revision in (0, 1):
            result = inspect_image(image, revision)
            self.assertTrue(result["matches_341qpxw14g"])
            self.assertEqual(result["version_bytes"], "00 13")
        table = b"013" + b"\xff0\xff\xff1\xff" + bytes([149])
        result = inspect_image(bytes(REVISION_2_HEADER) + table, 2)
        self.assertFalse(result["matches_341qpxw14g"])
        self.assertEqual(result["model_index"], 149)

    def test_truncated_firmware_metadata_is_rejected(self):
        for image, revision in ((MODEL_MARKER, 0), (bytes(REVISION_2_HEADER) + b"013" + b"\xff"*4, 2)):
            with self.subTest(revision=revision), self.assertRaises(ValueError):
                inspect_image(image, revision)

    def test_programmer_staging_uses_supplied_image_and_fresh_result_files(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            source, stage = root / "source", root / "stage with spaces"
            source.mkdir()
            stage.mkdir()
            for name in ("IspSetting.ini", "WinISPTool.exe", "IspResult.txt", "IspProg.txt"):
                (source / name).write_bytes(b"fixture")
            tool, image = prepare_programmer(source, stage, b"image", 0x1234, 2)
            self.assertEqual(image.read_bytes(), b"image")
            self.assertEqual((tool / "IspMonitorDevice.txt").read_bytes(),
                             b"[DeviceInfo]\r\nID=0x1234\r\nHWVersion=0x02")
            self.assertFalse((tool / "IspResult.txt").exists())
            self.assertFalse((tool / "IspProg.txt").exists())
            self.assertEqual(programmer_args(tool / "WinISPTool.exe", image)[1:],
                             ["--ispdiff", "--fw", str(image), "--newboot", "--comm", "23"])

    def test_vendor_result_format(self):
        self.assertEqual(result_code("Result:0x0\r\n"), 0)
        self.assertEqual(result_code("Result:0x12\r\n"), 0x12)
        with self.assertRaises(ValueError):
            result_code("Result:")
