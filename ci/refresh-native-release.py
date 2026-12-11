#!/usr/bin/env python3
"""Prepare same-source macOS replacements and checksums; never publish assets."""
import argparse
import hashlib
from importlib.util import module_from_spec, spec_from_file_location
from pathlib import Path
import shutil
import zipfile
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
spec = spec_from_file_location("native_check", HERE / "check-native-package.py")
validator = module_from_spec(spec)
spec.loader.exec_module(validator)


def rewrite_archive(path, replacements):
    temporary = path.with_suffix(path.suffix + ".new")
    with zipfile.ZipFile(path) as original, zipfile.ZipFile(temporary, "w") as updated:
        missing = set(replacements) - set(original.namelist())
        if missing:
            raise ValueError(f"Missing archive entries: {sorted(missing)}")
        for entry in original.infolist():
            updated.writestr(entry, replacements.get(entry.filename, original.read(entry)))
    temporary.replace(path)


def prepare(original, builds, source, output):
    shutil.copytree(original, output)
    package = original / "Bonsai.OEconnect.0.1.0.nupkg"
    staging = source / "package-bonsai/Bonsai.OEconnect/native"
    with zipfile.ZipFile(package) as archive:
        for rid in validator.RIDS:
            filename = "oeconnect.dll" if rid.startswith("win-") else "liboeconnect.so" if rid.startswith("linux-") else "liboeconnect.dylib"
            binary = archive.read(f"runtimes/{rid}/native/{filename}")
            if rid.startswith("osx-"):
                binary = (builds / f"mac-native-{rid}" / filename).read_bytes()
                validator.check_binary(binary, rid)
                if validator.macos_minimum_versions(binary) != [(11, 0, 0)]:
                    raise ValueError(f"Expected macOS 11.0 deployment target: {rid}")
                rewrite_archive(output / f"liboeconnect-{rid}.zip", {filename: binary})
            target = staging / rid / "native" / filename
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(binary)
    docs = HERE.parent
    guide_spec = spec_from_file_location("user_guide", HERE / "package-user-guide.py")
    guide = module_from_spec(guide_spec)
    guide_spec.loader.exec_module(guide)
    guide.package_guide(docs, output / "OEconnect-0.1.0-guide.zip")
    package_readme = Path("package-bonsai/Bonsai.OEconnect/README.md")
    shutil.copyfile(docs / package_readme, source / package_readme)
    # Keep tagged bridge code; explicitly apply the current servicing floors.
    project_path = Path("package-bonsai/Bonsai.OEconnect/src/Bonsai.OEconnect/Bonsai.OEconnect.csproj")
    project = ET.parse(source / project_path)
    policy = ET.parse(docs / project_path)
    for package_id in ("System.Text.Json", "Microsoft.Bcl.Cryptography"):
        reference = policy.find(f".//PackageReference[@Include='{package_id}']")
        if reference is None:
            raise ValueError(f"Missing servicing policy: {package_id}")
        current = project.find(f".//PackageReference[@Include='{package_id}']")
        if current is None:
            project.getroot().find("ItemGroup").append(ET.fromstring(ET.tostring(reference)))
        else:
            current.attrib.update(reference.attrib)
    project.write(source / project_path, encoding="utf-8", xml_declaration=True)


def finalize(output):
    validator.check_package(output / "Bonsai.OEconnect.0.1.0.nupkg", require_all=True)
    with zipfile.ZipFile(output / "Bonsai.OEconnect.0.1.0.nupkg") as archive:
        manifest = ET.fromstring(archive.read("Bonsai.OEconnect.nuspec"))
        dependencies = [element for element in manifest.iter() if element.tag.rsplit("}", 1)[-1] == "dependency"]
        for package_id in ("System.Text.Json", "Microsoft.Bcl.Cryptography"):
            matches = [dependency for dependency in dependencies if dependency.get("id") == package_id]
            if not matches or any(dependency.get("version") != "10.0.16" for dependency in matches):
                raise ValueError(f"Expected patched servicing floor for {package_id}")
    packages = sorted(p for p in output.iterdir() if p.suffix in (".zip", ".nupkg"))
    if len(packages) != 11:
        raise ValueError("Expected exactly eleven release downloads")
    checksums = []
    for path in packages:
        with zipfile.ZipFile(path) as archive:
            if archive.testzip():
                raise ValueError(f"Invalid ZIP: {path.name}")
        checksums.append(f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.name}\n")
    (output / "SHA256SUMS.txt").write_text("".join(checksums), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--original", type=Path)
    parser.add_argument("--builds", type=Path)
    parser.add_argument("--source", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--finalize", action="store_true")
    args = parser.parse_args()
    if args.finalize:
        finalize(args.output)
    else:
        if not all((args.original, args.builds, args.source)):
            parser.error("Preparation requires --original, --builds and --source")
        prepare(args.original, args.builds, args.source, args.output)
