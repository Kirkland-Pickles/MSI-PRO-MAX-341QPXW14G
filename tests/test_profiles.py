import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from controls import FIELDS, decode
from profiles import apply_mode, capture_mode, select_picture_mode


def report(**values):
    packet = bytearray([255]) * 256
    for field, value in values.items():
        packet[FIELDS[field] + 1] = value + 48
    return packet


class SavedModeTests(unittest.TestCase):
    def test_captured_profile_keeps_global_settings_out(self):
        snapshot = report(CreatorMode=2, Brightness=52, Contrast=64, AudioVolume=30)
        with patch("profiles.require_target_display"), patch("profiles.query", return_value="000"), \
             patch("profiles.settings_report", return_value=snapshot):
            self.assertEqual(capture_mode(None), {
                "format": "monitor-mode-v1", "mode": {"CreatorMode": 2},
                "settings": {"Brightness": 52, "Contrast": 64},
            })

    def test_selects_hdr_mode_before_applying_values_and_leaves_volume_unchanged(self):
        source = report(HDRMode=0, Brightness=80, AudioVolume=38)
        target = report(HDRMode=1, Brightness=90, AudioVolume=38)
        verified = report(HDRMode=1, Brightness=93, AudioVolume=38)
        profile = {"format": "monitor-mode-v1", "mode": {"HDRMode": 1}, "settings": {"Brightness": 93}}
        with patch("profiles.require_target_display"), patch("profiles.query", return_value="001"), \
             patch("profiles.settings_report", side_effect=(source, target, verified)), \
             patch("profiles.feature_exchange") as exchange, patch("profiles.time.sleep") as wait:
            self.assertEqual(apply_mode(None, profile)["Brightness"], 93)
        selector, changes = [decode(call.args[1]) for call in exchange.call_args_list]
        self.assertEqual((selector["HDRMode"], selector["Brightness"]), (1, 80))
        self.assertEqual((changes["HDRMode"], changes["Brightness"], changes["AudioVolume"]), (None, 93, 38))
        wait.assert_any_call(6.5)

    def test_refuses_wrong_signal_without_a_write(self):
        profile = {"format": "monitor-mode-v1", "mode": {"HDRMode": 1}, "settings": {"Brightness": 93}}
        with patch("profiles.require_target_display"), patch("profiles.query", return_value="000"), \
             patch("profiles.feature_exchange") as exchange:
            with self.assertRaisesRegex(ValueError, "different SDR or HDR signal"):
                apply_mode(None, profile)
        exchange.assert_not_called()

    def test_picker_saves_the_outgoing_slot_and_restores_the_destination(self):
        before = report(HDRMode=0, Brightness=80, AudioVolume=38)
        after_selection = report(HDRMode=1, Brightness=100, AudioVolume=38)
        verified = report(HDRMode=1, Brightness=93, AudioVolume=38)
        with tempfile.TemporaryDirectory() as local:
            directory = Path(local) / "OpenMonitorControl" / "picture-modes"
            directory.mkdir(parents=True)
            (directory / "HDRMode-1.json").write_text(json.dumps({
                "format": "monitor-mode-v1", "mode": {"HDRMode": 1}, "settings": {"Brightness": 93},
            }), encoding="utf-8")
            with patch.dict("os.environ", {"LOCALAPPDATA": local}), patch("profiles.require_target_display"), \
                 patch("profiles.query", return_value="001"), patch("profiles.time.sleep"), \
                 patch("profiles.settings_report", side_effect=(before, after_selection, verified)), \
                 patch("profiles.feature_exchange") as exchange:
                self.assertEqual(select_picture_mode(None, {"HDRMode": 1})["Brightness"], 93)
            outgoing = json.loads((directory / "HDRMode-0.json").read_text(encoding="utf-8"))
            self.assertEqual(outgoing["settings"], {"Brightness": 80})
        self.assertEqual(decode(exchange.call_args_list[0].args[1])["HDRMode"], 1)
        self.assertEqual(decode(exchange.call_args_list[1].args[1])["Brightness"], 93)

    def test_picker_rejects_sdr_slots_for_other_models(self):
        with patch("profiles.feature_exchange") as exchange:
            with self.assertRaisesRegex(ValueError, "Unsupported picture mode"):
                select_picture_mode(None, {"CreatorMode": 2})
        exchange.assert_not_called()
