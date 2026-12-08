#!/usr/bin/env python3
"""Check NuGet native RID/layout/architecture and license invariants, without loading code."""
import argparse
from pathlib import Path
import struct
import zipfile

RIDS = {f"{os}-{arch}" for os in ("win", "linux", "osx") for arch in ("x64", "arm64")}


def check_binary(data, rid):
    if len(data) < 64:
        raise ValueError("truncated native binary")
    arch = rid.split("-", 1)[1]
    if rid.startswith("win-"):
        if data[:2] != b"MZ":
            raise ValueError("expected PE binary")
        offset = struct.unpack_from("<I", data, 60)[0]
        if data[offset:offset + 4] != b"PE\0\0":
            raise ValueError("invalid PE header")
        arches = {0x8664: "x64", 0xAA64: "arm64"}.get(struct.unpack_from("<H", data, offset + 4)[0])
        arches = {arches}
    elif rid.startswith("linux-"):
        if data[:6] != b"\x7fELF\x02\x01":
            raise ValueError("expected 64-bit little-endian ELF")
        arches = {{62: "x64", 183: "arm64"}.get(struct.unpack_from("<H", data, 18)[0])}
    else:
        magic = data[:4]
        cpus = {0x01000007: "x64", 0x0100000C: "arm64"}
        if magic == b"\xcf\xfa\xed\xfe":
            arches = {cpus.get(struct.unpack_from("<I", data, 4)[0])}
        elif magic in (b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf"):
            count = struct.unpack_from(">I", data, 4)[0]
            stride = 32 if magic[-1] == 0xBF else 20
            if count > (len(data) - 8) // stride:
                raise ValueError("truncated Mach-O architecture table")
            arches = {cpus.get(struct.unpack_from(">I", data, 8 + i * stride)[0]) for i in range(count)}
        else:
            raise ValueError("expected Mach-O binary")
    if arch not in arches:
        raise ValueError(f"binary architecture does not match {rid}")


def check_package(path, require_all=False):
    seen = set()
    with zipfile.ZipFile(path) as archive:
        names = archive.namelist()
        if len(names) != len(set(names)):
            raise ValueError("duplicate ZIP entries")
        for name in names:
            if not name.startswith("runtimes/") or name.endswith("/"):
                continue
            parts = name.split("/")
            if len(parts) != 4 or parts[1] not in RIDS or parts[2] != "native":
                raise ValueError(f"unexpected runtime path: {name}")
            rid = parts[1]
            expected = "oeconnect.dll" if rid.startswith("win-") else "liboeconnect.so" if rid.startswith("linux-") else "liboeconnect.dylib"
            if parts[3] != expected or rid in seen:
                raise ValueError(f"unexpected/duplicate native asset: {name}")
            check_binary(archive.read(name), rid)
            seen.add(rid)
        if not seen or (require_all and seen != RIDS):
            raise ValueError(f"missing native RIDs: {sorted(RIDS - seen)}")
        license_text = archive.read("licenses/LICENSE").decode("utf-8-sig")
        if "Permission is hereby granted" not in license_text:
            raise ValueError("missing MIT license text")
    return seen


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    parser.add_argument("--require-all", action="store_true")
    args = parser.parse_args()
    print("Validated native package:", ", ".join(sorted(check_package(args.package, args.require_all))))
