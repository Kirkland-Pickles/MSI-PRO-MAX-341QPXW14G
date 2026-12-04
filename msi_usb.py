import _winapi as win
import argparse
import ctypes as c
from contextlib import contextmanager
import json
import os
from pathlib import Path
import uuid
import subprocess
import sys
import time


HID_CLASS = "{4d1e55b2-f16f-11cf-88cb-001111000030}"
PNPUTIL = str(Path(os.environ["SystemRoot"]) / "System32" / "pnputil.exe")
TARGET_HID_MODEL = b"00\xc2"
ADDRESSES = {"input": b"00500", "kvm": b"008>0", "volume": b"00870"}
CATALOG = json.loads(Path(__file__).with_name("protocol-queries.json").read_text(encoding="utf-8-sig"))


class MonitorConnectionError(OSError):
    def __init__(self, state, message):
        super().__init__(message)
        self.state = state


@contextmanager
def monitor_lock():
    kernel = c.WinDLL("kernel32", use_last_error=True)
    kernel.CreateMutexW.argtypes = [c.c_void_p, c.c_int, c.c_wchar_p]
    kernel.CreateMutexW.restype = c.c_void_p
    kernel.ReleaseMutex.argtypes = [c.c_void_p]
    mutex = kernel.CreateMutexW(None, False, r"Local\OpenMonitorControl-1462-3fa4")
    if not mutex:
        raise c.WinError(c.get_last_error())
    try:
        if win.WaitForSingleObject(mutex, 3000) not in (win.WAIT_OBJECT_0, 0x80):
            raise MonitorConnectionError("busy", "Another monitor operation is in progress.")
        try:
            yield
        finally:
            kernel.ReleaseMutex(mutex)
    finally:
        win.CloseHandle(mutex)


def monitor_paths():
    config = c.WinDLL("cfgmgr32")
    guid = c.create_string_buffer(uuid.UUID(HID_CLASS).bytes_le)
    size = c.c_ulong()
    for _ in range(3):
        status = config.CM_Get_Device_Interface_List_SizeW(c.byref(size), guid, None, 0)
        if status:
            raise OSError(f"Windows HID enumeration failed ({status}).")
        interfaces = c.create_unicode_buffer(max(size.value, 1))
        status = config.CM_Get_Device_Interface_ListW(guid, None, interfaces, size, 0)
        if status == 0:
            return [path for path in interfaces[:].split("\0")
                    if path.upper().startswith(r"\\?\HID#VID_1462&PID_3FA4#")]
        if status != 0x1A:
            raise OSError(f"Windows HID enumeration failed ({status}).")
    raise OSError("The HID interface list changed during enumeration.")


@contextmanager
def open_monitor():
    paths = monitor_paths()
    if not paths:
        raise MonitorConnectionError("disconnected", "The monitor USB control interface is disconnected.")
    if len(paths) != 1:
        raise MonitorConnectionError("multiple", "More than one monitor USB control interface is connected.")
    with monitor_lock():
        try:
            handle = win.CreateFile(paths[0], 0xC0000000, 3, 0, 3, 0x40000000, 0)
        except OSError as error:
            if error.winerror in (2, 3, 6, 1167):
                raise MonitorConnectionError("disconnected", "The monitor USB control interface disconnected.") from error
            if error.winerror in (5, 32, 33, 170):
                raise MonitorConnectionError("busy", "Windows could not open the monitor USB control interface.") from error
            raise
        try:
            require_target_model(handle)
            yield handle
        finally:
            win.CloseHandle(handle)


def finish(operation, timeout_ms):
    if win.WaitForSingleObject(operation.event, timeout_ms) != win.WAIT_OBJECT_0:
        operation.cancel()
        operation.GetOverlappedResult(True)
        raise TimeoutError("MSI control report timed out.")
    count, error = operation.GetOverlappedResult(True)
    if error:
        raise OSError(error, "MSI control report failed.")
    return count


def send_query(handle, address):
    write_output(handle, b"58" + address + b"\r")


def write_output(handle, payload):
    packet = (b"\x01" + payload).ljust(64, b"\x00")
    operation, _ = win.WriteFile(handle, packet, True)
    if finish(operation, 1500) != len(packet):
        raise OSError("Incomplete HID request.")


def request(handle, address):
    send_query(handle, address)
    deadline = time.monotonic() + 1.5
    while time.monotonic() < deadline:
        operation, _ = win.ReadFile(handle, 64, True)
        finish(operation, max(1, int((deadline - time.monotonic()) * 1000)))
        response = bytes(operation.getbuffer())
        if response.startswith(b"\x015b" + address):
            return response
    raise TimeoutError("No matching reply from the monitor.")


def query(handle, address):
    return request(handle, address)[8:].split(b"\r", 1)[0].decode("ascii")


def require_target_model(handle):
    raw = request(handle, CATALOG["Model"].encode("ascii"))
    if raw[8:].split(b"\r", 1)[0] != TARGET_HID_MODEL:
        raise MonitorConnectionError("unsupported", "The active USB controller belongs to a different monitor model.")


def feature_exchange(handle, payload):
    hid = c.WinDLL("hid", use_last_error=True)
    for func in (hid.HidD_SetFeature, hid.HidD_GetFeature):
        func.argtypes = [c.c_void_p, c.c_void_p, c.c_ulong]
        func.restype = c.c_ubyte
    outgoing = c.create_string_buffer(b"\x11" + payload, 257)
    if not hid.HidD_SetFeature(handle, outgoing, len(outgoing)):
        raise c.WinError(c.get_last_error())
    deadline = time.monotonic() + 2
    while time.monotonic() < deadline:
        reply = c.create_string_buffer(b"\x11", 257)
        if hid.HidD_GetFeature(handle, reply, len(reply)) and reply.raw[0] == 0x11 and reply.raw[1] != 0:
            return reply.raw[1:]
        time.sleep(0.02)
    raise TimeoutError("Monitor did not return its settings report.")


def settings_report(handle):
    for _ in range(3):
        report = feature_exchange(handle, b"5800<00\r")
        if report.startswith(b"5b001q") and report.find(b"\r") > 195:
            return report
        time.sleep(0.08)
    raise MonitorConnectionError("unresponsive", "Unrecognized monitor settings report.")


def behavior_report(handle):
    for _ in range(3):
        report = feature_exchange(handle, b"5800<10\r")
        if report.startswith(b"5b00<10") and report.find(b"\r") >= 8:
            return report
        time.sleep(0.08)
    raise MonitorConnectionError("unresponsive", "Unrecognized monitor behavior report.")


def main():
    parser = argparse.ArgumentParser(description='Read documented MSI control reports over the existing Windows HID driver.')
    parser.add_argument("setting", nargs="+", choices=sorted(ADDRESSES.keys() | CATALOG.keys()))
    args = parser.parse_args()
    try:
        with open_monitor() as handle:
            failed = False
            for setting in args.setting:
                address = ADDRESSES[setting] if setting in ADDRESSES else CATALOG[setting].encode("ascii")
                try:
                    if setting == "LongCommand":
                        result = settings_report(handle).hex(" ")
                    elif setting == "GetBehavior":
                        result = behavior_report(handle).hex(" ")
                    else:
                        result = query(handle, address)
                    print(f"{setting}: {result}", flush=True)
                except (OSError, ValueError) as error:
                    print(f"{setting}: {error}", file=sys.stderr)
                    failed = True
            if failed:
                sys.exit(1)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(str(error))


if __name__ == "__main__":
    main()
