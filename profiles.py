import json
import time

from advanced import HDR_PRESETS, SDR_PRESETS, picture_mode_directory, preset_defaults
from controls import LIMITS, decode, require_target_display, write_report
from msi_usb import CATALOG, feature_exchange, query, settings_report


MODE_FIELDS = (
    "TimerOnOff", "TimerShowOn", "ImageEnhancement", "Brightness", "Contrast", "Sharpness",
    "ColorTemp", "ColorTempCusR", "ColorTempCusG", "ColorTempCusB", "LowBlueLightOnOff", "Gamma",
    "RefreshRateOnOff", "RefreshRateShowOn", "ColorWeaknessSetting", "ColorWeaknessProtanopia",
    "ColorWeaknessDeuteranopia", "ColorWeaknessTritanopia", "StandardGuides", "GoldenRatio",
    "PhotographyGrids", "LayoutGrids", "Saturation", "Hue", "SixAxisCusR", "SixAxisCusG",
    "SixAxisCusB", "SixAxisCusC", "SixAxisCusM", "SixAxisCusY", "SDRBrightness", "MColor",
    "CornerUniformity", "AICareOnOff", "AICareActMode", "AICareWoAOnOff", "AICareWoATimeSetting",
    "AICareLockonLeaveOnOff", "AICareLockonLeaveTimeSetting", "AICareAdaptiveDimOnOff",
    "AIBrightnessOnOff", "AIBrightnessCustomize", "AIVisionOnOff", "AILightSensorOnOff",
    "StaticScreenDetectionOnOff", "StaticScreenDetectionStartingIn", "StaticScreenDetectionTimeRequired",
    "StaticScreenDetectionReducingLevel", "MultiIconDetectionOnOff", "MultiIconDetectionReducingLevel",
    "MultiLogoDetectionOnOff", "MultiLogoDetectionReducingLevel", "TaskbarDetectionOnOff",
    "TaskbarDetectionReducingLevel", "BoundaryDetectionOnOff", "BoundaryDetectionReducingLevel",
    "VSplitDetectionOnOff", "VSplitterReducingLevel", "AutoDimControlOnOff", "AutoDimStartingSpeed",
    "AutoDimReducingSpeed", "AutoDimReducingLevel", "PixelShift", "ProtectNotice",
)
PICTURE_MODES = {"CreatorMode": tuple(SDR_PRESETS), "HDRMode": tuple(HDR_PRESETS)}
CREATOR_SLOTS = (0, 1, 8, 9, 10, 11, 12, 13, 14, 7)
PRESET_FIELDS = ("DisplayHDR", *MODE_FIELDS, "AudioVolume", "AudioMute", "ScreenSize", "FlickerReduction",
                 "DualGamutViewOnOff", "DualGamutViewLeft", "DualGamutViewRight")


def mode_field(handle):
    status = query(handle, CATALOG["HDR"].encode("ascii"))
    if status not in ("000", "001"):
        raise OSError("The monitor did not report an SDR or HDR signal.")
    return "HDRMode" if status == "001" else "CreatorMode"


def capture_mode(handle):
    require_target_display()
    field = mode_field(handle)
    values = decode(settings_report(handle))
    profile = mode_profile(field, values)
    mode_parts(profile)
    return profile


def picture_profiles(field, current):
    active = mode_profile(field, current)
    _, active_slot, _ = mode_parts(active)
    result = []
    for selector, slots in (("CreatorMode", CREATOR_SLOTS), ("HDRMode", range(len(HDR_PRESETS)))):
        for slot in slots:
            if selector == field and slot == active_slot:
                result.append(dict(profile=active, source="current"))
                continue
            try:
                saved = saved_picture_profile(selector, slot)
            except (OSError, ValueError):
                result.append(dict(profile=mode_profile(selector, {selector: slot}), source="unavailable"))
                continue
            if saved is not None:
                result.append(dict(profile=saved, source="saved"))
                continue
            defaults = preset_defaults(PICTURE_MODES[selector][slot])
            result.append(dict(profile=mode_profile(selector, defaults), source="defaults"))
    return result


def saved_picture_profile(field, mode):
    destination = picture_mode_directory() / f"{field}-{mode}.json"
    try:
        profile = json.loads(destination.read_text(encoding="utf-8"))
    except FileNotFoundError:
        return None
    stored_field, stored_mode, _ = mode_parts(profile)
    if (stored_field, stored_mode) != (field, mode):
        raise ValueError("The local picture preset is stored under a different mode.")
    return profile


def mode_profile(field, values):
    profile = dict(format="monitor-mode-v1", mode={field: values[field]},
                   settings={key: value for key in MODE_FIELDS
                             if (value := values.get(key)) is not None and 0 <= value <= 206})
    return profile


