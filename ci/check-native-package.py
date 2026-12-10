#!/usr/bin/env python3
"""Check NuGet native RID/layout/architecture and license invariants, without loading code."""
import argparse
from pathlib import Path
import struct
import zipfile

RIDS = {f"{os}-{arch}" for os in ("win", "linux", "osx") for arch in ("x64", "arm64")}


def macos_minimum_versions(data):
    """Read declared deployment floors from thin or universal Mach-O slices."""
    if len(data) < 32:
        raise ValueError("truncated Mach-O header")
    if data[:4] in (b"\xca\xfe\xba\xbe", b"\xca\xfe\xba\xbf"):
        count = struct.unpack_from(">I", data, 4)[0]
        wide = data[3] == 0xBF
        stride = 32 if wide else 20
        table_end = 8 + count * stride
        if not count or table_end > len(data):
            raise ValueError("invalid Mach-O architecture table")
        versions = []
        for index in range(count):
            offset, size = struct.unpack_from(">QQ" if wide else ">II", data, 16 + index * stride)
            if offset < table_end or size < 32 or offset + size > len(data):
                raise ValueError("invalid Mach-O slice extent")
            versions.extend(macos_minimum_versions(data[offset:offset + size]))
        return versions
    if data[:4] != b"\xcf\xfa\xed\xfe":
        raise ValueError("expected 64-bit Mach-O")
    count, extent = struct.unpack_from("<II", data, 16)
    end = 32 + extent
    if end > len(data) or count > extent // 8:
        raise ValueError("invalid Mach-O load command table")
    offset, versions = 32, []
    for _ in range(count):
        if offset + 8 > end:
            raise ValueError("truncated Mach-O load command")
        command, size = struct.unpack_from("<II", data, offset)
        if size < 8 or offset + size > end:
            raise ValueError("invalid Mach-O load command extent")
        if command in (0x24, 0x32):
            if size < (24 if command == 0x32 else 16):
                raise ValueError("truncated Mach-O version command")
            if command == 0x32 and struct.unpack_from("<I", data, offset + 8)[0] != 1:
                raise ValueError("expected macOS build platform")
            version = struct.unpack_from("<I", data, offset + (12 if command == 0x32 else 8))[0]
            versions.append((version >> 16, (version >> 8) & 255, version & 255))
        offset += size
    if not versions:
        raise ValueError("missing macOS deployment target")
    return versions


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
            data = archive.read(name)
            check_binary(data, rid)
            if rid.startswith("osx-") and any(v > (11, 0, 0) for v in macos_minimum_versions(data)):
                raise ValueError(f"macOS deployment target exceeds 11.0: {rid}")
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
