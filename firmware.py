import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import time


MODEL_INDEX = 150
MODEL_MARKER = bytes.fromhex("55 aa 66 99") + b"UART"
VERSION_MARKER = bytes.fromhex("55 aa 66 99") + b"FWVER"
REVISION_2_HEADER = 0xF800


def record_after(image, marker, size):
    position = image.find(marker)
    if position == -1:
        raise ValueError("The firmware metadata marker is missing.")
    start = position + len(marker)
    value = image[start:start + size]
    if len(value) != size:
        raise ValueError("The firmware metadata is truncated.")
    return value


def inspect_image(image, revision):
    if revision in (0, 1):
        model = record_after(image, MODEL_MARKER, 1)[0]
        version = record_after(image, VERSION_MARKER, 2)
    elif revision == 2:
        directory = image[REVISION_2_HEADER:REVISION_2_HEADER + 512]
        if len(directory) < 3:
            raise ValueError("The revision-2 metadata is truncated.")
        version = directory[:3]
        markers = (index for index, value in enumerate(directory) if value == 255)
        model_position = None
        for _ in range(4):
            model_position = next(markers, None)
            if model_position is None:
                raise ValueError("The revision-2 model marker is missing.")
        position = REVISION_2_HEADER + model_position + 1
        if position >= len(image):
            raise ValueError("The revision-2 model byte is missing.")
        model = image[position]
    else:
        raise ValueError("Unsupported scaler hardware revision.")
    return {
        "model_index": model, "matches_341qpxw14g": model == MODEL_INDEX,
        "version_bytes": version.hex(" "), "bytes": len(image),
        "sha256": hashlib.sha256(image).hexdigest(),
    }


def probe_identity(handle):
    import _winapi
    from msi_usb import finish

    def request(command, fill):
        report = bytes((1, command)) + bytes((fill,)) * 62
        write, _ = _winapi.WriteFile(handle, report, True)
        if finish(write, 1500) != 64:
            raise OSError("Incomplete firmware identity request.")
        read, _ = _winapi.ReadFile(handle, 64, True)
        length = finish(read, 1500)
        response = bytes(read.getbuffer())[:length]
        if len(response) != 64 or response[:2] != b"\x01\x5a":
            raise OSError("Unexpected scaler identity reply.")
        return response

    mcu = int.from_bytes(request(0xB4, 0)[2:6], "little")
    revision = request(0xB0, 255)[14]
    if not mcu or revision not in (0, 1, 2):
        raise ValueError("The monitor did not return a supported scaler identity.")
    return mcu, revision


def inspect_for_connected_monitor(image):
    from controls import require_target_display
    from msi_usb import open_monitor

    require_target_display()
    with open_monitor() as handle:
        _, revision = probe_identity(handle)
    return {"revision": revision} | inspect_image(image, revision)


def programmer_args(executable, image):
    return [str(executable), "--ispdiff", "--fw", str(image), "--newboot", "--comm", "23"]


def prepare_programmer(source, stage, image, mcu, revision):
    tool_file = "WinISPTool.exe"
    candidate = source / tool_file
    if not candidate.is_file() or not (source / "IspSetting.ini").is_file():
        raise ValueError("Choose the original CpIspTool directory from the vendor updater.")
    scratch_tool = stage / "CpIspTool"
    shutil.copytree(source, scratch_tool, ignore=shutil.ignore_patterns(
        "IspProg.txt", "IspResult.txt", "IspLog.txt", "IspMonitorDevice.txt"))
    (scratch_tool / "IspMonitorDevice.txt").write_bytes(
        f"[DeviceInfo]\r\nID=0x{mcu:02X}\r\nHWVersion=0x{revision:02X}".encode("ascii"))
    input_path = stage / "image.bin"
    input_path.write_bytes(image)
    return scratch_tool, input_path


def result_code(value):
    _, separator, code = value.partition(":")
    if not separator:
        raise ValueError("Missing result code from the native programmer.")
    try:
        return int(code.strip(), 16)
    except ValueError as error:
        raise ValueError("Malformed result code from the native programmer.") from error


