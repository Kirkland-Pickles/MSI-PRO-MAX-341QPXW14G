import json
import sys

from advanced import apply_hdr_curve, curve_state
from controls import LIMITS, apply, availability, decode, open_monitor, require_target_display, routing, run_action, settings_report
from msi_usb import CATALOG, MonitorConnectionError, behavior_report, query
from profiles import apply_mode, mode_field, named_preset, picture_profiles, select_picture_mode


def execute(request):
    changes, route, routes = request.get("changes"), request.get("route"), request.get("routes")
    mode = request.get("savedMode")
    picture = request.get("pictureMode")
    curve = request.get("hdrCurve")
    action = request.get("monitorAction")
    profiles = None
    preset = None
    version = None
    hdr = None
    flags = None
    with open_monitor() as handle:
        if request.get("gKey"):
            event = query(handle, b"00110")
            return {"pressed": len(event) == 3 and event[2] == "1"}
        if action is not None:
            settings, flags = run_action(handle, action)
        elif curve is not None:
            settings = apply_hdr_curve(handle, curve["kind"], curve["points"])
            hdr = True
        elif picture is not None:
            settings = select_picture_mode(handle, picture)
            hdr = "HDRMode" in picture
        elif mode is not None:
            settings = apply_mode(handle, mode)
            hdr = "HDRMode" in mode["mode"]
        elif request.get("readProfiles") or request.get("capturePreset") is not None:
            require_target_display()
            field = mode_field(handle)
            hdr = field == "HDRMode"
            settings = decode(settings_report(handle))
            if request.get("readProfiles"):
                profiles = picture_profiles(field, settings)
            else:
                preset = named_preset(field, settings)
        elif changes is None and route is None and routes is None:
            settings = decode(settings_report(handle))
            try:
                digits = query(handle, CATALOG["GetFWVersion"].encode("ascii"))
                version = digits if digits.isascii() and digits.isdecimal() else ""
            except (OSError, ValueError):
                version = ""
        else:
            settings = apply(handle, changes, route=route, routes=routes)
            if changes and "DisplayHDR" in changes:
                hdr = True
        if hdr is None and action not in ("PanelProtect", "FactoryReset") and route is None and routes is None and (
            changes is None or "InputSource" in changes
        ):
            try:
                signal = query(handle, CATALOG["HDR"].encode("ascii"))
                if signal in ("000", "001"):
                    hdr = signal == "001"
            except (OSError, ValueError):
                pass
        if flags is None:
            flags = availability(behavior_report(handle))
    try:
        assignments = routing(settings)
    except (KeyError, ValueError):
        assignments = None
    return dict(values=settings, limits=LIMITS, routes=assignments, firmware=version,
                availability=flags, profiles=profiles, preset=preset, hdr=hdr, curve=curve_state(settings, hdr))


def respond(line):
    try:
        return execute(json.loads(line))
    except MonitorConnectionError as error:
        return {"connection": error.state, "error": str(error)}
    except TimeoutError as error:
        return {"connection": "unresponsive", "error": str(error)}
    except OSError as error:
        state = "disconnected" if getattr(error, "winerror", None) in (2, 6, 1167) else None
        return {"connection": state, "error": str(error)}
    except Exception as error:
        return {"error": str(error)}


if __name__ == "__main__":
    for line in sys.stdin:
        print(json.dumps(respond(line)), flush=True)
