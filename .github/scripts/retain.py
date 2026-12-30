#!/usr/bin/env python3
"""Retain job evidence outside runner cleanup. No network, no symlink traversal."""
from pathlib import Path
import glob
import os
import pwd
import re
import tarfile
import tempfile
import time


def regular(info):
    if info.isfile() or info.isdir() or info.islnk():
        return info
    raise ValueError("Refusing non-regular evidence: " + info.name)


def retain(store):
    store.mkdir(mode=0o700, parents=True, exist_ok=True)
    if store.is_symlink() or store.stat().st_uid != os.getuid():
        raise ValueError("Invalid evidence directory")
    store.chmod(0o700)
    now = int(time.time())
    for item in store.glob("*.tar"):
        match = re.fullmatch(r"(\d+)-[A-Za-z0-9._-]+\.tar", item.name)
        if match and int(match[1]) < now:
            item.unlink(missing_ok=True)
    label = "-".join(os.environ[k] for k in
                     ("GITHUB_RUN_ID", "GITHUB_RUN_ATTEMPT", "GITHUB_JOB", "EVIDENCE_NAME"))
    if not re.fullmatch(r"[A-Za-z0-9._-]+", label):
        raise ValueError("Invalid evidence name")
    days = int(os.environ["EVIDENCE_DAYS"])
    if not 1 <= days <= 90:
        raise ValueError("Invalid retention")
    pattern = os.environ["EVIDENCE_PATH"].rstrip("/")
    if not pattern:
        raise ValueError("Missing evidence path")
    sources = [Path(p) for p in sorted(glob.glob(pattern))]
    if not sources:
        mode = os.environ["EVIDENCE_MISSING"]
        if mode == "warn":
            print("::warning::No local evidence produced for " + label)
        elif mode != "ignore":
            raise FileNotFoundError(pattern)
        return
    dest = store / f"{now + days * 86400}-{label}.tar"
    with tempfile.NamedTemporaryFile(dir=store) as stream:
        with tarfile.open(fileobj=stream, mode="w", dereference=False) as archive:
            for source in sources:
                archive.add(source, arcname=source.name, filter=regular)
        stream.flush()
        os.fsync(stream.fileno())
        os.link(stream.name, dest)
    print(f"Retained on this runner: {dest} ({dest.stat().st_size} bytes)")


if __name__ == "__main__":
    os.umask(0o077)
    retain(Path(pwd.getpwuid(os.getuid()).pw_dir) / ".local/state/laplace-ci/evidence")
