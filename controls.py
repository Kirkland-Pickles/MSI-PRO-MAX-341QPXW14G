import argparse
import json
from pathlib import Path
import subprocess
import sys
import time

from msi_usb import PNPUTIL, behavior_report, feature_exchange, open_monitor, settings_report, write_output


FIELDS = json.loads(Path(__file__).with_name("protocol-fields.json").read_text(encoding="utf-8-sig"))
BEHAVIORS = json.loads(Path(__file__).with_name("protocol-behaviors.json").read_text(encoding="utf-8"))
WRITE_HEADER = b"5b001q"
PORTS = {"usb-b": "KVMTypeB", "usb-c1": "KVMTypeC", "usb-c2": "KVMTypeC2"}
INPUTS = ("hdmi1", "hdmi2", "dp", "usb-c1", "usb-c2")
GUIDES = ("StandardGuides", "GoldenRatio", "PhotographyGrids", "LayoutGrids")
POSITION_LIMITS = {"Timer": (275, 77), "RefreshRate": (278, 77), "PIP": (50, 100)}
POSITION_DIGITS = ("Thousand", "Hundred", "Tens", "Ones")
POSITION_FIELDS = {prefix: tuple(prefix + "CusPos" + axis + digit for axis in "XY" for digit in POSITION_DIGITS)
                   for prefix in POSITION_LIMITS}
DEPENDENT_CONTROLS = {
    **dict.fromkeys(("DualGamutViewLeft", "DualGamutViewRight"), "DualGamutViewOnOff"),
    **dict.fromkeys(("StaticScreenDetectionStartingIn", "StaticScreenDetectionTimeRequired",
                     "StaticScreenDetectionReducingLevel"), "StaticScreenDetectionOnOff"),
    "MultiLogoDetectionReducingLevel": "MultiLogoDetectionOnOff",
    "MultiIconDetectionReducingLevel": "MultiIconDetectionOnOff",
    "TaskbarDetectionReducingLevel": "TaskbarDetectionOnOff",
    "BoundaryDetectionReducingLevel": "BoundaryDetectionOnOff",
    "VSplitterReducingLevel": "VSplitDetectionOnOff",
    "AutoDimReducingLevel": "AutoDimControlOnOff",
}
SKIP_ON_WRITE = (50, 41, 180, 167, 169, 92, 107, 105, 106, 109, 111, 112, 89, 93, 110,
                 40, 34, 146, 70, 182, 71, 37, 38, 88, 162, 163, 164, 165, 183,
                 184, 187, 190, 191, 192, 51, 42, 43, 44, 45, 46, 47, 48, 49,
                 52, 53, 54, 55, 56, 57, 58, 59)
