"""Failure boundaries for runtime setup. No installed services or databases are changed."""
import copy
import fcntl
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

ROOT = Path(__file__).resolve().parents[1]
RUNTIME = ROOT / 'deploy/linux/runtime'
spec = importlib.util.spec_from_file_location('runtime', RUNTIME / 'install.py')
runtime = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runtime)
CONFIG = json.loads((RUNTIME / 'hart-server-runtime.json').read_text())


class RuntimeBoundaries(unittest.TestCase):
    def legacy_machine(self, directory):
        config = copy.deepcopy(CONFIG)
        path = Path(directory) / 'machine.env'
        config['machine_file'] = str(path)
        path.write_text('# Existing host declaration\n'
            'LAPLACE_AGENT_USER=laplace-runner\n'
            'export LAPLACE_KNOWLEDGE_RUNTIME_DB = "Host=127.0.0.1;\nUsername=old_runtime;SSL Mode=Require"\n'
            'DEPENDENT_DB=${LAPLACE_KNOWLEDGE_RUNTIME_DB}\n'
            'LAPLACE_KNOWLEDGE_ROLE=existing_runtime\n'
            'DEPENDENT=${LAPLACE_KNOWLEDGE_ROLE}\n'
            '# Keep unrelated text and quoted lines exactly\n'
            'UNRELATED="first line\nLAPLACE_DATABASE_RUNTIME_DB=literal content\nlast line"\n')
        path.chmod(0o640)
        return config, path

    def test_runtime_configuration_upgrade_is_readable_and_repeatable(self):
        with tempfile.TemporaryDirectory() as directory:
            config, path = self.legacy_machine(directory)
            owner = path.stat().st_uid, path.stat().st_gid
            runtime.write_machine_settings(config)
            first = path.read_text()
            selected = runtime.declarations(path)
            self.assertEqual(selected['LAPLACE_DATABASE_RUNTIME_DB'], runtime.machine_settings(config)['LAPLACE_DATABASE_RUNTIME_DB'])
            self.assertIn('SSL Mode=VerifyFull;', selected['LAPLACE_DATABASE_RUNTIME_DB'])
            self.assertEqual(selected['DEPENDENT_DB'], selected['LAPLACE_DATABASE_RUNTIME_DB'])
            self.assertEqual(selected['LAPLACE_DATABASE_ROLE'], 'existing_runtime')
            self.assertEqual(selected['DEPENDENT'], 'existing_runtime')
            self.assertEqual(selected['LAPLACE_AGENT_USER'], 'laplace-runner')
            self.assertNotIn('export LAPLACE_KNOWLEDGE_RUNTIME_DB', first)
            self.assertIn('# Keep unrelated text and quoted lines exactly\n'
                          'UNRELATED="first line\nLAPLACE_DATABASE_RUNTIME_DB=literal content\nlast line"\n', first)
            self.assertEqual(path.stat().st_mode & 0o777, 0o640)
            self.assertEqual((path.stat().st_uid, path.stat().st_gid), owner)
            runtime.write_machine_settings(config)
            self.assertEqual(path.read_text(), first)

    def test_failed_activation_restores_legacy_configuration_after_upgrade(self):
        with tempfile.TemporaryDirectory() as directory:
            config, path = self.legacy_machine(directory)
            original = path.read_bytes()
            recovered = []
            with self.assertRaisesRegex(RuntimeError, 'injected activation failure'):
                with runtime.SYNC.configuration_transaction([path], lambda: recovered.append(runtime.declarations(path))):
                    runtime.write_machine_settings(config)
                    runtime.declarations(path)
                    raise RuntimeError('injected activation failure')
            self.assertEqual(path.read_bytes(), original)
            self.assertIn('Username=old_runtime;', recovered[0]['LAPLACE_DATABASE_RUNTIME_DB'])
            self.assertEqual(path.stat().st_mode & 0o777, 0o640)

    def test_existing_alias_conflict_fails_before_configuration_write(self):
        with tempfile.TemporaryDirectory() as directory:
            config, path = self.legacy_machine(directory)
            with path.open('a') as stream:
                stream.write('LAPLACE_DATABASE_RUNTIME_DB=conflicting_private_value\n')
            original = path.read_bytes()
            with patch.object(runtime.SYNC, 'atomic') as write:
                with self.assertRaisesRegex(ValueError, '^Conflicting configuration aliases for: LAPLACE_DATABASE_RUNTIME_DB$'):
                    runtime.write_machine_settings(config)
                write.assert_not_called()
            self.assertEqual(path.read_bytes(), original)

    def test_host_local_runtime_records_reuse_existing_pgpass_and_generate_missing(self):
        with tempfile.TemporaryDirectory() as temporary:
            config = copy.deepcopy(CONFIG)
            config['state'] = temporary
            generated = runtime.runtime_records(config)
            self.assertEqual(len(generated['application']['password']), 64)
            self.assertEqual(len(generated['substrate']['password']), 64)
            pgpass = Path(temporary) / '.pgpass'
            pgpass.write_text(
                f"127.0.0.1:5432:{config['database']}:{config['role']}:{'a' * 64}\n"
                f"127.0.0.1:5432:{config['substrate']['database']}:{config['substrate']['role']}:{'b' * 64}\n"
            )
            pgpass.chmod(0o600)
            reused = runtime.runtime_records(config)
            self.assertEqual(reused['application']['password'], 'a' * 64)
            self.assertEqual(reused['substrate']['password'], 'b' * 64)

    def test_nonroot_preflight_reports_privileged_check_requirement(self):
        with tempfile.TemporaryDirectory() as temporary:
            config = copy.deepcopy(CONFIG)
            manifest = Path(temporary) / 'manifest.json'
            manifest.write_text(json.dumps(config))
            output = io.StringIO()
            with patch.object(sys, 'argv', ['runtime.py', '--manifest', str(manifest), '--check']), \
                 patch.object(sys, 'stdout', output), patch.object(runtime.os, 'geteuid', return_value=1000), \
                 patch.object(runtime, 'preflight', return_value={}):
                runtime.main()
            receipt = json.loads(output.getvalue())
            self.assertEqual(receipt['credential_store'], 'requires_privileged_check')
            self.assertFalse(receipt['activated'])

    def test_manifest_selection_honors_explicit_process_and_machine_configuration(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            installed, process, explicit = (root / name for name in ('installed manifest.json', 'process.json', 'explicit.json'))
            for path in (installed, process, explicit):
                path.write_text('{}')
            machine = root / 'machine.env'
            machine.write_text('LAPLACE_RUNTIME_MANIFEST=' + str(installed) + '\n')
            with patch.dict(os.environ, {'LAPLACE_MACHINE_ENV': str(machine)}, clear=True):
                self.assertEqual(runtime.selected_manifest(), installed)
                with patch.dict(os.environ, {'LAPLACE_RUNTIME_MANIFEST': str(process)}):
                    self.assertEqual(runtime.selected_manifest(), process)
                    self.assertEqual(runtime.selected_manifest(explicit), explicit)
                machine.write_text('LAPLACE_RUNTIME_MANIFEST=/missing/declared-runtime.json\n')
                with self.assertRaisesRegex(ValueError, 'Missing declared'):
                    runtime.selected_manifest()
                machine.write_text('LAPLACE_RUNTIME_MANIFEST=relative.json\n')
                with self.assertRaisesRegex(ValueError, 'absolute path'):
                    runtime.selected_manifest()
                machine.write_text('')
                with patch.object(runtime.socket, 'gethostname', return_value='hart-server'):
                    self.assertEqual(runtime.selected_manifest(), RUNTIME / 'hart-server-runtime.json')
                with patch.object(runtime.socket, 'gethostname', return_value='not-a-declared-host'):
                    self.assertIsNone(runtime.selected_manifest())

    def test_application_connection_cannot_request_another_cluster(self):
        current = {'LAPLACE_INSTALL_PREFIX': CONFIG['prefix'], 'LAPLACE_PGDATA': CONFIG['database_data'],
                   'LAPLACE_PG_DIR': str(Path(CONFIG['pgbin']).parent), 'LAPLACE_ROLE': CONFIG['database_owner']}
        with patch.dict(os.environ, {}, clear=True), patch.object(runtime, 'declarations', return_value=current), \
             patch.object(runtime.socket, 'gethostname', return_value=CONFIG['host']), patch.object(runtime, 'checked') as command:
            runtime.validate_declaration(CONFIG)
            for key, value in {'LAPLACE_APP_DBNAME': 'another-db', 'LAPLACE_APP_PGDATA': '/another/cluster',
                               'LAPLACE_APP_PGPORT': '5433', 'LAPLACE_APP_PGHOST': 'remote-host'}.items():
                with self.subTest(key=key), patch.dict(os.environ, {key: value}):
                    with self.assertRaisesRegex(ValueError, 'differs from runtime declaration'):
                        runtime.validate_declaration(CONFIG)
            command.assert_not_called()

    def test_command_diagnostics_do_not_leak_into_public_exception(self):
        with self.assertRaises(runtime.CommandFailure) as failure:
            runtime.checked([sys.executable, '-c', "import sys; print('sensitive diagnostic',file=sys.stderr); sys.exit(1)"])
        self.assertNotIn('sensitive diagnostic', str(failure.exception))
        self.assertIn('sensitive diagnostic', failure.exception.diagnostics)

    def test_certificate_identity_key_and_renewal_contract(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            key, certificate = root / 'server.key', root / 'server.crt'
            runtime.TLS.command(['openssl', 'genpkey', '-algorithm', 'RSA', '-pkeyopt', 'rsa_keygen_bits:2048', '-out', str(key)])
            policy = copy.deepcopy(CONFIG['tls'])
            runtime.TLS.generate(certificate, key, policy)
            self.assertTrue(runtime.TLS.desired(certificate, key, policy))
            policy['ip_addresses'] = ['127.0.0.2']
            self.assertFalse(runtime.TLS.desired(certificate, key, policy))
            policy = copy.deepcopy(CONFIG['tls'])
            policy['renew_before_days'] = policy['valid_days'] + 1
            self.assertFalse(runtime.TLS.desired(certificate, key, policy))

    def test_wrong_host_never_runs_commands(self):
        with patch.object(runtime.socket, 'gethostname', return_value='another-host'), patch.object(runtime, 'checked') as run:
            with self.assertRaisesRegex(ValueError, 'another host'):
                runtime.preflight(CONFIG)
            run.assert_not_called()

    def test_application_database_is_never_the_recreated_substrate(self):
        self.assertNotEqual(CONFIG['database'], CONFIG['substrate']['database'])
        config = copy.deepcopy(CONFIG)
        config['database'] = config['substrate']['database']
        with self.assertRaisesRegex(ValueError, 'must be distinct'):
            runtime.validate(config)

    def test_substrate_logins_are_refused_by_the_application_database(self):
        argv = ['psql', '-U', 'substrate_role', '-d', CONFIG['substrate']['database'], '-f', '-']
        for stderr, refused in (('FATAL:  permission denied for database "laplace-app"', True),
                                ('FATAL:  no pg_hba.conf entry for host', True),
                                ('', False)):
            result = Mock(returncode=2 if stderr else 0, stderr=stderr)
            with self.subTest(stderr=stderr), patch.object(runtime.subprocess, 'run', return_value=result) as run:
                self.assertEqual(runtime.application_refused(argv, CONFIG['database']), refused)
                self.assertIn(CONFIG['database'], run.call_args.args[0])
                self.assertNotIn(CONFIG['substrate']['database'], run.call_args.args[0])

    def test_invalid_privilege_and_path_declarations(self):
        for change in ('role', 'pool', 'state', 'user'):
            config = copy.deepcopy(CONFIG)
            if change == 'role':
                config['substrate']['role'] = config['database_owner']
            elif change == 'pool':
                config['mcp']['pool_max'] = config['mcp']['connection_limit'] + 1
            elif change == 'state':
                config['mcp']['state'] = config['state']
            else:
                config['mcp']['user'] = 'root'
            with self.subTest(change=change), self.assertRaises(ValueError):
                runtime.validate(config)

    def test_failed_activation_restores_files_and_removes_only_new_dropin(self):
        with tempfile.TemporaryDirectory() as temporary:
            existing, created = Path(temporary) / 'api.env', Path(temporary) / 'dropin.conf'
            existing.write_text('original\n')
            existing.chmod(0o640)
            recovered = []
            with self.assertRaisesRegex(RuntimeError, 'injected readiness failure'):
                with runtime.SYNC.configuration_transaction([existing, created], lambda: recovered.append(existing.read_text())):
                    existing.write_text('changed\n')
                    created.write_text('new service identity\n')
                    raise RuntimeError('injected readiness failure')
            self.assertEqual(recovered, ['original\n'])
            self.assertEqual(existing.stat().st_mode & 0o777, 0o640)
            self.assertFalse(created.exists())

    def test_nested_helper_reuses_host_lock_without_releasing_parent(self):
        with tempfile.TemporaryDirectory() as temporary:
            lock_path = Path(temporary) / 'host.lock'
            with lock_path.open('a') as lock:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                config = {'database': 'fixture', 'role': 'runtime', 'admin_role': 'owner',
                          'password': 'a' * 64, 'client_address': '127.0.0.1', 'lock': str(lock_path),
                          'psql': '/no-executable', 'admin_socket': temporary, 'port': 5432}
                env = dict(os.environ, LAPLACE_HOST_LOCK_FD=str(lock.fileno()))
                command = [sys.executable, str(RUNTIME / 'database-role.py')]
                result = subprocess.run(command, input=json.dumps(config), text=True, capture_output=True,
                                        env=env, pass_fds=(lock.fileno(),), timeout=10)
                self.assertIn('FileNotFoundError', result.stderr)
                self.assertNotIn('BlockingIOError', result.stderr)
                with lock_path.open('a') as contender:
                    with self.assertRaises(BlockingIOError):
                        fcntl.flock(contender, fcntl.LOCK_EX | fcntl.LOCK_NB)
                other = Path(temporary) / 'other.lock'
                other.touch()
                config['lock'] = str(other)
                result = subprocess.run(command, input=json.dumps(config), text=True, capture_output=True,
                                        env=env, pass_fds=(lock.fileno(),), timeout=10)
                self.assertIn('different installation', result.stderr)
                self.assertNotIn('FileNotFoundError', result.stderr)

    def test_activate_uses_isolated_runtime_users_private_log_directory(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            prefix = root / 'opt'
            (prefix / 'app/logs').mkdir(parents=True)
            private_home = root / 'runtime-api'
            private_logs = private_home / 'logs'
            private_logs.mkdir(parents=True)
            uid = os.getuid()
            account = Mock(pw_uid=uid, pw_gid=os.getgid(), pw_dir=str(private_home))
            calls = []

            def fake_run(cmd, **kwargs):
                calls.append(cmd)
                return subprocess.CompletedProcess(cmd, 0, '', '')

            with patch.object(runtime.SYNC.pwd, 'getpwnam', return_value=account), \
                 patch.object(runtime.SYNC.subprocess, 'run', side_effect=fake_run):
                runtime.SYNC.activate('laplace-api', prefix, 'http://127.0.0.1:5187')
            verify_cmd = calls[1]
            state_arg = verify_cmd[verify_cmd.index('--state-file') + 1]
            self.assertEqual(state_arg, str(private_logs / 'substrate-selection-verification.json'))

            legacy_home = root / 'legacy-runner'
            legacy_home.mkdir(parents=True)
            legacy_account = Mock(pw_uid=uid, pw_gid=os.getgid(), pw_dir=str(legacy_home))
            calls.clear()
            with patch.object(runtime.SYNC.pwd, 'getpwnam', return_value=legacy_account), \
                 patch.object(runtime.SYNC.subprocess, 'run', side_effect=fake_run):
                runtime.SYNC.activate('laplace-runner', prefix, 'http://127.0.0.1:5187')
            verify_cmd = calls[1]
            state_arg = verify_cmd[verify_cmd.index('--state-file') + 1]
            self.assertEqual(state_arg, str(prefix / 'app/logs/substrate-selection-verification.json'))


if __name__ == '__main__':
    unittest.main()
