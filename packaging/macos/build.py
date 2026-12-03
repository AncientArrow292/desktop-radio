import argparse
import os
from pathlib import Path
import plistlib
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile


ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "src" / "GtaRadio.Mac" / "GtaRadio.Mac.csproj"
EXECUTABLE = "GtaRadio.Mac"
VERSION = "0.2.0"
MACH_O_CPU = {"osx-arm64": 0x0100000C, "osx-x64": 0x01000007}


def dotnet_path():
    installed = shutil.which("dotnet")
    if installed:
        return installed
    if os.name == "nt":
        fallback = Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "dotnet" / "dotnet.exe"
        if fallback.is_file():
            return str(fallback)
    raise SystemExit("Install the .NET 8 SDK and add it to PATH.")


def verify_app_host(host, runtime):
    with host.open("rb") as stream:
        magic, cpu_type = struct.unpack("<II", stream.read(8))
    if magic != 0xFEEDFACF or cpu_type != MACH_O_CPU[runtime]:
        raise RuntimeError(f"Expected a Mach-O app host for {runtime}.")


def archive_app(app, destination):
    if sys.platform == "darwin":
        subprocess.run(["ditto", "-c", "-k", "--keepParent", app, destination], check=True)
        return

    with zipfile.ZipFile(destination, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(app.rglob("*")):
            if path.is_file():
                info = zipfile.ZipInfo.from_file(path, path.relative_to(app.parent).as_posix())
                info.create_system = 3
                mode = 0o755 if path.name in {EXECUTABLE, "createdump"} else 0o644
                info.external_attr = (0o100000 | mode) << 16
                archive.writestr(info, path.read_bytes(), compress_type=zipfile.ZIP_DEFLATED)


def build(runtime, output):
    output.mkdir(parents=True, exist_ok=True)
    destination = output / f"Desktop-Radio-{VERSION}-{runtime}.zip"
    if destination.exists():
        raise SystemExit(f"Choose a different output folder. {destination.name} already exists.")

    with tempfile.TemporaryDirectory(prefix="desktop-radio-") as staging:
        app = Path(staging) / "Desktop Radio.app"
        contents = app / "Contents"
        native = contents / "MacOS"
        subprocess.run(
            [dotnet_path(), "publish", PROJECT, "-c", "Release", "-r", runtime,
             "--self-contained", "true", "-o", native, f"-p:Version={VERSION}"],
            check=True,
        )

        host = native / EXECUTABLE
        verify_app_host(host, runtime)
        host.chmod(0o755)
        (contents / "Resources").mkdir()
        shutil.move(native / "data", contents / "Resources" / "data")
        info = {
            "CFBundleDevelopmentRegion": "en",
            "CFBundleDisplayName": "Desktop Radio",
            "CFBundleExecutable": EXECUTABLE,
            "CFBundleIdentifier": "com.ancientarrow292.desktopradio",
            "CFBundleName": "Desktop Radio",
            "CFBundlePackageType": "APPL",
            "CFBundleShortVersionString": VERSION,
            "CFBundleVersion": VERSION,
            "LSUIElement": True,
        }
        with (contents / "Info.plist").open("wb") as stream:
            plistlib.dump(info, stream)

        if sys.platform == "darwin":
            subprocess.run(["plutil", "-lint", contents / "Info.plist"], check=True)
            subprocess.run(["codesign", "--force", "--deep", "--sign", "-", app], check=True)
            subprocess.run(["codesign", "--verify", "--deep", "--strict", app], check=True)
        archive_app(app, destination)
    print(destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Package a Desktop Radio macOS preview.")
    parser.add_argument("runtime", choices=MACH_O_CPU)
    parser.add_argument("--output", type=Path, default=ROOT / "artifacts" / "macos" / VERSION)
    args = parser.parse_args()
    build(args.runtime, args.output.resolve())
