"""Extract the base and optional voice archives into one clean test root."""
import argparse
import shutil
import zipfile
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, type=Path)
    parser.add_argument("--voice", type=Path, default=None)
    parser.add_argument("--dest", required=True, type=Path)
    args = parser.parse_args()
    dest = args.dest.resolve()
    if dest.exists():
        shutil.rmtree(str(dest))
    dest.mkdir(parents=True)
    for archive in (args.base, args.voice):
        if archive is None:
            continue
        with zipfile.ZipFile(str(archive)) as z:
            z.extractall(str(dest))
    print(dest)


if __name__ == "__main__":
    main()