def verify_realtek_programmer(executable):
    check = (
        "$ErrorActionPreference='Stop'; "
        "try { $sig=Get-AuthenticodeSignature -LiteralPath $env:OPEN_MONITOR_ISP_EXE } catch { exit 2 }; "
        "if ($sig.Status -ne 'Valid' -or "
        "$sig.SignerCertificate.GetNameInfo('SimpleName',$false) -ne 'Realtek Semiconductor Corp.') { exit 1 }; "
        "exit 0"
    )
    env = dict(os.environ, OPEN_MONITOR_ISP_EXE=str(executable))
    env.pop("PSModulePath", None)
    windows_shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    for shell in (str(windows_shell), shutil.which("pwsh.exe")):
        if not shell:
            continue
        result = subprocess.run([shell, "-NoProfile", "-NonInteractive", "-Command", check],
                                env=env, capture_output=True, timeout=30,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        if result.returncode == 0:
            return
        if result.returncode == 1:
            break
    raise ValueError("The scaler programmer's Realtek signature could not be verified.")


def program_image(image, source):
    from controls import require_target_display
    from msi_usb import monitor_lock, open_monitor

    with monitor_lock():
        require_target_display()
        with open_monitor() as handle:
            mcu, revision = probe_identity(handle)
        metadata = inspect_image(image, revision)
        if not metadata["matches_341qpxw14g"]:
            raise ValueError("The image targets a different monitor.")

        stage = Path(tempfile.mkdtemp(prefix="monitor-isp-"))
        scratch_tool, input_path = prepare_programmer(source, stage, image, mcu, revision)
        executable = scratch_tool / "WinISPTool.exe"
        verify_realtek_programmer(executable)
        print(f"Programmer workspace {stage}", flush=True)
        with subprocess.Popen(programmer_args(executable, input_path), cwd=stage,
                              creationflags=subprocess.CREATE_NO_WINDOW) as program:
            progress = None
            while program.poll() is None:
                try:
                    time.sleep(0.5)
                except KeyboardInterrupt:
                    print("The programmer is still running.", flush=True)
                try:
                    value = int((scratch_tool / "IspProg.txt").read_text().partition("=")[2])
                except (OSError, UnicodeError, ValueError):
                    continue
                if value != progress and 0 <= value <= 100:
                    print(f"{value}%", flush=True)
                    progress = value
        time.sleep(5)
        code = result_code((scratch_tool / "IspResult.txt").read_text())
        if code or program.returncode:
            raise OSError(f"The programmer returned result 0x{code:X} and process code {program.returncode}.")
    print("The native programmer reported success. Verify the running firmware version after reconnecting.")


def main():
    parser = argparse.ArgumentParser(description='Inspect or program a supplied PRO MAX 341QPXW14G firmware image.')
    parser.add_argument("image", type=Path)
    parser.add_argument("--revision", type=int, choices=(0, 1, 2),
                        help="scaler hardware revision, independent of the firmware version")
    parser.add_argument("--program", type=Path, metavar="CPISPTOOL",
                        help="program the supplied image with the original signed scaler engine")
    parser.add_argument("--probe", action="store_true", help="inspect the image for the connected monitor")
    parser.add_argument("--sha256", help="require this image digest before programming")
    args = parser.parse_args()
    if sum((args.revision is not None, args.program is not None, args.probe)) != 1:
        parser.error("Supply one of --revision, --probe or --program.")
    if args.sha256 and args.program is None:
        parser.error("--sha256 is used with --program.")
    try:
        image = args.image.read_bytes()
        if args.program is not None:
            if args.sha256 and hashlib.sha256(image).hexdigest() != args.sha256.lower():
                raise ValueError("The firmware file changed after inspection.")
            program_image(image, args.program.resolve())
            return
        result = inspect_for_connected_monitor(image) if args.probe else inspect_image(image, args.revision)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        parser.exit(1, f"{error}\n")
    print(json.dumps(result, indent=2))
    if not result["matches_341qpxw14g"]:
        parser.exit(2, "Image model differs from the PRO MAX 341QPXW14G.\n")


if __name__ == "__main__":
    main()
