#!/usr/bin/env python3
"""Seal a Linux release and materialize verified local bytes in a fresh stage."""
import base64
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import shutil
import stat
import sys
import tarfile

MANIFEST = 'laplace-reuse.json'


def local_exclusions():
    # Match site.sh's rsync basename and directory exclusions before
    # descending into host-owned configuration, logs or old releases.
    return set(Path(__file__).with_name('site-local.exclude').read_text().splitlines())


def digest_file(path, target=None):
    digest = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
            if target is not None:
                target.write(block)
    return digest.digest()


def identity(name, digest):
    return hashlib.sha256(os.fsencode(name) + b'\0' + digest).digest()


def inventory(app, share):
    # Visit the first hard link in tar order. No filenames, library contents
    # or installation paths leave the host, only path-bound SHA-256 values.
    seen = set()
    exclude = local_exclusions()

    def walk(path, name):
        info = path.lstat()
        if stat.S_ISDIR(info.st_mode):
            for entry in sorted(path.iterdir(), key=lambda p: p.name):
                if name.startswith('app') and (entry.name in exclude or
                        (entry.name + '/' in exclude and entry.is_dir())):
                    continue
                yield from walk(entry, name + '/' + entry.name)
        elif stat.S_ISREG(info.st_mode) and info.st_size:
            inode = (info.st_dev, info.st_ino)
            if inode not in seen:
                seen.add(inode)
                yield identity(name, digest_file(path))

    for root, name in ((Path(app), 'app'), (Path(share), 'share/laplace')):
        if root.is_symlink() or not root.is_dir():
            raise ValueError('Missing or redirected installed tree: ' + str(root))
        yield from walk(root, name)


def report_inventory(app, share):
    data = base64.b64encode(b''.join(inventory(app, share))).decode('ascii')
    # Linux execve limits each environment string to 32 pages. Four
    # outputs fit the Actions job output budget (1 MiB measured in UTF-16).
    width = 120 * 1024
    if not data or len(data) > 4 * width:
        raise ValueError('Installed inventory empty or exceeds the Actions output transport')
    for i in range(4):
        print(f'part{i}={data[i*width:(i+1)*width]}')


def read_inventory(prefix='LAPLACE_REUSE'):
    raw = base64.b64decode(''.join(os.environ[f'{prefix}_{i}'] for i in range(4)), validate=True)
    width = hashlib.sha256().digest_size
    if not raw or len(raw) % width:
        raise ValueError('Missing or incomplete inventory: ' + prefix)
    return {raw[i:i+width] for i in range(0, len(raw), width)}


def bundle(app, share, output, installed=None, production=None, supplement=None):
    seen = {}
    reuse = {}
    extra = {}
    payload = 0
    # TarFile already recognizes hard links within the source trees. For
    # independent copies, emit a link only when content and permissions match.
    def add(tree, base, name):
        def member(info):
            nonlocal payload
            if info.isreg() and info.size:
                path = base / Path(info.name).relative_to(name)
                digest = digest_file(path)
                key = (info.size, info.mode, digest)
                first = seen.setdefault(key, info.name)
                if first != info.name:
                    info.type, info.size, info.linkname = tarfile.LNKTYPE, 0, first
                elif installed is not None and identity(info.name, digest) in installed:
                    # Extract a private, empty inode. Subsequent links point
                    # to it. Never link writable staging files to a live site.
                    reuse[info.name] = [digest.hex(), info.size, info.mode]
                    if production is not None and identity(info.name, digest) not in production:
                        extra[info.name] = path
                    info.size, info.mode = 0, 0o600
                else:
                    payload += info.size
            return info

        if not base.is_dir() or base.is_symlink():
            raise ValueError('Missing or redirected release tree: ' + str(base))
        tree.add(base, arcname=name, filter=member)

    with tarfile.open(fileobj=output, mode='w|', bufsize=1024 * 1024,
                      copybufsize=1024 * 1024, dereference=False) as archive:
        add(archive, Path(app), 'app')
        add(archive, Path(share), 'share/laplace')
        if installed is not None:
            if not reuse:
                raise ValueError('No installed files matched. Refusing a full upload.')
            # Preserve one authenticated release for both sites. After a partial
            # rollout staging may already own large files production still lacks.
            # Only production pulls that additional byte stream. Names, sizes,
            # modes and digests are all bound by the shared archive.
            if production is not None:
                with gzip.open(supplement, 'wb', compresslevel=1) as stream:
                    for path in extra.values():
                        with path.open('rb') as f:
                            shutil.copyfileobj(f, stream, 1024 * 1024)
                print(f'Production supplement: {len(extra)} files, {Path(supplement).stat().st_size} compressed bytes',
                      file=sys.stderr)
            data = json.dumps(dict(files=reuse, supplement=list(extra)), separators=(',', ':')).encode()
            meta = tarfile.TarInfo(MANIFEST)
            meta.size = len(data)
            archive.addfile(meta, io.BytesIO(data))
            print(f'Release transfer: {len(reuse)} files reused, '
                  f'{sum(v[1] for v in reuse.values())} local bytes, {payload} changed bytes',
                  file=sys.stderr)


