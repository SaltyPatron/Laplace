#!/usr/bin/env python3
"""Install and verify host-local browser identity configuration for laplace-api."""
import argparse
from datetime import datetime, timezone
import fcntl
import json
import os
from pathlib import Path
import re
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request

KEYS = ('google_client_id', 'google_client_secret', 'microsoft_client_id', 'microsoft_client_secret')


def run(args, payload=None):
    result = subprocess.run(args, input=payload, text=True, capture_output=True, timeout=90)
    if result.returncode:
        raise RuntimeError('Command failed: ' + ' '.join(args[:2]))
    return result.stdout


def write(path, value, mode=0o600):
    path = Path(path)
    raw = value.encode() if isinstance(value, str) else value
    if path.is_symlink():
        raise ValueError('Refusing a symlink at ' + str(path))
    if path.exists() and path.read_bytes() == raw:
        path.chmod(mode)
        return False
    fd, temporary = tempfile.mkstemp(prefix='.identity-', dir=path.parent)
    try:
        with os.fdopen(fd, 'wb') as stream:
            os.fchmod(stream.fileno(), mode)
            stream.write(raw)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
    return True


def validate_record(record):
    for key in KEYS:
        value = record.get(key)
        if not isinstance(value, str) or not value or any(ord(c) < 33 or ord(c) > 126 for c in value):
            raise ValueError('Missing or invalid provider field: ' + key)
    return record


def read_identity_env(path):
    record = {}
    for line in Path(path).read_text(encoding='utf-8').splitlines():
        key, sep, value = line.partition('=')
        if not sep:
            continue
        k = key.strip()
        if k.startswith('LAPLACE_AUTH_'):
            name = k[len('LAPLACE_AUTH_'):].lower()
            if name in KEYS:
                raw = value.strip()
                record[name] = json.loads(raw) if raw.startswith('"') else raw
    return validate_record(record)


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def verify_application(config, record):
    opener = urllib.request.build_opener(NoRedirect)
    origin_url = os.environ.get('LAPLACE_PUBLIC_BASE_URL') or config['origin']
    for attempt in range(30):
        try:
            with urllib.request.urlopen(config['api_url'] + '/health', timeout=3) as response:
                if response.status != 200:
                    raise RuntimeError('Application health failed')
            for provider in ('google', 'microsoft'):
                origin = urllib.parse.urlsplit(origin_url)
                login_path = '/v1/auth/login/' + provider
                for hop in range(2):
                    req = urllib.request.Request(config['api_url'] + login_path,
                        headers={'Host': origin.netloc, 'X-Forwarded-Host': origin.netloc, 'X-Forwarded-Proto': origin.scheme})
                    try:
                        opener.open(req, timeout=3)
                    except urllib.error.HTTPError as redirect:
                        target = urllib.parse.urlsplit(redirect.headers.get('Location', ''))
                        query = urllib.parse.parse_qs(target.query)
                        if redirect.code in (302, 303) and query.get('client_id') == [record[provider + '_client_id']]:
                            break
                        if hop == 0 and redirect.code in (301, 302, 303, 307, 308) and target.path == login_path and target.netloc:
                            origin = target
                            continue
                        raise RuntimeError('Application has not loaded the selected ' + provider + ' client')
                    else:
                        raise RuntimeError('Application did not start provider authentication')
            return
        except (OSError, RuntimeError):
            if attempt == 29:
                raise RuntimeError('Application health or provider activation failed') from None
            time.sleep(1)


