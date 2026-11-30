#!/usr/bin/env python3
"""Package a qualified editor or game extension for the Central release catalog."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
from urllib.parse import urlsplit
from zipfile import ZIP_DEFLATED, ZipFile

RUNTIMES = ("win-x64", "osx-arm64")
PRODUCTS = {
    ("com.vellocet.aneurism-iv", 2773280): ("aneurism-iv", "ANEURISM IV SDK"),
    ("com.vellocet.grimwar", 4219460): ("grimwar", "Grimwar SDK"),
    ("com.vellocet.grimwar", 4617740): ("grimwar-playtest", "Grimwar SDK"),
}


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write(path, value):
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")


def digest(path):
    sha256 = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            sha256.update(chunk)
    return sha256.hexdigest()


def require_revision(value):
    if not isinstance(value, str) or not re.fullmatch("[0-9a-f]{40}", value):
        raise ValueError("A clean source revision is required.")
    return value


def destination_url(value):
    url = urlsplit(value)
    if url.scheme != "https" or not url.hostname or url.username or url.password or url.query or url.fragment:
        raise ValueError("Download locations must use HTTPS without credentials or a query.")
    return value.rstrip("/")


def files_under(path, exclusions=()):
    for child in sorted(path.rglob("*")):
        relative = child.relative_to(path)
        if relative.parts[0] in exclusions or child.name == ".DS_Store":
            continue
        if child.is_symlink():
            raise ValueError(f"Symbolic links cannot be published: {child}")
        if child.is_file():
            yield child, relative.as_posix()


def sdk_input(root, toolkit):
    stamp = read(root / "toolchain.json")
    if stamp.get("dirty") or any(stamp.get(key) != toolkit[key] for key in ("vertex", "vsdk")):
        raise ValueError(f"SDK and launcher must use the same clean toolchain: {root}")
    manifests = [*root.glob("*.vxsdk"), *root.glob("Apps/*/*.vxsdk")]
    canonical = {path.with_suffix("") for path in manifests}
    manifests.extend(path for path in (*root.glob("*.vertexsdk"), *root.glob("Apps/*/*.vertexsdk"))
                     if path.with_suffix("") not in canonical)
    if len(manifests) != 1:
        raise ValueError(f"Expected one public SDK in {root}")
    path = manifests[0]
    install = read(path)
    game_path = PurePosixPath(install["game"]["path"])
    if (install.get("editorProject") or install.get("projectRoot") or install.get("formatVersion") != 1
            or install.get("compilerProject") != "Compiler" or install.get("compilerInputs") != "Compiler.inputs.json"
            or game_path.is_absolute() or ".." in game_path.parts or "\\" in str(game_path)
            or game_path.parts[0] != "Authoring"):
        raise ValueError(f"Expected an isolated public SDK: {path}")
    game = read(path.parent / game_path)
    if any(game[key] != install["game"][key] for key in ("id", "version")):
        raise ValueError(f"SDK and authoring profile disagree: {path}")
    app_id = game["build"]["steamAppId"]
    if (game["id"], app_id) not in PRODUCTS:
        raise ValueError(f"Unknown game and Steam distribution in {path}")
    require_revision(stamp.get(game["id"]))
    for required in ("Compiler.inputs.json", "Compiler/ProjectSettings/ProjectVersion.txt"):
        if not (path.parent / required).is_file():
            raise ValueError(f"Public SDK is missing {required}: {path}")
    if (path.parent / "developer-source.json").exists():
        raise ValueError(f"Developer compiler metadata cannot be published: {path}")
    return path, *PRODUCTS[(game["id"], app_id)], app_id, stamp[game["id"]]


def archive(source, output, prefix, license_file):
    zip_path = output / (prefix + ".zip")
    unpacked = 0
    with ZipFile(zip_path, "w", compression=ZIP_DEFLATED, compresslevel=3) as destination:
        seen = set()
        for path, name in source:
            if name.casefold() in seen:
                raise ValueError(f"Conflicting archive paths: {name}")
            seen.add(name.casefold())
            destination.write(path, name)
            unpacked += path.stat().st_size
        if "license.txt" not in seen:
            destination.write(license_file, "LICENSE.txt")
            unpacked += license_file.stat().st_size
    sha = digest(zip_path)
    immutable_path = output / f"{prefix}-{sha}.zip"
    zip_path.rename(immutable_path)
    return immutable_path, {"sha256": sha, "bytes": immutable_path.stat().st_size, "unpackedBytes": unpacked}


def vertex_package(editor, runtime, output, license_file, metadata, base):
    executable = "Vertex.exe" if runtime == "win-x64" else "Vertex.app/Contents/MacOS/Vertex"
    if not (editor / executable).is_file():
        raise ValueError(f"Missing Vertex executable for {runtime}")
    zip_path, info = archive(files_under(editor), output, f"vertex-{runtime}", license_file)
    return zip_path, {
        "id": "vertex", "name": "Vertex", "version": require_revision(metadata["vertex"]), "runtime": runtime,
        "vertexSdkApi": 1, "releaseOrder": metadata["vertexReleaseOrder"], "releasedAt": metadata["vertexReleasedAt"],
        "download": f"{base}/{zip_path.name}", "browserDownload": True, **info,
    }


def extension_packages(toolkit, sdk, output, base):
    metadata = read(toolkit / "toolchain.json")
    if metadata.get("dirty") is not False or set(metadata["runtimes"]) != set(RUNTIMES):
        raise ValueError("Publish an extension from clean, qualified tools for both platforms.")
    version = require_revision(metadata["vertex"])
    require_revision(metadata["vsdk"])
    order = metadata["vertexReleaseOrder"]
    if type(order) is not int or order <= 0:
        raise ValueError("The SDK requires the Vertex build's source release order.")
    path, product, name, _, revision = sdk_input(sdk, metadata)
    license_file = path.parent / "LICENSE.txt"
    zip_path, info = archive(files_under(path.parent, exclusions=("Editor", "Apps", "Launcher", "Libraries", "toolchain.json")),
                             output, product, license_file if license_file.is_file() else toolkit / "LICENSE.txt")
    return [{"id": product, "name": name, "version": revision, "runtime": runtime, "download": f"{base}/{zip_path.name}",
             "browserDownload": True, "sdkManifest": path.name, "vertexVersion": version, "vertexSdkApi": 1,
             "vertexMinReleaseOrder": order, **info} for runtime in RUNTIMES]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--extension-only", action="store_true")
    mode.add_argument("--vertex-only", type=Path)
    parser.add_argument("--toolkit", type=Path)
    parser.add_argument("--sdk", type=Path)
    parser.add_argument("--private-download-base", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.extension_only != bool(args.sdk and args.toolkit) or (args.vertex_only and (args.sdk or args.toolkit)):
        parser.error("Supply --toolkit and --sdk together for an extension release.")
    output = args.output / "private"
    output.mkdir(parents=True)
    base = destination_url(args.private_download_base)
    if args.extension_only:
        rows = extension_packages(args.toolkit, args.sdk, output, base)
    else:
        root = args.vertex_only
        source = read(root / "vertex-build.json")
        if source.get("dirty") is not False or set(source["runtimes"]) != set(RUNTIMES):
            raise ValueError("Independent Vertex releases require clean platform builds.")
        meta = {"vertex": source["revision"], "vertexReleaseOrder": source["releaseOrder"], "vertexReleasedAt": source["releasedAt"]}
        if any(type(n) is not int or n <= 0 for n in (meta["vertexReleaseOrder"], meta["vertexReleasedAt"])):
            raise ValueError("Invalid source release order")
        rows = [vertex_package(root / "Editor" / rid, rid, output, root / "LICENSE.txt", meta, base)[1] for rid in RUNTIMES]
    write(args.output / "central-library.json", {"formatVersion": 1, "packages": rows})


if __name__ == "__main__":
    main()
