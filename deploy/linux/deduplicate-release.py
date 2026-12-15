#!/usr/bin/env python3
"""Stream one Linux promotion archive without modifying either source tree."""
import hashlib
from pathlib import Path
import sys
import tarfile


def bundle(app, share, output):
    seen = {}
    # TarFile already recognizes hard links within the source trees. For
    # independent copies, emit a link only when content and permissions match.
    def add(tree, base, name):
        def member(info):
            if info.isreg() and info.size:
                path = base / Path(info.name).relative_to(name)
                digest = hashlib.sha256()
                with path.open('rb') as stream:
                    for block in iter(lambda: stream.read(1024 * 1024), b''):
                        digest.update(block)
                key = (info.size, info.mode, digest.digest())
                first = seen.setdefault(key, info.name)
                if first != info.name:
                    info.type, info.size, info.linkname = tarfile.LNKTYPE, 0, first
            return info

        if not base.is_dir() or base.is_symlink():
            raise ValueError('Missing or redirected release tree: ' + str(base))
        tree.add(base, arcname=name, filter=member)

    with tarfile.open(fileobj=output, mode='w|', bufsize=1024 * 1024,
                      copybufsize=1024 * 1024, dereference=False) as archive:
        add(archive, Path(app), 'app')
        add(archive, Path(share), 'share/laplace')


if __name__ == '__main__':
    bundle(sys.argv[1], sys.argv[2], sys.stdout.buffer)