LIMITS = {
    **dict.fromkeys(("AICareOnOff", "AICareActMode", "AICareWoAOnOff",
                     "AICareLockonLeaveOnOff", "AICareAdaptiveDimOnOff",
                     "AILightSensorOnOff", "AudioMute", "LowBlueLightOnOff",
                     "AdaptiveSyncOnOff", "AutoScan", "PowerLEDOnOff",
                     "HDMICECOnOff", "MultiLogoDetectionOnOff", "TaskbarDetectionOnOff",
                     "BoundaryDetectionOnOff", "MultiIconDetectionOnOff",
                     "StaticScreenDetectionOnOff", "AutoDimControlOnOff",
                     "DualGamutViewOnOff", "SDRBrightness", "MColor", "MSIWidgetPomodorosOnOff",
                     "MSIWidgetKidsModeOnOff", "MSIWidgetOutOfSeat"), (0, 1)),
    **dict.fromkeys(("AudioVolume", "Brightness", "Contrast", "ColorTempCusR",
                     "ColorTempCusG", "ColorTempCusB", "Saturation", "Hue"), (0, 100)),
    "AICareWoATimeSetting": (0, 30), "AICareLockonLeaveTimeSetting": (10, 120),
    "TimerAdjSelection": (1, 4),
    **{f"TimerAdjTimer{slot}{part}": limit for slot in range(1, 5)
       for part, limit in (("Min", (0, 60)), ("Sec", (0, 59)))},
    **dict.fromkeys(("StandardGuides", "GoldenRatio", "LayoutGrids"), (0, 4)),
    "PhotographyGrids": (0, 3),
    **dict.fromkeys((key for coordinates in POSITION_FIELDS.values() for key in coordinates), (0, 9)),
    "ColorWeaknessSetting": (0, 3),
    **dict.fromkeys(("DualGamutViewLeft", "DualGamutViewRight", "CornerUniformity", "AutoDimReducingLevel"), (0, 5)),
    **dict.fromkeys(("StaticScreenDetectionStartingIn", "StaticScreenDetectionTimeRequired"), (0, 1)),
    "StaticScreenDetectionReducingLevel": (0, 6),
    **dict.fromkeys(("MultiLogoDetectionReducingLevel", "TaskbarDetectionReducingLevel",
                     "BoundaryDetectionReducingLevel", "VSplitterReducingLevel"), (0, 3)),
    "MultiIconDetectionReducingLevel": (0, 2),
    "AIVisionOnOff": (0, 5), "Sharpness": (0, 5),
    "Gamma": (1, 7), "ColorTemp": (0, 7), "ScreenSize": (0, 4), "DisplayHDR": (0, 4),
    "ImageEnhancement": (0, 6),
    **dict.fromkeys(("TypeCPDCharge", "PIPOnOff", "PIPSubRatio", "PBPOnOff",
                     "ProtectNotice", "DSCOnOff", "HDMI2_1", "TimerOnOff",
                     "RefreshRateOnOff", "VSplitDetectionOnOff", "MSIWidgetProtectInform",
                     "Information"), (0, 1)),
    **dict.fromkeys(("InputSource", "PIPSubInput", "PBPSubInput", "PIPShowOn",
                     "RefreshRateShowOn", "TimerShowOn"), (0, 4)),
    **dict.fromkeys(("PIPSubSize", "PixelShift", "PBPLayOut"), (0, 2)),
    **dict.fromkeys(("NaviKeyUp", "NaviKeyDown", "NavKeyLeft", "NavKeyRight"), (0, 11)),
    **dict.fromkeys(("SixAxisCusR", "SixAxisCusG", "SixAxisCusB", "SixAxisCusC",
                     "SixAxisCusM", "SixAxisCusY", "ColorWeaknessProtanopia",
                     "ColorWeaknessDeuteranopia", "ColorWeaknessTritanopia"), (0, 100)),
    "AIBrightnessOnOff": (0, 2), "AIBrightnessCustomize": (0, 100),
    "OSDTransparency": (0, 5), "OSDTimeOut": (5, 30), "FlickerReduction": (0, 3),
    "MSIWidgetPomodorosWorkTime": (25, 40), "MSIWidgetPomodorosBreakTime": (5, 15),
    "MSIWidgetKidsModeLearnTime": (45, 60), "MSIWidgetKidsModeFunTime": (20, 30),
    **dict.fromkeys(("AutoDimStartingSpeed", "AutoDimReducingSpeed", "UltraLowPowerOnOff",
                     "MSIWidgetImageHold", "MSIWidgetShowcase"), (0, 1)),
}


def availability(report):
    end = report.index(b"\r")
    flags = {name: report[slot + 1] - 48
             for name, slot in BEHAVIORS.items()
             if slot + 1 < end and report[slot + 1] in b"012"}
    if "PIPOnOff" in flags:
        flags["PBPOnOff"] = flags["PIPOnOff"]
    return flags


def write_report(before, changes):
    packet = bytearray(before)
    for index in SKIP_ON_WRITE:
        packet[index] = 255
    for name, value in changes.items():
        packet[FIELDS[name] + 1] = value + 48
    packet[:len(WRITE_HEADER)] = WRITE_HEADER
    return bytes(packet)


def decode(report):
    return {name: (None if report[index + 1] == 255 else report[index + 1] - 48)
            for name, index in FIELDS.items() if name not in ("Reserved1", "Reserved2", "End")}


