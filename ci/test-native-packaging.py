#!/usr/bin/env python3
"""Exercise architecture rejection and MSBuild native asset selection with synthetic headers."""
import argparse
from pathlib import Path
import struct
import subprocess
import tempfile
import unittest
import zipfile
from importlib.util import module_from_spec, spec_from_file_location

HERE = Path(__file__).resolve().parent
spec = spec_from_file_location("native_package", HERE / "check-native-package.py")
validator = module_from_spec(spec)
spec.loader.exec_module(validator)
DOTNET = "dotnet"


def binary(rid):
    data = bytearray(128)
    arm = rid.endswith("arm64")
    if rid.startswith("win-"):
        data[:2] = b"MZ"
        struct.pack_into("<I", data, 60, 64)
        data[64:68] = b"PE\0\0"
        struct.pack_into("<H", data, 68, 0xAA64 if arm else 0x8664)
    elif rid.startswith("linux-"):
        data[:6] = b"\x7fELF\x02\x01"
        struct.pack_into("<H", data, 18, 183 if arm else 62)
    else:
        data[:4] = b"\xcf\xfa\xed\xfe"
        struct.pack_into("<I", data, 4, 0x0100000C if arm else 0x01000007)
        struct.pack_into("<II", data, 16, 1, 24)
        struct.pack_into("<IIIIII", data, 32, 0x32, 24, 1, 11 << 16, 26 << 16, 0)
    return data


class PackagingTests(unittest.TestCase):
    def test_macos_deployment_target_guard(self):
        data = binary("osx-arm64")
        self.assertEqual(validator.macos_minimum_versions(data), [(11, 0, 0)])
        with tempfile.TemporaryDirectory() as tmp:
            package = Path(tmp) / "fixture.nupkg"
            struct.pack_into("<I", data, 44, 26 << 16)
            with zipfile.ZipFile(package, "w") as archive:
                archive.writestr("runtimes/osx-arm64/native/liboeconnect.dylib", data)
            with self.assertRaisesRegex(ValueError, "deployment target exceeds"):
                validator.check_package(package)
        struct.pack_into("<I", data, 36, 128)
        with self.assertRaisesRegex(ValueError, "command extent"):
            validator.macos_minimum_versions(data)

    def test_real_package_preserves_rid_paths_and_license(self):
        with tempfile.TemporaryDirectory(prefix="oec-native-pack-layout-") as tmp:
            root = Path(tmp)
            stage = root / "native"
            for rid in validator.RIDS:
                name = "oeconnect.dll" if rid.startswith("win-") else "liboeconnect.so" if rid.startswith("linux-") else "liboeconnect.dylib"
                target = stage / rid / "native" / name
                target.parent.mkdir(parents=True)
                target.write_bytes(binary(rid))
            project = root / "Layout.csproj"
            project.write_text(
                '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                '<TargetFramework>net10.0</TargetFramework><PackageId>Oec.Layout.Fixture</PackageId>'
                '<Version>1.0.0</Version></PropertyGroup>'
                f'<Import Project="{HERE / "NativeAssets.targets"}" /></Project>', encoding="utf-8")
            result = subprocess.run([DOTNET, "pack", str(project), "-o", str(root / "out"),
                                     f"-p:NativeStagingDirectory={stage}", "-p:RequireAllNativeRuntimes=true",
                                     "-p:NuGetAudit=false"], capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            package = next((root / "out").glob("*.nupkg"))
            self.assertEqual(validator.check_package(package, require_all=True), validator.RIDS)

    def test_each_architecture_and_mislabel(self):
        for rid in validator.RIDS:
            with self.subTest(rid=rid):
                validator.check_binary(binary(rid), rid)
                wrong = rid.replace("x64", "arm64") if rid.endswith("x64") else rid.replace("arm64", "x64")
                with self.assertRaisesRegex(ValueError, "architecture"):
                    validator.check_binary(binary(rid), wrong)

    def test_universal_macos(self):
        data = bytearray(128)
        struct.pack_into(">IIII", data, 0, 0xCAFEBABE, 2, 0x01000007, 3)
        struct.pack_into(">I", data, 28, 0x0100000C)
        for rid in ("osx-x64", "osx-arm64"):
            validator.check_binary(data, rid)

    def test_msbuild_staged_set_and_failures(self):
        with tempfile.TemporaryDirectory(prefix="oec-native-pack-") as tmp:
            root = Path(tmp)
            stage = root / "native"
            for rid in validator.RIDS:
                name = "oeconnect.dll" if rid.startswith("win-") else "liboeconnect.so" if rid.startswith("linux-") else "liboeconnect.dylib"
                target = stage / rid / "native" / name
                target.parent.mkdir(parents=True)
                target.write_bytes(binary(rid))
            project = root / "test.proj"
            project.write_text(f'<Project><Import Project="{HERE / "NativeAssets.targets"}" /></Project>', encoding="utf-8")
            cmd = [DOTNET, "msbuild", str(project), "-t:ValidateNativeAssets", "-v:minimal", f"-p:NativeStagingDirectory={stage}", "-p:RequireAllNativeRuntimes=true"]
            result = subprocess.run(cmd, capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            target = stage / "win-arm64/native/oeconnect.dll"
            target.write_bytes(binary("win-x64"))
            result = subprocess.run(cmd, capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("architecture does not match", result.stdout)
            target.unlink()
            result = subprocess.run(cmd, capture_output=True, text=True)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("Missing required native runtime: win-arm64", result.stdout)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--dotnet", default="dotnet")
    args, remaining = parser.parse_known_args()
    DOTNET = args.dotnet
    unittest.main(argv=[__file__, *remaining])
