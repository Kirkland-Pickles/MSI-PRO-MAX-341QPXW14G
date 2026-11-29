import unittest
from contextlib import nullcontext
from pathlib import Path
from tempfile import TemporaryDirectory
from types import SimpleNamespace
from unittest.mock import patch

import controls
from msi_usb import MonitorConnectionError, open_monitor, require_target_model
from ui.bridge import execute


class ControlTests(unittest.TestCase):
    def test_factory_reset_sends_vendor_command_and_discards_only_automatic_picture_cache(self):
        with TemporaryDirectory() as local, patch.dict("os.environ", {"LOCALAPPDATA": local}):
            cache = Path(local) / "OpenMonitorControl" / "picture-modes"
            cache.mkdir(parents=True)
            automatic = cache / "HDRMode-1.json"
            exported = cache / "my-backup.json"
            automatic.write_text("{}", encoding="utf-8")
            exported.write_text("{}", encoding="utf-8")
            with patch("controls.require_target_display"), patch("controls.settings_report", return_value=b"0" * 256), \
                 patch("controls.behavior_report", return_value=b"5b00<10\r"), patch("controls.write_output") as output:
                controls.run_action(None, "FactoryReset")
            output.assert_called_once_with(None, b"5b00840001\r")
            self.assertFalse(automatic.exists())
            self.assertTrue(exported.exists())

    def test_profile_rejects_invalid_values_before_io(self):
        for profile in ({}, {"AudioVolume": True}, {"AudioMute": 2}, {"End": 0}):
            with self.subTest(profile=profile), self.assertRaises(ValueError):
                controls.apply(None, profile)

    def test_route_moves_only_selected_input(self):
        before = bytearray([48] * 256)
        for port, value in zip(controls.PORTS.values(), (4, 27, 0)):
            before[controls.FIELDS[port] + 1] = 48 + value
        after = before.copy()
        for port, value in zip(controls.PORTS.values(), (0, 27, 4)):
            after[controls.FIELDS[port] + 1] = 48 + value
        with patch("controls.subprocess.check_output", return_value=b"DISPLAY\\x MONITOR\\CND30FB"), \
             patch("controls.settings_report", side_effect=[before, after]), \
             patch("controls.behavior_report", return_value=b"5b00<10\r"), \
             patch("controls.feature_exchange") as send, patch("controls.time.sleep"):
            controls.apply(None, {}, route=("dp", "usb-c2"))
        state = controls.decode(send.call_args.args[1])
        self.assertEqual(controls.routing(state)["dp"], "usb-c2")
        self.assertEqual(state["KVMTypeC"], 27)

    def test_overlapping_routes_rejected(self):
        with self.assertRaises(ValueError):
            controls.routing(dict(KVMTypeB=31, KVMTypeC=1, KVMTypeC2=0))

    def test_kvm_bridge_batches_multiple_inputs_in_one_report(self):
        before = controls.write_report(b"0" * 256, dict(KVMTypeB=1, KVMTypeC=10, KVMTypeC2=16))
        after = controls.write_report(before, dict(KVMTypeB=7, KVMTypeC=8, KVMTypeC2=16))
        with patch("ui.bridge.open_monitor", return_value=nullcontext(None)), \
             patch("ui.bridge.behavior_report", return_value=b"5b00<10\r"), \
             patch("controls.require_target_display"), patch("controls.settings_report", side_effect=[before, after]), \
             patch("controls.behavior_report", return_value=b"5b00<10\r"), \
             patch("controls.feature_exchange") as send, patch("controls.time.sleep"):
            result = execute({"routes": {"hdmi2": "usb-b", "dp": "usb-b"}})
        send.assert_called_once_with(None, after)
        self.assertEqual(result["routes"], {
            "hdmi1": "usb-b", "hdmi2": "usb-b", "dp": "usb-b", "usb-c1": "usb-c1", "usb-c2": "usb-c2",
        })

    def test_unavailable_field(self):
        report = bytearray([48] * 256)
        report[controls.FIELDS["AudioVolume"] + 1] = 255
        self.assertIsNone(controls.decode(report)["AudioVolume"])

    def test_report_has_vendor_header_and_field_offsets(self):
        before = b"abcdef06" + b"0" * 248
        packet = controls.write_report(before, {"Brightness": 99, "Contrast": 70})
        self.assertEqual(packet[:8], b"5b001q06")
        self.assertEqual(packet[71], 255)
        self.assertEqual(packet[72], 48 + 99)
        self.assertEqual(packet[73], 48 + 70)

    def test_mode_disabled_setting_never_writes(self):
        behavior = bytearray(b"1" * 140 + b"\r")
        behavior[controls.BEHAVIORS["Gamma"] + 1] = ord("0")
        with patch("controls.subprocess.check_output", return_value=b"DISPLAY\\x MONITOR\\CND30FB"), \
             patch("controls.settings_report", return_value=b"0" * 256), \
             patch("controls.behavior_report", return_value=behavior), \
             patch("controls.feature_exchange") as send:
            with self.assertRaisesRegex(ValueError, "Unavailable.*Gamma"):
                controls.apply(None, {"Gamma": 1})
        send.assert_not_called()

    def test_missing_usb_has_a_distinct_connection_state(self):
        with patch("msi_usb.subprocess.run", return_value=SimpleNamespace(stdout=b"")):
            with self.assertRaises(MonitorConnectionError) as caught, open_monitor():
                self.fail("An absent USB interface opened.")
        self.assertEqual(caught.exception.state, "disconnected")

    def test_usb_model_validation_checks_binary_model_byte(self):
        for model in (b"00\xc2", b"00\xa5"):
            with self.subTest(model=model), patch("msi_usb.request", return_value=b"\x015b00140" + model + b"\r"):
                if model == b"00\xc2":
                    require_target_model(None)
                else:
                    with self.assertRaises(MonitorConnectionError) as caught:
                        require_target_model(None)
                    self.assertEqual(caught.exception.state, "unsupported")

    def test_a_second_display_does_not_block_verified_target(self):
        ids = b"DISPLAY\\CND30FB\\instance\r\nMONITOR\\CND30FB\r\nDISPLAY\\GBT0000\\instance\r\nMONITOR\\GBT0000"
        with patch("controls.subprocess.check_output", return_value=ids):
            controls.require_target_display()

    def test_g_key_reads_final_digit(self):
        with patch("ui.bridge.open_monitor", return_value=nullcontext(None)), \
             patch("ui.bridge.query", side_effect=("000", "001", "010")) as query:
            self.assertEqual([execute({"gKey": True})["pressed"] for _ in range(3)], [False, True, False])
        query.assert_called_with(None, b"00110")

    def test_navi_settings_use_the_four_long_report_slots(self):
        values = dict(NaviKeyUp=2, NaviKeyDown=1, NavKeyLeft=9, NavKeyRight=3)
        controls.validate(values)
        packet = controls.write_report(b"0" * 256, values)
        self.assertEqual(packet[147:151], b"2193")

    def test_start_timer_replays_current_timer_presets(self):
        before = bytearray(b"0" * 256)
        for key, value in {"TimerAdjTimer1Min": 15, "TimerAdjTimer2Min": 30, "TimerAdjTimer3Min": 45,
                           "TimerAdjTimer4Min": 60, "TimerAdjSelection": 3}.items():
            before[controls.FIELDS[key] + 1] = value + 48
        after = controls.write_report(before, {"TimerOnOff": 1})
        with patch("controls.require_target_display"), patch("controls.settings_report", side_effect=(before, after)), \
             patch("controls.behavior_report", return_value=b"5b00<10\r"), patch("controls.time.sleep"), \
             patch("controls.feature_exchange") as sent:
            controls.apply(None, {"TimerOnOff": 1})
        replay = controls.decode(sent.call_args.args[1])
        self.assertEqual((replay["TimerAdjTimer3Min"], replay["TimerAdjSelection"], replay["TimerOnOff"]), (45, 3, 1))

    def test_selecting_a_composition_guide_clears_peer_guides_in_the_same_packet(self):
        before = bytearray(b"0" * 256)
        before[controls.FIELDS["StandardGuides"] + 1] = ord("2")
        applied = controls.write_report(before, {"StandardGuides": 0, "GoldenRatio": 3, "PhotographyGrids": 0, "LayoutGrids": 0})
        with patch("controls.require_target_display"), patch("controls.settings_report", side_effect=(before, applied)), \
             patch("controls.behavior_report", return_value=b"5b00<10\r"), patch("controls.time.sleep"), \
             patch("controls.feature_exchange") as sent:
            controls.apply(None, {"GoldenRatio": 3})
        state = controls.decode(sent.call_args.args[1])
        self.assertEqual([state[key] for key in controls.GUIDES], [0, 3, 0, 0])
