"""Relocate only private application files, then verify the Linux loader's actual choices."""
import argparse
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


COMPANIONS = ('cli', 'mcp-runtime', 'uci', 'lichess-runtime', 'migrations')
READERS = ('laplace', 'liblaplace.so', 'liblaplace_engine_abi.so', 'liblpm.so')


def relocate(app):
    # Never edit a package cache or a file which the publisher may have hard-linked.
    # CMake changes the RPATH without needing a compiler on either receiver.
    with tempfile.TemporaryDirectory(dir=app) as tmp:
        script = Path(tmp) / 'relocate.cmake'
        script.write_text('file(RPATH_CHANGE FILE "${image}" OLD_RPATH "${before}" NEW_RPATH "${after}")\n')
        for relative in (*READERS, 'bin/lpm'):
            original = app / relative
            target = '$ORIGIN/..' if relative == 'bin/lpm' else '$ORIGIN'
            info = subprocess.check_output(['readelf', '-dW', original], text=True, env=dict(os.environ, LC_ALL='C'))
            paths = re.findall(r'\((?:RPATH|RUNPATH)\).*?\[([^\]]+)\]', info)
            if len(paths) != 1:
                raise SystemExit(f'Expected a single dynamic search path in {original}')
            if paths[0] == target:
                continue
            image = Path(tmp) / original.name
            shutil.copy2(original, image)
            subprocess.run(['cmake', f'-Dimage={image}', f'-Dbefore={paths[0]}', f'-Dafter={target}',
                            '-P', script], check=True)
            image.replace(original)
    for directory in COMPANIONS:
        for original in [app / 'laplace', *app.glob('lib*.so*')]:
            copy = app / directory / original.name
            copy.unlink(missing_ok=True)
            os.link(original, copy)


def verify(app):
    checked = 0
    for directory in ('.', *COMPANIONS):
        root = app / directory
        readers = READERS + ('bin/lpm',) if directory == '.' else READERS
        for reader in readers:
            image = root / reader
            # Match the entry point's packaged loader environment. DT_RPATH
            # may precede LD_LIBRARY_PATH, even with all checksums correct.
            listing = subprocess.check_output(['ldd', image], text=True,
                                              env=dict(os.environ, LD_LIBRARY_PATH=str(root), LC_ALL='C'))
            if 'not found' in listing:
                raise SystemExit(f'Unresolved dependency in {image}: {listing}')
            resolved = re.findall(r'^\s*(\S+) => (/.+?) \(0x', listing, re.MULTILINE)
            if not resolved:
                raise SystemExit(f'No loader dependencies reported for {image}')
            for name, path in resolved:
                if re.fullmatch(r'lib(c|m|dl|pthread|rt|gcc_s|stdc\+\+|resolv|util|anl)\.so(\.\d+)*', name):
                    continue
                expected = root / name
                if not expected.is_file() or expected.is_symlink() or not expected.samefile(path):
                    raise SystemExit(f'{image} resolves {name} to {path}, expected {expected}')
            checked += 1
    print(f'Verified loader resolution for {checked} packaged Linux entry points and libraries')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app', type=Path)
    parser.add_argument('--relocate', action='store_true')
    args = parser.parse_args()
    root = args.app.resolve(strict=True)
    if args.relocate:
        relocate(root)
    verify(root)
