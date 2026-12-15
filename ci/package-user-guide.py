#!/usr/bin/env python3
"""Package the public user guide and its local reference links."""
import argparse
from pathlib import Path
import re
import zipfile

DOCUMENTS = (
    "README.md", "LICENSE", "docs/install.md", "docs/configuration.md",
    "docs/status.md", "docs/oe-version-compatibility.md", "docs/build.md",
    "docs/bonsai-nodes.md", "docs/bonlink-plugin.md", "tools/examples/README.md",
    "docs/wire-protocol-explained.md", "docs/perf/closed_loop_latency.md",
    "docs/release-notes/0.1.0.md", "examples/README.md",
    "libshared/oeconnect/README.md", "plugin-openephys/BonLink/README.md",
    "package-bonsai/Bonsai.OEconnect/README.md", "tests/golden/v1.0/README.md",
)


def package_guide(source, output):
    source = Path(source).resolve()
    paths = {source / name for name in DOCUMENTS}
    for pattern in ("examples/*.bonsai", "examples/*.xml", "examples/images/*.png",
                    "docs/images/*.png",
                    "libshared/oeconnect/include/oeconnect/*.h",
                    "tests/golden/v1.0/*.bin"):
        paths.update(source.glob(pattern))
    for path in paths:
        if not path.is_file():
            raise ValueError(f"Missing guide file: {path.relative_to(source)}")
        if path.suffix != ".md":
            continue
        content = re.sub(r"```.*?```", "", path.read_text(encoding="utf-8"), flags=re.S)
        for link in re.findall(r"\[[^\]]*\]\(([^)]+)\)", content):
            if re.match(r"\w+://", link) or link.startswith(("mailto:", "#")):
                continue
            destination, _, anchor = link.partition("#")
            target = (path.parent / destination).resolve()
            if target not in paths:
                raise ValueError(f"Missing offline link in {path.relative_to(source)}: {link}")
            if anchor and target.suffix == ".md":
                headings = re.findall(r"^#+ (.+)$", target.read_text(encoding="utf-8"), re.M)
                slugs = [re.sub(r"[^\w\- ]", "", heading.lower()).replace(" ", "-")
                         for heading in headings]
                if anchor not in slugs:
                    raise ValueError(f"Missing heading in {path.relative_to(source)}: {link}")
    output = Path(output)
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix(output.suffix + ".new")
    with zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED) as archive:
        for path in sorted(paths):
            archive.write(path, path.relative_to(source).as_posix())
    temporary.replace(output)
    return len(paths)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--source", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    print(f"Packaged {package_guide(args.source, args.output)} user-guide files.")
