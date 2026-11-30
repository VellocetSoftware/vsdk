#!/usr/bin/env python3
"""Split validated SDK build outputs into the launcher depot and independent downloads."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import tempfile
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


def vertex_package(editor, runtime, output, license_file, metadata, base, protected):
    executable = "Vertex.exe" if runtime == "win-x64" else "Vertex.app/Contents/MacOS/Vertex"
    if not (editor / executable).is_file():
        raise ValueError(f"Missing Vertex executable for {runtime}")
    zip_path, info = archive(files_under(editor), output, f"vertex-{runtime}", license_file)
    return zip_path, {
        "id": "vertex", "name": "Vertex", "version": require_revision(metadata["vertex"]), "runtime": runtime,
        "vertexSdkApi": 1, "releaseOrder": metadata["vertexReleaseOrder"], "releasedAt": metadata["vertexReleasedAt"],
        "download": f"{base}/{zip_path.name}", "browserDownload": protected, **info,
    }


def release(toolkit_path, sdk_paths, private_base, public_vertex_base, output, key_packages=(), extension_only=False):
    metadata = read(toolkit_path / "toolchain.json")
    if metadata.get("dirty") is not False or set(metadata["runtimes"]) != set(RUNTIMES):
        raise ValueError("Use a clean toolkit that covers all Central platforms.")
    vertex_version = require_revision(metadata["vertex"])
    vertex_order = metadata.get("vertexReleaseOrder")
    vertex_released_at = metadata.get("vertexReleasedAt")
    if any(type(value) is not int or value <= 0 for value in (vertex_order, vertex_released_at)):
        raise ValueError("Build Vertex and the SDK toolkit with source release metadata before packaging downloads.")
    require_revision(metadata["vsdk"])
    inputs = [sdk_input(path, metadata) for path in sdk_paths]
    ids = [package_id for _, package_id, _, _, _ in inputs]
    if len(ids) != len(set(ids)):
        raise ValueError("Supply one SDK per game and Steam distribution.")
    if not inputs:
        raise ValueError("Supply the public SDK for this launcher’s audience.")
    private_base = destination_url(private_base)
    public_vertex_base = destination_url(public_vertex_base) if public_vertex_base else None
    key_packages = set(key_packages)
    private_ids = set(ids) | ({"vertex"} if not public_vertex_base else set())
    if key_packages - private_ids:
        raise ValueError("Key access requires a private package included in this release.")
    license_file = toolkit_path / "LICENSE.txt"
    output.parent.mkdir(parents=True, exist_ok=True)
    if output.exists():
        raise FileExistsError(f"Choose a new release output directory: {output}")

    with tempfile.TemporaryDirectory(prefix="central-release-", dir=output.parent) as temporary:
        stage = Path(temporary) / "release"
        steam = stage / "launcher"
        private = stage / "private"
        public = stage / "public"
        private.mkdir(parents=True)
        public.mkdir()
        steam.mkdir()
        shutil.copy2(license_file, steam / "LICENSE.txt")
        packages = []
        private_downloads = []

        def add_policy(package_id, zip_path, app_ids):
            policy = {"fileName": zip_path.name, "appIds": app_ids}
            if package_id in key_packages:
                policy["keyProduct"] = package_id
            private_downloads.append(policy)

        for runtime in (() if extension_only else RUNTIMES):
            launcher = toolkit_path / "Launcher" / runtime
            central = "Vellocet Central.exe" if runtime == "win-x64" else "Vellocet Central.app/Contents/MacOS/Vellocet Central"
            if not (launcher / central).is_file():
                raise ValueError(f"Missing Central executable for {runtime}")
            shutil.copytree(launcher, steam / "Launcher" / runtime)
            zip_path, record = vertex_package(toolkit_path / "Editor" / runtime, runtime,
                public if public_vertex_base else private, license_file, metadata, public_vertex_base or private_base,
                not public_vertex_base)
            packages.append(record)
            if not public_vertex_base:
                add_policy("vertex", zip_path, sorted({entry[3] for entry in inputs}))

        for path, package_id, name, app_id, version in inputs:
            zip_path, archive_info = archive(files_under(
                path.parent, exclusions=("Editor", "Apps", "Launcher", "Libraries", "toolchain.json")),
                private, package_id, path.parent / "LICENSE.txt" if (path.parent / "LICENSE.txt").is_file() else license_file)
            add_policy(package_id, zip_path, [app_id])
            for runtime in RUNTIMES:
                packages.append({
                    "id": package_id, "name": name, "version": version, "runtime": runtime,
                    "download": f"{private_base}/{zip_path.name}", "browserDownload": True,
                    "sdkManifest": path.name, "vertexVersion": vertex_version, "vertexSdkApi": 1, "vertexMinReleaseOrder": vertex_order, **archive_info,
                })

        write(steam / "central-library.json", {"formatVersion": 1, "startupUpdates": True, "packages": packages})
        write(stage / "private-downloads.json", {"packages": private_downloads})
        stage.rename(output)



def merge_catalogs(paths, private_base):
    """Assemble one catalog from independently validated release artifacts."""
    base = destination_url(private_base)
    packages = {}
    for path in paths:
        catalog = read(path)
        if catalog.get("formatVersion") != 1 or catalog.get("startupUpdates") is not True:
            raise ValueError(f"Expected a Central release catalog: {path}")
        for record in catalog["packages"]:
            package = dict(record)
            runtime = package["runtime"]
            if runtime == "osx-x64":
                continue
            package_id = package["id"]
            if runtime not in RUNTIMES or not re.fullmatch("[a-z][a-z0-9-]{0,47}", package_id):
                raise ValueError(f"Invalid package identifier or runtime in {path}")
            digest = package["sha256"]
            if not re.fullmatch("[a-f0-9]{64}", digest) or any(
                    type(package[key]) is not int or package[key] <= 0 for key in ("bytes", "unpackedBytes")):
                raise ValueError(f"Invalid archive metadata for {package_id}")
            package["download"] = destination_url(package["download"])
            if package["browserDownload"]:
                filename = PurePosixPath(urlsplit(package["download"]).path).name
                if not re.fullmatch(r"[a-z0-9-]+-" + digest + r"[.]zip", filename):
                    raise ValueError(f"Protected archive does not match its checksum for {package_id}")
                package["download"] = base + "/" + filename
            key = package_id, runtime
            if packages.setdefault(key, package) != package:
                raise ValueError(f"Conflicting releases for {package_id} on {runtime}")
    if not packages:
        raise ValueError("Supply at least one nonempty release catalog.")
    for (package_id, runtime), package in packages.items():
        if package.get("sdkManifest") and package.get("vertexVersion") != packages.get(("vertex", runtime), {}).get("version"):
            raise ValueError(f"{package_id} does not match the published Vertex release on {runtime}")
    return {"formatVersion": 1, "startupUpdates": True, "packages": list(packages.values())}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--toolkit", type=Path)
    parser.add_argument("--extension-only", action="store_true")
    parser.add_argument("--vertex-only", type=Path, help="Independent Vertex SDK artifact directory")
    parser.add_argument("--sdk", type=Path, action="append",
                        help="Public SDK distribution produced with this toolkit. Repeat for additional games.")
    parser.add_argument("--catalog", type=Path, action="append",
                        help="Merge published Central catalogs. Repeat for each release.")
    parser.add_argument("--private-download-base", required=True,
                        help="Protected HTTPS download route ending with /central/download.")
    parser.add_argument("--public-vertex-base",
                        help="HTTPS directory for Vertex archives approved for public distribution.")
    parser.add_argument("--key-package", action="append", default=[],
                        help="Allow Vellocet account keys for a private package ID. Repeat for additional packages.")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.vertex_only:
        root = args.vertex_only
        source = read(root / "vertex-build.json")
        if source.get("dirty") is not False or set(source["runtimes"]) != set(RUNTIMES):
            raise ValueError("Independent Vertex releases require clean platform builds.")
        meta = {"vertex": source["revision"], "vertexReleaseOrder": source["releaseOrder"], "vertexReleasedAt": source["releasedAt"]}
        if any(type(n) is not int or n <= 0 for n in (meta["vertexReleaseOrder"], meta["vertexReleasedAt"])):
            raise ValueError("Invalid source release order")
        output = args.output / "private"
        output.mkdir(parents=True)
        base = destination_url(args.private_download_base)
        rows = [vertex_package(root / "Editor" / rid, rid, output, root / "LICENSE.txt", meta, base, True)[1] for rid in RUNTIMES]
        write(args.output / "central-library.json", {"formatVersion": 1, "packages": rows})
        return
    if args.catalog:
        if args.toolkit or args.sdk or args.public_vertex_base or args.key_package:
            parser.error("Catalog merging takes --catalog, --private-download-base, and an output file.")
        write(args.output, merge_catalogs(args.catalog, args.private_download_base))
        print(f"Shared Central catalog ready at {args.output}")
        return
    if not args.toolkit or not args.sdk:
        parser.error("Supply --toolkit and at least one --sdk to create release files.")
    release(args.toolkit, args.sdk, args.private_download_base, args.public_vertex_base, args.output, args.key_package, args.extension_only)
    print(f"Launcher and independent packages ready in {args.output}")


if __name__ == "__main__":
    main()
