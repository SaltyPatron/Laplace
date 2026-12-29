#!/usr/bin/env python3
"""Check the selected native packages against this checkout before installation."""
import mmap
from pathlib import Path
import re
import subprocess
import sys
import tempfile


def exports(library, required):
    if not required:
        raise SystemExit(f"No consumer contracts found for {library}")
    rows = subprocess.check_output(["nm", "-D", "--defined-only", "--format=posix", library], text=True)
    found = {line.split()[0].split("@")[0] for line in rows.splitlines() if line}
    missing = sorted(required - found)
    if missing:
        raise SystemExit(f"{library} lacks required exports {', '.join(missing)}")
    print(f"{library.name} supplies all {len(required)} referenced exports")


def catalog(directory):
    # Let the C preprocessor and compiler expand the same includes and
    # adjacent literals as sql_catalog.c, including escaped bytes.
    code = r'''
#include <stdio.h>
int main(void) {
#define LP_SQL(name,arity,sql) if (fwrite(#name "\0" sql, 1, sizeof(#name "\0" sql), stdout) != sizeof(#name "\0" sql)) return 1;
#include "sql_catalog.def"
return fflush(stdout) != 0;
}
'''
    with tempfile.TemporaryDirectory() as tmp:
        program = Path(tmp) / "catalog"
        subprocess.run(["icx", "-I", directory, "-x", "c", "-", "-o", program],
                       input=code, text=True, check=True)
        fields = subprocess.check_output([program]).split(b"\0")
    if len(fields) < 3 or len(fields) % 2 != 1 or fields[-1] or not all(fields[:-1]):
        raise SystemExit("Invalid or empty Engine SQL catalog")
    return list(zip(fields[0:-1:2], fields[1:-1:2]))


def main(native, engine, source):
    root = Path(__file__).resolve().parents[2]
    files = subprocess.check_output(["git", "ls-files", "-z", "app/*.cs"], cwd=root).decode().split("\0")
    text = "\n".join((root / f).read_text(encoding="utf-8-sig") for f in files
                     if f and ".Tests/" not in f and "/obj/" not in f)
    exports(native, set(re.findall(r"\bLaplaceNative\.(lp_\w+)\s*\(", text)))
    exports(engine, set(re.findall(r'"(lp_engine_\w+)"', text)))
    queries = catalog(source / "src/db")
    with engine.open("rb") as file, mmap.mmap(file.fileno(), 0, access=mmap.ACCESS_READ) as image:
        missing = [name.decode() for name, sql in queries if image.find(sql + b"\0") < 0]
    if missing:
        raise SystemExit(f"Engine SQL contracts missing in {engine}: {', '.join(missing)}")
    print(f"Verified {len(queries)} compiled Engine SQL templates")


if __name__ == "__main__":
    main(*map(Path, sys.argv[1:]))
