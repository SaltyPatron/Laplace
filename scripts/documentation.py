"""Locate the separate Wiki checkout used by document consumers."""

import os
from pathlib import Path
import re
import stat
import subprocess
import tempfile
import zipfile


def documentation_root(source: Path) -> Path:
    configured = os.environ.get("LAPLACE_DOCUMENTATION_ROOT")
    if configured:
        return Path(configured).resolve()
    dependency = source / ".ci-dependencies/Laplace-Wiki/Repositories/Laplace"
    if dependency.is_dir():
        return dependency.resolve()
    sibling = source.parent / "Laplace-Wiki/Repositories/Laplace"
    if sibling.is_dir():
        return sibling.resolve()
    archived = source.parent.parent / "Laplace_Archive/Laplace-Wiki/Repositories/Laplace"
    if archived.is_dir():
        return archived.resolve()
    return sibling.resolve()


def prepare_atlas(source: Path, build: Path) -> Path:
    """Use the declared documents or materialize the CI atlas pin from local objects."""
    declared = documentation_root(source)
    if os.environ.get("LAPLACE_DOCUMENTATION_ROOT") or declared.is_dir():
        return declared
    action = source / ".github/actions/documentation/action.yml"
    pins = re.findall(r"^\s+REVISION: ([0-9a-f]{40})$", action.read_text(encoding="utf-8"), re.M)
    if len(pins) != 1:
        raise ValueError(f"Expected one documentation revision in {action}")
    revision, = pins
    cache = build / "documentation"
    target = cache / revision
    relative = Path("Repositories/Laplace/docs/operation-atlas")
    if (target / relative / "machine.json").is_file():
        return target / "Repositories/Laplace"
    objects = Path(os.environ.get("LAPLACE_DOCUMENTATION_OBJECTS") or
                   Path(os.environ.get("LAPLACE_DEPSRC") or source.parent) / "Laplace-Wiki/.git/objects")
    if not objects.is_dir():
        raise ValueError(f"Missing atlas at {revision}. Set LAPLACE_DOCUMENTATION_ROOT to its document "
                         "directory or LAPLACE_DOCUMENTATION_OBJECTS to the local Wiki Git object store.")
    cache.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=cache) as scratch:
        # Use only the requested tree. The donor's config, refs and working files
        # must have no influence on the package.
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        env.update(GIT_NO_LAZY_FETCH="1", GIT_NO_REPLACE_OBJECTS="1")
        subprocess.run(["git", "init", "--bare", "-q", "objects.git"], cwd=scratch, env=env, check=True)
        env["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = str(objects.resolve())
        subprocess.run(["git", "--git-dir=objects.git", "archive", "--format=zip", "-o", "atlas.zip",
                        revision, "--", relative.as_posix()], cwd=scratch, env=env, check=True)
        extracted = Path(scratch) / "files"
        with zipfile.ZipFile(Path(scratch) / "atlas.zip") as archive:
            for entry in archive.infolist():
                if stat.S_ISLNK(entry.external_attr >> 16):
                    raise ValueError("Unexpected link in pinned atlas: " + entry.filename)
            archive.extractall(extracted)
        if not (extracted / relative / "machine.json").is_file():
            raise ValueError("Incomplete atlas at " + revision)
        extracted.rename(target)
    return target / "Repositories/Laplace"
