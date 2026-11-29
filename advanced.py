import argparse
import json
import os
from pathlib import Path


SDR_PRESETS = {
    "Eco": (0, None, 2, 3), "Native": (1, 75, 2, 3),
    "Premium Color": (2, None, None, None), "FPS": (3, None, None, None),
    "Racing": (4, None, None, None), "RTS": (5, None, None, None), "RPG": (6, None, None, None),
    "Black and White": (7, 55, 2, 3), "sRGB": (8, 20, 2, 6),
    "Adobe RGB": (9, 45, 2, 3), "Display P3": (10, 45, 2, 3),
    "DCI-P3 Cinema": (11, 5, 1, 5), "BT.709": (12, 25, 2, 7),
    "BT.2020": (13, 30, 2, 3), "DICOM": (14, 60, 2, None),
}
HDR_PRESETS = {
    "PQ D65 User 1": (0, 100, 2, 3), "PQ D65 User 2": (1, 100, 2, 3),
    "PQ D65 True Black": (2, 100, 2, None), "PQ D65 Peak Brightness": (3, 100, 2, None),
    "PQ P3 DCI": (4, 100, 1, None), "PQ BT.2100": (5, 100, 2, None),
    "HLG P3 D65": (6, 100, 2, None), "HLG P3 DCI": (7, 100, 1, None),
    "HLG BT.2100": (8, 100, 2, None),
}

CURVES = {
    "true-black": (406, 406, 406, 406, 371, 348, 332, 318, 308, 290, 284, 276, 268, 260),
    "peak": (1023, 724, 562, 406, 371, 348, 332, 318, 308, 290, 284, 276, 268, 260),
}
NITS_SCALE = 0.786923076923077
HDR_LEVELS = (3, 5, 7, 10, 15, 20, 25, 30, 35, 46, 50, 58, 65, 75)
CUSTOM_HDR = {3: "true-black", 4: "peak"}


def preset_defaults(name):
    if name in SDR_PRESETS:
        keys, values = ("CreatorMode", "Brightness", "ColorTemp", "Gamma"), SDR_PRESETS[name]
    else:
        keys, values = ("HDRMode", "Brightness", "ColorTemp", "Gamma"), HDR_PRESETS[name]
    return {key: value for key, value in zip(keys, values) if value is not None}


def hdr_curve_report(kind, nits):
    caps = CURVES[kind]
    if len(nits) != len(caps):
        raise ValueError("Enter all 14 curve points.")
    encoded = []
    for index, (nits_value, cap) in enumerate(zip(nits, caps), 1):
        if type(nits_value) is not int or not 0 <= nits_value <= 1300:
            raise ValueError(f"Point {index} must be an integer between 0 and 1300 nits.")
        scaled = nits_value * NITS_SCALE
        scaled = 244 if scaled <= 245 else min(int(scaled), 1023)
        if scaled >= cap + 1:
            raise ValueError(f"Point {index} exceeds the model's limit of {cap * 1300 / 1023:.1f} nits.")
        encoded.append(f"{scaled:04d}".encode("ascii"))
    header = b"5b001r0" if kind == "true-black" else b"5b001r1"
    return (header + b"".join(encoded) + b"00\r").ljust(256, b"\xff")


def send_hdr_curve(kind, points):
    from msi_usb import open_monitor

    with open_monitor() as handle:
        apply_hdr_curve(handle, kind, points)


def picture_mode_directory():
    local = Path(os.environ.get("LOCALAPPDATA") or Path.home() / "AppData" / "Local")
    return local / "OpenMonitorControl" / "picture-modes"


def curve_file(kind, mode):
    return picture_mode_directory() / f"curve-{mode}-{kind}.json"


def clear_picture_cache():
    directory = picture_mode_directory()
    for field, presets in (("CreatorMode", SDR_PRESETS), ("HDRMode", HDR_PRESETS)):
        for index in range(len(presets)):
            (directory / f"{field}-{index}.json").unlink(missing_ok=True)
    for kind in CURVES:
        for index in range(len(HDR_PRESETS)):
            curve_file(kind, index).unlink(missing_ok=True)


def curve_state(settings, hdr):
    kind = CUSTOM_HDR.get(settings.get("DisplayHDR"))
    mode = settings.get("HDRMode")
    if hdr is not True or kind is None or type(mode) is not int or not 0 <= mode < len(HDR_PRESETS):
        return None
    limits = [int(round(cap / NITS_SCALE, 1)) for cap in CURVES[kind]]
    try:
        points = json.loads(curve_file(kind, mode).read_text(encoding="utf-8"))
        hdr_curve_report(kind, points)
    except (OSError, ValueError, TypeError):
        points = limits
    return dict(kind=kind, levels=HDR_LEVELS, limits=limits, points=points)


def apply_hdr_curve(handle, kind, points):
    from controls import decode, require_target_display
    from msi_usb import CATALOG, feature_exchange, query, settings_report

    if kind not in CURVES:
        raise ValueError("Choose a supported HDR curve.")
    packet = hdr_curve_report(kind, points)
    require_target_display()
    if query(handle, CATALOG["HDR"].encode("ascii")) != "001":
        raise ValueError("An active HDR signal is required.")
    current = decode(settings_report(handle))
    if CUSTOM_HDR.get(current["DisplayHDR"]) != kind:
        raise ValueError("Select the matching custom DisplayHDR mode before sending the curve.")
    feature_exchange(handle, packet)
    mode = current["HDRMode"]
    if mode is not None and 0 <= mode < len(HDR_PRESETS):
        destination = curve_file(kind, mode)
        destination.parent.mkdir(parents=True, exist_ok=True)
        pending = destination.with_suffix(".tmp")
        pending.write_text(json.dumps(points), encoding="utf-8")
        pending.replace(destination)
    return current


def main():
    parser = argparse.ArgumentParser(description='Model-specific preset defaults and HDR report preparation for the 341QPXW14G.')
    commands = parser.add_subparsers(dest="command", required=True)
    preset = commands.add_parser("preset-defaults", help="show model-specific startup values for a named preset")
    preset.add_argument("name", choices=tuple(SDR_PRESETS) + tuple(HDR_PRESETS))
    hdr = commands.add_parser("hdr-report", help="prepare a 256-byte HDR curve payload offline")
    hdr.add_argument("kind", choices=CURVES)
    hdr.add_argument("points", type=Path, help="JSON array with 14 nits values in monitor order")
    hdr.add_argument("output", type=Path)
    send = commands.add_parser("send-hdr", help="send a curve to the matching active custom HDR mode")
    send.add_argument("kind", choices=CURVES)
    send.add_argument("points", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "preset-defaults":
            print(json.dumps(preset_defaults(args.name), indent=2))
        elif args.command == "hdr-report":
            nits = json.loads(args.points.read_text(encoding="utf-8-sig"))
            report = hdr_curve_report(args.kind, nits)
            with args.output.open("xb") as output:
                output.write(report)
        else:
            send_hdr_curve(args.kind, json.loads(args.points.read_text(encoding="utf-8-sig")))
            print("Curve report sent. The monitor's stored points have not been read back.")
    except (OSError, TypeError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
