import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from zipfile import ZipFile

spec = importlib.util.spec_from_file_location("package_release", Path(__file__).with_name("package-release.py"))
packaging = importlib.util.module_from_spec(spec)
spec.loader.exec_module(packaging)


class ReleasePackaging(unittest.TestCase):
    def test_independent_archives_and_playtest_ownership(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            toolkit = root / "tools"
            sdk = root / "sdk"
            metadata = {"vertex": "a" * 40, "vsdk": "b" * 40, "dirty": False, "runtimes": packaging.RUNTIMES,
                        "vertexReleaseOrder": 214, "vertexReleasedAt": 1750000000}

            def write(path, data):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(json.dumps(data) if isinstance(data, dict) else data, encoding="utf-8")

            write(toolkit / "LICENSE.txt", "license")
            write(toolkit / "toolchain.json", metadata)
            for runtime in packaging.RUNTIMES:
                launcher = "Vellocet Central.exe" if runtime == "win-x64" else "Vellocet Central.app/Contents/MacOS/Vellocet Central"
                write(toolkit / "Launcher" / runtime / launcher, "launcher")
                executable = "Vertex.exe" if runtime == "win-x64" else "Vertex.app/Contents/MacOS/Vertex"
                write(toolkit / "Editor" / runtime / executable, "editor")
            game = {"id": "com.vellocet.grimwar", "version": "1"}
            write(sdk / "toolchain.json", dict(metadata, **{game["id"]: "c" * 40}))
            write(sdk / "Grimwar.vertexsdk", {"formatVersion": 1, "game": dict(game, path="Authoring/Grimwar.vertexgame"),
                                            "compilerProject": "Compiler", "compilerInputs": "Compiler.inputs.json"})
            write(sdk / "Authoring/Grimwar.vertexgame", dict(game, build={"steamAppId": 4617740}))
            write(sdk / "Compiler/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: test")
            write(sdk / "Compiler.inputs.json", {"files": []})
            write(sdk / "Editor/legacy.txt", "bundled editor")

            output = root / "private"
            output.mkdir()
            base = "https://central.vellocetsoftware.com/central/download"
            rows = packaging.extension_packages(toolkit, sdk, output, base)
            self.assertEqual({p["runtime"] for p in rows}, set(packaging.RUNTIMES))
            self.assertEqual({p["id"] for p in rows}, {"grimwar-playtest"})
            self.assertEqual({p["vertexMinReleaseOrder"] for p in rows}, {214})
            self.assertEqual(len(list(output.iterdir())), 1)
            archive = next(output.iterdir())
            self.assertEqual(packaging.digest(archive), rows[0]["sha256"])
            with ZipFile(archive) as contents:
                self.assertIn("Grimwar.vertexsdk", contents.namelist())
                self.assertNotIn("Editor/legacy.txt", contents.namelist())
                self.assertEqual(sum(entry.file_size for entry in contents.infolist()), rows[0]["unpackedBytes"])
            for runtime in packaging.RUNTIMES:
                _, row = packaging.vertex_package(toolkit / "Editor" / runtime, runtime, output,
                    toolkit / "LICENSE.txt", metadata, base)
                self.assertEqual((row["id"], row["runtime"], row["releaseOrder"]), ("vertex", runtime, 214))
            (sdk / "developer-source.json").write_text("{}")
            with self.assertRaisesRegex(ValueError, "Developer"):
                packaging.extension_packages(toolkit, sdk, output, base)
