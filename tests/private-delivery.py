#!/usr/bin/env python3
"""Run the production inventory, delta and local receipt contracts in scratch storage."""
from contextlib import redirect_stdout
from io import BytesIO, StringIO
from pathlib import Path
import os
import runpy
import shutil
import subprocess
import sys
import tarfile
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
SEAL = ROOT / 'deploy/linux/deduplicate-release.py'
RETAIN = runpy.run_path(str(ROOT / '.github/scripts/retain.py'))['retain']


class Delivery(unittest.TestCase):
    def test_one_receiver(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            app, share = work / 'app', work / 'share'
            app.mkdir()
            share.mkdir()
            (app / 'api').write_bytes(b'previous')
            (share / 'table').write_bytes(b'unchanged cache')
            inventory = subprocess.check_output([sys.executable, SEAL, 'inventory', app, share], text=True)
            env = dict(os.environ, LAPLACE_QUALIFIED_CACHES='1')
            for row in inventory.splitlines():
                part, data = row.split('=', 1)
                env['LAPLACE_REUSE_' + part[-1]] = data
            (app / 'api').write_bytes(b'changed')
            os.link(app / 'api', app / 'cli')
            delta = subprocess.check_output([sys.executable, SEAL, app, share], env=env)
            self.assertNotIn(b'unchanged cache', delta)
            for bad in (False, True):
                stage = work / str(bad)
                with tarfile.open(fileobj=BytesIO(delta)) as archive:
                    archive.extractall(stage, filter='data')
                if bad:
                    (share / 'table').write_bytes(b'corrupted cache')
                result = subprocess.run([sys.executable, SEAL, 'restore', stage, app, share], capture_output=True)
                if bad:
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn(b'differs from staged digest', result.stderr)
                else:
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assertEqual((stage / 'share/laplace/table').read_bytes(), b'unchanged cache')
                    self.assertEqual((stage / 'app/api').read_bytes(), b'changed')
                    self.assertTrue((stage / 'app/api').samefile(stage / 'app/cli'))

    def test_local_evidence(self):
        with tempfile.TemporaryDirectory() as tmp:
            work = Path(tmp)
            store, source = work / 'store', work / 'scratch'
            source.mkdir()
            (source / 'receipt.json').write_bytes(b'{}')
            os.environ.update(GITHUB_RUN_ID='1', GITHUB_RUN_ATTEMPT='1', GITHUB_JOB='verify',
                              EVIDENCE_NAME='receipt', EVIDENCE_PATH=str(source),
                              EVIDENCE_DAYS='1', EVIDENCE_MISSING='error')
            with redirect_stdout(StringIO()):
                RETAIN(store)
            (source / 'unsafe').symlink_to(work)
            with self.assertRaises(ValueError):
                RETAIN(store)
            shutil.rmtree(source)
            with self.assertRaises(FileNotFoundError):
                RETAIN(store)
            archive, = store.glob('*.tar')
            self.assertEqual(store.stat().st_mode & 0o777, 0o700)
            self.assertEqual(archive.stat().st_mode & 0o777, 0o600)
            with tarfile.open(archive) as saved:
                self.assertEqual(saved.extractfile('scratch/receipt.json').read(), b'{}')


if __name__ == '__main__':
    unittest.main()