def validate(changes):
    if not isinstance(changes, dict) or not changes:
        raise ValueError("Expected one or more named settings.")
    for name, value in changes.items():
        if name not in LIMITS:
            raise ValueError(f"{name} is read-only or unknown.")
        low, high = LIMITS[name]
        if type(value) is not int or not low <= value <= high:
            raise ValueError(f"{name} requires an integer in {low}..{high}.")
    if sum(changes.get(guide, 0) > 0 for guide in GUIDES) > 1:
        raise ValueError("Choose one composition guide.")
    for prefix, fields in POSITION_FIELDS.items():
        if not any(key in changes for key in fields):
            continue
        if not all(key in changes for key in fields) or changes.get(prefix + "ShowOn") != 4:
            raise ValueError("Send both coordinates together with the custom position.")
        maximum_x, maximum_y = POSITION_LIMITS[prefix]
        coordinates = [sum(changes[key] * 10 ** (3 - index) for index, key in enumerate(axis))
                       for axis in (fields[:4], fields[4:])]
        if coordinates[0] > maximum_x or coordinates[1] > maximum_y:
            raise ValueError("The coordinates are outside the monitor's supported range.")


def routing(state):
    masks = {port: state[field] for port, field in PORTS.items()}
    if any(type(value) is not int or not 0 <= value < 32 for value in masks.values()):
        raise ValueError("Unrecognized KVM routing table.")
    assignments = {}
    for bit, source in enumerate(INPUTS):
        matches = [port for port, mask in masks.items() if mask & (1 << bit)]
        if len(matches) > 1:
            raise ValueError("The current KVM routing table is ambiguous.")
        if matches:
            assignments[source] = matches[0]
    return assignments


def require_target_display():
    ids = subprocess.check_output([PNPUTIL, "/enum-devices", "/connected", "/class", "Monitor",
                                   "/deviceids"], timeout=8,
                                  creationflags=subprocess.CREATE_NO_WINDOW).upper()
    if ids.count(b"MONITOR\\CND30FB") != 1:
        raise ValueError("Changes require one connected PRO MAX 341QPXW14G display.")


def run_action(handle, action):
    actions = ("PIPDisplaySwap", "PIPAudioSwap", "DualGamutViewGamutSwap", "PanelProtect", "FactoryReset")
    adjust_split = {"PBPStart": 2, "PBPLeft": 3, "PBPRight": 4, "PBPCommit": 1}
    if action not in actions and action not in adjust_split:
        raise ValueError("Unknown monitor action.")
    require_target_display()
    before = settings_report(handle)
    current = decode(before)
    flags = availability(behavior_report(handle))
    if action == "FactoryReset":
        from advanced import clear_picture_cache

        write_output(handle, b"5b00840001\r")
        clear_picture_cache()
        return current, flags
    if action == "PanelProtect":
        write_output(handle, b"5b00;10001\r")
        return current, flags
    if action in adjust_split:
        if current["PBPOnOff"] != 1 or current["PBPLayOut"] != 2 or flags.get("PBPLayOut") != 1:
            raise ValueError("Enable PBP and choose Custom layout before adjusting the split.")
        changes = {"PBPLayOutCus": adjust_split[action]}
    else:
        if flags.get(action) != 1:
            raise ValueError("The monitor has disabled this action for the current signal.")
        if action == "PIPDisplaySwap" and current["PBPOnOff"] == 1:
            action = "PBPDisplaySwap"
        elif action == "PIPAudioSwap":
            action = "PBPAudioSwap"
        changes = {action: 1}
    time.sleep(0.2)
    feature_exchange(handle, write_report(before, changes))
    time.sleep(0.4)
    return decode(settings_report(handle)), availability(behavior_report(handle))


def with_exclusive_guides(changes, current):
    if any(changes.get(guide, 0) for guide in GUIDES):
        return {guide: 0 for guide in GUIDES if current[guide] is not None} | changes
    return changes