def named_preset(field, current):
    settings = {}
    for key in PRESET_FIELDS:
        value = current.get(key)
        low, high = LIMITS[key]
        if value is not None and low <= value <= high and (key != "DisplayHDR" or field == "HDRMode"):
            settings[key] = value
    preset = dict(format="monitor-preset-v1", mode={field: current[field]}, settings=settings)
    mode_parts(preset)
    return preset


def mode_parts(profile):
    if not isinstance(profile, dict) or profile.get("format") not in ("monitor-mode-v1", "monitor-preset-v1"):
        raise ValueError("Expected a saved monitor mode.")
    part = profile.get("mode")
    if not isinstance(part, dict) or len(part) != 1:
        raise ValueError("The profile requires one SDR or HDR mode selector.")
    (field, mode), = part.items()
    if type(mode) is not int or not 0 <= mode < len(PICTURE_MODES.get(field, ())):
        raise ValueError("Unsupported monitor mode in profile.")
    values = profile.get("settings")
    if not isinstance(values, dict) or not values:
        raise ValueError("The profile has no saved monitor settings.")
    named = profile["format"] == "monitor-preset-v1"
    fields = PRESET_FIELDS if named else MODE_FIELDS
    for key, value in values.items():
        low, high = LIMITS.get(key, (0, 206)) if named else (0, 206)
        if key not in fields or key == "DisplayHDR" and field != "HDRMode" or type(value) is not int or not low <= value <= high:
            raise ValueError(f"Invalid saved value for {key}.")
    return field, mode, values


def apply_mode(handle, profile):
    field, mode, values = mode_parts(profile)
    require_target_display()
    if mode_field(handle) != field:
        raise ValueError("The saved profile requires a different SDR or HDR signal.")
    fields = PRESET_FIELDS if profile["format"] == "monitor-preset-v1" else MODE_FIELDS
    return apply_mode_values(handle, field, mode, values, settings_report(handle), fields)


def select_picture_mode(handle, selection):
    if not isinstance(selection, dict) or len(selection) != 1:
        raise ValueError("Choose one picture mode.")
    (field, mode), = selection.items()
    names = PICTURE_MODES.get(field, ())
    if type(mode) is not int or not 0 <= mode < len(names) or field == "CreatorMode" and mode not in CREATOR_SLOTS:
        raise ValueError("Unsupported picture mode.")
    require_target_display()
    if mode_field(handle) != field:
        raise ValueError("The input signal changed. Refresh to see the available picture modes.")
    before = settings_report(handle)
    current = decode(before)
    active = current[field]
    if active == mode:
        return current
    if active is None or not 0 <= active < len(names):
        raise OSError("The monitor did not report its current picture mode.")

    directory = picture_mode_directory()
    saved = saved_picture_profile(field, mode)
    if saved is None:
        values = {key: value for key, value in preset_defaults(names[mode]).items() if key != field}
    else:
        values = saved["settings"]

    profile = mode_profile(field, current)
    if profile["settings"]:
        directory.mkdir(parents=True, exist_ok=True)
        previous = directory / f"{field}-{active}.json"
        temporary = previous.with_suffix(".tmp")
        temporary.write_text(json.dumps(profile, indent=2), encoding="utf-8")
        temporary.replace(previous)
    return apply_mode_values(handle, field, mode, values, before)


def apply_mode_values(handle, field, mode, values, before, fields=MODE_FIELDS):
    current = decode(before)
    if current[field] == mode and all(current[key] == value for key, value in values.items()):
        return current
    if current[field] != mode:
        time.sleep(0.2)
        feature_exchange(handle, write_report(before, {field: mode}))
        if field == "HDRMode":
            time.sleep(6.5)
        before = settings_report(handle)
        current = decode(before)
        if current[field] != mode:
            raise OSError("The monitor did not confirm the target picture mode.")

    requested = {key: values[key] for key in fields if key in values and
                 (field != "HDRMode" or key not in ("Contrast", "ColorTemp",
                                                   "ColorTempCusR", "ColorTempCusG", "ColorTempCusB")
                  or current["Contrast" if key == "Contrast" else "ColorTemp"] is not None)}
    if not requested:
        return current
    time.sleep(0.2)
    feature_exchange(handle, write_report(before, requested))
    time.sleep(0.4)
    for _ in range(5):
        actual = decode(settings_report(handle))
        if actual[field] == mode and all(actual[key] == value for key, value in requested.items()):
            return actual
        time.sleep(0.2)
    differences = [key for key, value in requested.items() if actual[key] != value]
    raise OSError("Monitor mode changed, but the saved profile did not fully read back: " +
                  ", ".join(differences or [field]))
