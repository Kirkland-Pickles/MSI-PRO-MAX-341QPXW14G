import io
import json
from contextlib import nullcontext
from pathlib import Path
import runpy
import unittest
from unittest.mock import Mock, patch

from msi_usb import MonitorConnectionError, finish
from ui import bridge


class BridgeTests(unittest.TestCase):
    def test_usb_removed_during_report(self):
        operation = Mock()
        operation.GetOverlappedResult.return_value = (0, 1167)
        with patch("msi_usb.win.WaitForSingleObject", return_value=0), \
             patch.object(bridge, "execute", side_effect=lambda request: finish(operation, 100)):
            result = bridge.respond("{}")
        self.assertEqual(result["connection"], "disconnected")

    def test_display_hdr_setting_does_not_imply_hdr_signal(self):
        with patch.object(bridge, "open_monitor", return_value=nullcontext(object())), \
             patch.object(bridge, "apply", return_value={}), patch.object(bridge, "query", return_value="000"), \
             patch.object(bridge, "behavior_report"), patch.object(bridge, "availability", return_value={}):
            result = bridge.execute({"changes": {"DisplayHDR": 1}})
        self.assertIs(result["hdr"], False)

    def test_stream_keeps_serving_after_disconnect_and_malformed_request(self):
        script = Path(__file__).resolve().parents[1] / "ui" / "bridge.py"
        requests = io.StringIO('{"gKey":true}\nnot json\n{"gKey":true}\n')
        responses = io.StringIO()
        disconnect = MonitorConnectionError("disconnected", "Test monitor disconnected.")
        with (patch("sys.stdin", requests), patch("sys.stdout", responses),
              patch("controls.open_monitor", side_effect=[disconnect, nullcontext(object())]),
              patch("msi_usb.query", return_value="001")):
            runpy.run_path(str(script), run_name="__main__")

        first, second, third = map(json.loads, responses.getvalue().splitlines())
        self.assertEqual(first, {"connection": "disconnected", "error": str(disconnect)})
        self.assertIn("error", second)
        self.assertEqual(third, {"pressed": True})