def regular(root, relative):
    root = Path(root).resolve(strict=True)
    path = root / relative
    if (not path.is_relative_to(root) or path.resolve(strict=True) != path
            or not stat.S_ISREG(path.lstat().st_mode)):
        raise ValueError('Invalid reuse path: ' + str(relative))
    return path


def restore(stage, app, share, supplement=None):
    # Called only after checking the archive against the staging job digest.
    # Copy and verify the exact same byte stream, before migrate or publish.
    manifest = regular(stage, MANIFEST)
    selection = json.loads(manifest.read_bytes())
    entries = selection['files']
    if supplement is not None:
        with gzip.open(supplement, 'rb') as stream:
            for name in selection['supplement']:
                expected, size, mode = entries.pop(name)
                dest = regular(stage, name)
                if dest.stat().st_size:
                    raise ValueError('Nonempty supplement target: ' + name)
                digest = hashlib.sha256()
                remaining = size
                with dest.open('r+b') as target:
                    while remaining:
                        block = stream.read(min(remaining, 1024 * 1024))
                        if not block:
                            raise ValueError('Incomplete production supplement: ' + name)
                        digest.update(block)
                        target.write(block)
                        remaining -= len(block)
                if digest.hexdigest() != expected:
                    raise ValueError('Production file differs from sealed digest: ' + name)
                dest.chmod(mode)
            if stream.read(1):
                raise ValueError('Unexpected trailing production bytes')
        print(f"Release transfer: verified {len(selection['supplement'])} production supplement files")
    for name, (expected, size, mode) in entries.items():
        if name.startswith('app/'):
            source = regular(app, name[len('app/'):])
        elif name.startswith('share/laplace/'):
            source = regular(share, name[len('share/laplace/'):])
        else:
            raise ValueError('Unknown reuse tree: ' + name)
        dest = regular(stage, name)
        if dest.stat().st_size or source.stat().st_size != size:
            raise ValueError('Release input size changed: ' + name)
        with dest.open('r+b') as target:
            actual = digest_file(source, target)
            if actual.hex() != expected or target.tell() != size:
                raise ValueError('Installed file differs from staged digest: ' + name)
        dest.chmod(mode)
    manifest.unlink()
    print(f'Release transfer: verified {len(entries)} local files against staging')


if __name__ == '__main__':
    if sys.argv[1] == 'inventory':
        report_inventory(*sys.argv[2:])
    elif sys.argv[1] == 'restore':
        restore(*sys.argv[2:])
    else:
        app, share = sys.argv[1:3]
        if os.environ.get('LAPLACE_QUALIFIED_CACHES'):
            bundle(app, share, sys.stdout.buffer, read_inventory('LAPLACE_STAGING'),
                   read_inventory(), sys.argv[3])
        else:
            installed = read_inventory() if os.environ.get('LAPLACE_DELIVERY_ENVIRONMENT') == 'staging' else None
            bundle(app, share, sys.stdout.buffer, installed)