def apply(handle, changes, *, route=None, routes=None):
    if route is not None:
        source, upstream = route
        routes = {source: upstream}
    if routes is None:
        validate(changes)
    elif not isinstance(routes, dict) or not routes or any(
        source not in INPUTS or upstream not in PORTS for source, upstream in routes.items()
    ):
        raise ValueError("Unknown input or USB upstream.")
    require_target_display()
    before = settings_report(handle)
    current = decode(before)
    if routes is not None:
        assignments = routing(current)
        assignments.update(routes)
        changes = {field: sum(1 << bit for bit, name in enumerate(INPUTS) if assignments.get(name) == port)
                   for port, field in PORTS.items()}
    for name in changes:
        if current[name] is None:
            raise ValueError(f"{name} is unavailable in the current mode.")
    verify = with_exclusive_guides(changes, current)
    if all(current[name] == value for name, value in verify.items()):
        return current
    enabled = availability(behavior_report(handle))
    blocked = [name for name, value in changes.items() if current[name] != value and
               (enabled.get(name, 1) != 1 or name in DEPENDENT_CONTROLS and
                changes.get(DEPENDENT_CONTROLS[name], current[DEPENDENT_CONTROLS[name]]) != 1)]
    if blocked:
        raise ValueError("Unavailable in the current monitor mode: " + ", ".join(blocked))
    payload_changes = verify
    for prefix, fields in POSITION_FIELDS.items():
        if changes.get(prefix + "ShowOn") == 4 and all(current[key] is not None and 0 <= current[key] <= 9 for key in fields):
            payload_changes = {key: current[key] for key in fields} | payload_changes
    if changes.get("TimerOnOff") == 1:
        timer_fields = [key for key in current if key.startswith("TimerAdj")]
        timer_fields.append("TimerShowOn")
        if current["TimerShowOn"] == 4:
            timer_fields.extend(key for key in current if key.startswith("TimerCusPos"))
        payload_changes = {key: current[key] for key in timer_fields
                           if current[key] is not None and 0 <= current[key] <= 206} | payload_changes
    time.sleep(0.2)
    feature_exchange(handle, write_report(before, payload_changes))
    for _ in range(5):
        time.sleep(0.2)
        actual = decode(settings_report(handle))
        if all(actual[name] == value for name, value in verify.items()):
            return actual
    raise OSError("Monitor returned different settings: " +
                  ", ".join(f"{name}={actual[name]}" for name in verify if actual[name] != verify[name]))


def main():
    parser = argparse.ArgumentParser(description='MSI PRO MAX 341QPXW14G controls. Run with --help for commands.')
    commands = parser.add_subparsers(dest="command", required=True)
    read = commands.add_parser("read", help="show named fields or the full report")
    read.add_argument("names", nargs="*")
    write = commands.add_parser("set", help="change a setting and verify its readback")
    write.add_argument("name", choices=sorted(LIMITS))
    write.add_argument("value", type=int)
    save = commands.add_parser("save", help="save selected writable settings to a new JSON profile")
    save.add_argument("file", type=Path)
    save.add_argument("names", nargs="+", choices=sorted(LIMITS))
    restore = commands.add_parser("apply", help="apply a saved profile")
    restore.add_argument("file", type=Path)
    route = commands.add_parser("kvm", help="assign one display input to a USB upstream port")
    route.add_argument("input", choices=INPUTS)
    route.add_argument("port", choices=PORTS)
    args = parser.parse_args()
    try:
        with open_monitor() as handle:
            if args.command in ("read", "save"):
                state = decode(settings_report(handle))
                selected = {name: state[name] for name in args.names} if args.names else state
                if args.command == "save":
                    validate(selected)
                    with args.file.open("x", encoding="utf-8") as stream:
                        json.dump(selected, stream, indent=2)
                else:
                    print(json.dumps(selected, indent=2))
            elif args.command == "kvm":
                apply(handle, {}, route=(args.input, args.port))
                print(f"{args.input} assigned to {args.port}.")
            else:
                changes = ({args.name: args.value} if args.command == "set"
                           else json.loads(args.file.read_text(encoding="utf-8-sig")))
                apply(handle, changes)
                print(json.dumps(changes, indent=2))
    except (KeyError, OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(str(error))


if __name__ == "__main__":
    main()
