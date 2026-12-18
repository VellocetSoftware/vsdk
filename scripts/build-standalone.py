"""Build the standalone installers and full-package updates on the Mac builder."""
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
APP = "Vellocet Central"
ID = "Vellocet.Central"


def run(*args):
    subprocess.run(args, cwd=ROOT, check=True)


def build(version):
    if not re.fullmatch(r"1[.]0[.][1-9][0-9]*", version):
        raise ValueError("Expected a TeamCity release version")
    output = ROOT / "artifacts/standalone"
    if output.exists():
        shutil.rmtree(output)
    output.mkdir(parents=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "artifacts") as work:
        work = Path(work)
        run("dotnet", "tool", "install", "vpk", "--tool-path", work, "--version", "1.2.161")
        for runtime in ("osx-arm64", "win-x64"):
            windows = runtime == "win-x64"
            os_name = "win" if windows else "osx"
            suffix = ".exe" if windows else ""
            folder = work / runtime
            run("dotnet", "publish", "src/Vellocet.Central", "-c", "Release", "-r", runtime,
                "--self-contained", "true", "-p:Standalone=true", "-p:DebugType=None",
                "-p:Version=" + version, "-p:PublishSingleFile=true", "-o", folder)
            (folder / (ID + suffix)).rename(folder / (APP + suffix))
            if windows:
                shutil.copy2(ROOT / "LICENSE.txt", folder)
                shutil.copy2(ROOT / "vendor/velopack/LICENSE.txt", folder / "Velopack-LICENSE.txt")
            icon = "src/Vellocet.Central/Assets/vellocet-logo." + ("ico" if windows else "icns")
            options = ["--shortcuts", "StartMenuRoot"] if windows else [
                "--bundleId", "com.vellocet.central.standalone", "--signAppIdentity", "-"]
            run(work / "vpk", "[" + os_name + "]", "pack", "--packId", ID, "--packTitle", APP,
                "--packAuthors", "Vellocet Corporation", "--packVersion", version, "--runtime", runtime,
                "--packDir", folder, "--mainExe", APP + suffix, "--icon", icon, "--outputDir", output,
                "--delta", "None", *options)
            feed = json.loads((output / ("releases." + os_name + ".json")).read_bytes())
            asset, = feed["Assets"]
            if asset["Version"] != version or asset["PackageId"] != ID:
                raise ValueError("Unexpected standalone package")
            if not windows:
                app = work / (APP + ".app")
                portable = output / (ID + "-osx-Portable.zip")
                run("ditto", "-x", "-k", portable, work)
                run("codesign", "--verify", "--deep", "--strict", app)
                run(app / "Contents/MacOS" / APP, "--check-standalone")
                with ZipFile(portable, "a") as archive:
                    archive.write(ROOT / "LICENSE.txt", "LICENSE.txt")
                    archive.write(ROOT / "vendor/velopack/LICENSE.txt", "Velopack-LICENSE.txt")
                portable.rename(output / "Vellocet-Central-Mac.zip")
    (output / "Vellocet.Central-win-Setup.exe").rename(output / "Vellocet-Central-Setup.exe")
    (output / "Vellocet.Central-win-Portable.zip").replace(output.parent / "windows-check.zip")
    files = {}
    for file in output.iterdir():
        if file.suffix not in (".zip", ".exe", ".nupkg") and not file.name.startswith("releases."):
            file.unlink()
            continue
        files[file.name] = {"size": file.stat().st_size, "sha256": hashlib.sha256(file.read_bytes()).hexdigest()}
    (output / "files.json").write_text(json.dumps(files))


if __name__ == "__main__":
    build(sys.argv[1])