def refresh(config, directory, record=None, source='host-local'):
    if record is None:
        candidate = directory / 'candidate.json'
        record = validate_record(json.loads(candidate.read_text())) if candidate.is_file() else read_identity_env(directory / 'identity.env')
    else:
        record = validate_record(record)
    rendered = ''.join('LAPLACE_AUTH_' + key.upper() + '=' + json.dumps(record[key]) + '\n' for key in KEYS)
    target = directory / 'identity.env'
    lock = Path(config['lock'])
    with lock.open('a') as handle:
        mask = os.umask(0o002)
        try:
            turnstile = open(str(lock) + '.turnstile', 'a')
        finally:
            os.umask(mask)
        with turnstile:
            fcntl.flock(turnstile, fcntl.LOCK_EX)
            fcntl.flock(handle, fcntl.LOCK_EX)
        previous = target.read_bytes() if target.exists() else None
        changed = write(target, rendered)
        try:
            if changed:
                run(['systemctl', 'restart', config['api_service']])
            verify_application(config, record)
        except Exception:
            if changed:
                if previous is None:
                    target.unlink(missing_ok=True)
                else:
                    write(target, previous)
                run(['systemctl', 'restart', config['api_service']])
            raise
        receipt = {'verified_utc': datetime.now(timezone.utc).isoformat(), 'host': config['host'],
                   'google_client_id': record['google_client_id'],
                   'changed': changed, 'application_provider_configuration': 'verified', 'source': source}
        write(directory / 'receipt.json', json.dumps(receipt, indent=2) + '\n', 0o644)
    print(json.dumps(receipt))


def install(args):
    if os.geteuid() != 0:
        raise ValueError('Identity installation requires root')
    directory = Path(args.directory)
    source = Path(args.enrollment) if args.enrollment else directory / 'config.json'
    config = json.loads(source.read_text())
    if socket.gethostname().lower().split('.')[0] != config['host']:
        raise ValueError('Identity configuration belongs to a different host')
    if not re.fullmatch(r'[a-zA-Z0-9_-]+\.service', config['api_service']):
        raise ValueError('Invalid application service')
    for path in (str(directory), config['lock']):
        if not re.fullmatch(r'/[a-zA-Z0-9_./-]+', path) or '..' in Path(path).parts:
            raise ValueError('Unsafe identity installation path')
    directory.mkdir(parents=True, exist_ok=True, mode=0o700)
    if directory.is_symlink() or directory.stat().st_uid != 0:
        raise ValueError('Identity configuration must be a root-owned real directory')
    directory.chmod(0o700)
    record = validate_record(config['credentials']) if 'credentials' in config else read_identity_env(directory / 'identity.env')
    public_config = {k: v for k, v in config.items() if k != 'credentials'}
    write(directory / 'config.json', json.dumps(public_config, indent=2) + '\n')
    write(directory / 'identity-runtime.py', Path(__file__).read_bytes(), 0o700)
    dropin = Path('/etc/systemd/system') / (config['api_service'] + '.d')
    dropin.mkdir(exist_ok=True)
    write(dropin / '90-managed-identity.conf', '[Unit]\nAfter=network-online.target\n'
          '[Service]\nEnvironmentFile=-' + str(directory / 'identity.env') + '\n', 0o644)
    run(['systemctl', 'daemon-reload'])
    refresh(public_config, directory, record=record, source='host-local')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=('install', 'refresh', 'verify'))
    parser.add_argument('--enrollment', help='Local JSON file containing host metadata and optional provider credentials')
    parser.add_argument('--directory', default='/etc/laplace-mono/identity')
    args = parser.parse_args()
    if args.operation == 'install':
        install(args)
        return
    directory = Path(args.directory)
    cfg_path = directory / 'config.json'
    config = json.loads(cfg_path.read_text())
    if args.operation == 'refresh':
        refresh(config, directory)
    else:
        if directory.stat().st_uid != 0 or directory.stat().st_mode & 0o777 != 0o700:
            raise ValueError('Identity directory permissions differ from root-only 0700')
        env_path = directory / 'identity.env'
        info = env_path.lstat()
        if env_path.is_symlink() or info.st_uid != 0 or info.st_mode & 0o777 != 0o600:
            raise ValueError('Identity file permissions differ from root-only 0600: identity.env')
        record = read_identity_env(env_path)
        verify_application(config, record)
        print(json.dumps({'host': config['host'], 'host_local_identity_and_application': 'passed',
                          'google_client_id': record['google_client_id']}))


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        raise SystemExit('Browser identity operation failed: ' + str(error) if isinstance(error, (RuntimeError, ValueError))
                         else 'Browser identity operation failed: ' + type(error).__name__) from None
