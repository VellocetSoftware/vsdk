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

            output = root / "release"
            packaging.release(toolkit, [sdk], "https://nexus.example/central/download",
                              "https://cdn.example/central/public", output)
            self.assertEqual({p.name for p in (output / "launcher").iterdir()},
                             {"Launcher", "LICENSE.txt", "central-library.json"})
            manifest = packaging.read(output / "launcher/central-library.json")
            self.assertTrue(manifest["startupUpdates"])
            catalog = manifest["packages"]
            self.assertEqual({(p["releaseOrder"], p["releasedAt"]) for p in catalog if p["id"] == "vertex"},
                             {(214, 1750000000)})
            permissions = packaging.read(output / "private-downloads.json")["packages"]
            self.assertEqual([item["appIds"] for item in permissions], [[4617740]])
            self.assertEqual({(p["id"], p["runtime"]) for p in catalog},
                             {(product, runtime) for product in ("vertex", "grimwar-playtest")
                              for runtime in ("win-x64", "osx-arm64")})
            for package in catalog:
                directory = "private" if package["browserDownload"] else "public"
                archive = output / directory / package["download"].rsplit("/", 1)[-1]
                self.assertEqual(packaging.digest(archive), package["sha256"])
                with ZipFile(archive) as opened:
                    self.assertEqual(sum(entry.file_size for entry in opened.infolist()), package["unpackedBytes"])
                    if package["id"] == "grimwar-playtest":
                        self.assertIn("Grimwar.vertexsdk", opened.namelist())
                        self.assertNotIn("Editor/legacy.txt", opened.namelist())
                        self.assertEqual(package["vertexVersion"], metadata["vertex"])

            (sdk / "Grimwar.vertexsdk").rename(sdk / "Grimwar.vxsdk")
            (sdk / "Authoring/Grimwar.vertexgame").rename(sdk / "Authoring/game.json")
            current = packaging.read(sdk / "Grimwar.vxsdk")
            current["game"]["path"] = "Authoring/game.json"
            write(sdk / "Grimwar.vxsdk", current)
            packaging.release(toolkit, [sdk], "https://nexus.example/central/download", None, root / "gated")
            gated_catalog = packaging.read(root / "gated/launcher/central-library.json")["packages"]
            self.assertEqual({(p["releaseOrder"], p["releasedAt"]) for p in gated_catalog if p["id"] == "vertex"},
                             {(214, 1750000000)})
            gated = packaging.read(root / "gated/private-downloads.json")["packages"]
            self.assertEqual(len(gated), 3)
            self.assertTrue(all(package["appIds"] == [4617740] for package in gated))
            self.assertTrue(all("keyProduct" not in package for package in gated))
            packaging.release(toolkit, [sdk], "https://nexus.example/central/download", None, root / "keyed",
                              key_packages=["vertex", "grimwar-playtest"])
            keyed = packaging.read(root / "keyed/private-downloads.json")["packages"]
            self.assertEqual([package["keyProduct"] for package in keyed], ["vertex"] * 2 + ["grimwar-playtest"])
            self.assertTrue(all(package["appIds"] == [4617740] for package in keyed))

            duplicate_catalog = root / "repeat.json"
            old_catalog = packaging.read(root / "gated/launcher/central-library.json")
            old_catalog["packages"].append(dict(old_catalog["packages"][0], runtime="osx-x64"))
            write(duplicate_catalog, old_catalog)
            shared = packaging.merge_catalogs([root / "gated/launcher/central-library.json", duplicate_catalog],
                                              "https://central.example/central/download")
            self.assertEqual(len(shared["packages"]), 4)
            self.assertTrue(all(p["download"].startswith("https://central.example/") for p in shared["packages"]))
            incompatible = packaging.read(duplicate_catalog)
            incompatible["packages"][0]["name"] = "Conflicting Vertex release"
            write(duplicate_catalog, incompatible)
            with self.assertRaisesRegex(ValueError, "Conflicting releases"):
                packaging.merge_catalogs([root / "gated/launcher/central-library.json", duplicate_catalog],
                                         "https://central.example/central/download")

            write(sdk / "developer-source.json", {"private": True})
            with self.assertRaisesRegex(ValueError, "Developer compiler metadata"):
                packaging.release(toolkit, [sdk], "https://nexus.example/central/download", None, root / "rejected")


if __name__ == "__main__":
    unittest.main()
