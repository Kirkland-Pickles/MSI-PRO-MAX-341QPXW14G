import io
import json
from contextlib import nullcontext
from pathlib import Path
import runpy
import unittest
from unittest.mock import patch

from msi_usb import MonitorConnectionError


class BridgeTests(unittest.TestCase):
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
