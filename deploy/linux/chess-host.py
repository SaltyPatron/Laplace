#!/usr/bin/env python3
"""Install and configure the monorepo chess controller using host-local secret files."""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import pwd
import re
import socket
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('identity_runtime', Path(__file__).with_name('identity-runtime.py'))
identity = importlib.util.module_from_spec(spec)
spec.loader.exec_module(identity)


def config(path):
    c = json.loads(Path(path).read_text())
    for key in ['user', 'service']:
        if not re.fullmatch(r'[a-z][a-z0-9-]+', c[key]):
            raise ValueError('Invalid chess installation identity: ' + key)
    return c


def render(c, directory, record):
    for field, destination in c['secret_files'].items():
        value = record.get(field)
        if not isinstance(value, str) or not value or '\x00' in value:
            raise ValueError('Credential field missing or invalid: ' + field)
        target = Path(destination['path'])
        user = destination.get('user')
        if destination.get('service'):
            if not re.fullmatch(r'[a-zA-Z0-9_-]+\.service', destination['service']):
                raise ValueError('Invalid credential consumer service.')
            user = identity.run(['systemctl', 'show', destination['service'], '--property=User', '--value']).strip()
            if not user or user == 'root':
                raise ValueError('Credential consumer must declare an unprivileged service user.')
        account = pwd.getpwnam(user)
        target.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
        os.chown(target.parent, account.pw_uid, account.pw_gid)
        identity.write(target, value, 0o600)
        os.chown(target, account.pw_uid, account.pw_gid)
        identity.run(['runuser', '-u', user, '--', 'test', '-r', str(target)])
    render_match_engines(c, record)
    identity.write(directory / 'render-receipt.json', json.dumps({'source': 'host-local', 'rendered_at': time.time(), 'fields': sorted(c['secret_files'])}))


def render_match_engines(c, record):
    selection = c.get('match_engines')
    if not selection:
        return
    connector = Path(selection['connector'])
    directory = Path(selection['directory'])
    service = c.get('api_service', '')
    if (not connector.is_absolute() or not connector.is_file() or not directory.is_absolute()
            or directory == directory.parent or not re.fullmatch(r'[a-zA-Z0-9_-]+\.service', service)):
        raise ValueError('Match engines require installed connector, private directory and API service declarations.')
    user = identity.run(['systemctl', 'show', service, '--property=User', '--value']).strip()
    if not user or user == 'root':
        raise ValueError('Match engines require an unprivileged API service.')
    account = pwd.getpwnam(user)
    profiles = {}
    for name, declared in selection['profiles'].items():
        field = declared['token_field']
        endpoint = urllib.parse.urlsplit(declared['endpoint'])
        if (not re.fullmatch(r'[a-zA-Z0-9_-]+', name) or not re.fullmatch(r'(uci_[a-z0-9_]+|[a-z0-9_]+_uci)_token', field)
                or endpoint.scheme != 'wss' or not endpoint.hostname or endpoint.username or endpoint.password
                or endpoint.query or endpoint.fragment or not re.fullmatch(r'[a-f0-9]{64}', record.get(field, ''))):
            raise ValueError('Invalid authenticated match engine profile: ' + name)
        profile = {key: declared[key] for key in ['label', 'implementation', 'environment', 'knowledge', 'endpoint']}
        profile.update(transport='websocket', tokenFile=str(directory / (name + '.token')))
        profiles[name] = profile
    directory.mkdir(parents=True, exist_ok=True, mode=0o700)
    os.chown(directory, account.pw_uid, account.pw_gid)
    os.chmod(directory, 0o700)
    for name, declared in selection['profiles'].items():
        path = directory / (name + '.token')
        identity.write(path, record[declared['token_field']], 0o600)
        os.chown(path, account.pw_uid, account.pw_gid)
    path = directory / 'connector.json'
    identity.write(path, json.dumps({'version': 1, 'profiles': profiles}, indent=2), 0o600)
    os.chown(path, account.pw_uid, account.pw_gid)
    identity.run(['runuser', '-u', user, '--', 'test', '-x', str(connector)])


def match_engine_environment(selection):
    return ('[Service]\n'
        + 'Environment=' + json.dumps('LAPLACE_CHESS_UCI_CONFIG=' + str(Path(selection['directory']) / 'connector.json')) + '\n'
        + 'Environment=' + json.dumps('LAPLACE_CHESS_UCI_CONNECTOR=' + selection['connector']) + '\n')


def load_local_secrets(c, secrets_path=None):
    if secrets_path:
        return json.loads(Path(secrets_path).read_text())
    record = {}
    for field, destination in c.get('secret_files', {}).items():
        target = Path(destination['path'])
        if target.is_file():
            record[field] = target.read_text().strip()
    return record


def configure_match_engines(c, source, engines, secrets_path=None):
    private = Path(c['directory']) / 'agent'
    if (os.geteuid() != 0 or c['host'] != socket.gethostname().lower().split('.')[0]
            or Path(source).resolve() != (private / 'installation.json').resolve()):
        raise ValueError('Run match-engine setup as root on the declared host using its retained installation.')
    candidate = dict(c, match_engines=json.loads(Path(engines).read_text()))
    record = load_local_secrets(candidate, secrets_path)
    render_match_engines(candidate, record)
    selection = candidate['match_engines']
    user = identity.run(['systemctl', 'show', c['api_service'], '--property=User', '--value']).strip()
    for name in selection['profiles']:
        identity.run(['runuser', '-u', user, '--', selection['connector'], 'verify', '--configuration',
            str(Path(selection['directory']) / 'connector.json'), '--profile', name])
    dropin = Path('/etc/systemd/system') / (c['api_service'] + '.d') / '96-chess-engines.conf'
    previous = {p: p.read_bytes() if p.exists() else None for p in [Path(source), private / 'chess-host.py', dropin]}
    try:
        identity.write(source, json.dumps(candidate, indent=2))
        identity.write(private / 'chess-host.py', Path(__file__).read_text(), 0o700)
        dropin.parent.mkdir(exist_ok=True)
        identity.write(dropin, match_engine_environment(selection), 0o644)
        identity.run(['systemctl', 'daemon-reload'])
        identity.run(['systemctl', 'restart', c['api_service']])
        identity.run(['systemctl', 'is-active', '--quiet', c['api_service']])
    except BaseException:
        for path, content in previous.items():
            if content is None:
                path.unlink(missing_ok=True)
            else:
                identity.write(path, content, 0o644 if path == dropin else 0o700 if path.name == 'chess-host.py' else 0o600)
        identity.run(['systemctl', 'daemon-reload'])
        identity.run(['systemctl', 'restart', c['api_service']])
        raise
    print(json.dumps({'host': c['host'], 'profiles': sorted(selection['profiles']),
        'credentials': 'host-local', 'configuration': str(Path(selection['directory']) / 'connector.json')}))


def arm_uci_delivery(c, units):
    dependency = c.get('uci_setup')
    trigger = c.get('restart_trigger')
    if not isinstance(dependency, dict) or not trigger:
        return None
    declared_path = Path(dependency.get('configuration', ''))
    if not declared_path.is_file():
        return None
    declared = json.loads(declared_path.read_text())
    configuration = Path(declared['configuration_directory'])
    installed_setup = configuration / 'setup.py'
    installed_json = configuration / 'installation.json'
    if not installed_setup.is_file() or not installed_json.is_file():
        return None
    refresh_trigger = str(Path(trigger).parent / 'refresh-uci')
    if not re.fullmatch(r'/[a-zA-Z0-9_./-]+', refresh_trigger):
        raise ValueError('Invalid UCI refresh trigger.')
    service = declared['service']
    if not re.fullmatch(r'[a-z][a-z0-9-]+', service):
        raise ValueError('Invalid UCI service identity.')
    for path in (installed_setup, installed_json):
        if not re.fullmatch(r'/[a-zA-Z0-9_./-]+', str(path)):
            raise ValueError('Invalid installed UCI path: ' + str(path))
    unit = 'laplace-mono-uci-render'
    command = '/usr/bin/python3 ' + str(installed_setup) + ' --refresh ' + str(installed_json)
    identity.write(units / (unit + '.service'),
        '[Unit]\nDescription=Re-render the Laplace UCI connector after delivery\n[Service]\nType=oneshot\nExecStart=' + command + '\n', 0o644)
    identity.write(units / (unit + '.path'),
        '[Unit]\nDescription=Laplace UCI connector delivery render request\n[Path]\nPathChanged=' + refresh_trigger + '\n[Install]\nWantedBy=multi-user.target\n', 0o644)
    identity.write(configuration / 'delivery.json', json.dumps({
        'service': service + '.service', 'trigger': refresh_trigger, 'unit': unit + '.path'}), 0o644)
    return unit


def install(c, source, secrets_path=None):
    if os.geteuid() != 0:
        raise ValueError('Run the host installation with sudo.')
    if c['host'] != socket.gethostname().lower().split('.')[0]:
        raise ValueError('Chess installation belongs to another host.')
    if c.get('uci_setup'):
        dependency = c['uci_setup']
        command = ['/usr/bin/python3', dependency['script'], '--installation', dependency['configuration']]
        identity.run(command)
    directory, state = Path(c['directory']), Path(c['state'])
    for path in [directory, state]:
        if not path.is_absolute() or path.is_symlink() or '..' in path.parts or len(path.parts) < 3:
            raise ValueError('Invalid installation directory: ' + str(path))
    try:
        account = pwd.getpwnam(c['user'])
    except KeyError:
        identity.run(['useradd', '--system', '--home-dir', str(state), '--shell', '/usr/sbin/nologin', c['user']])
        account = pwd.getpwnam(c['user'])
    directory.mkdir(parents=True, exist_ok=True, mode=0o755)
    state.mkdir(parents=True, exist_ok=True, mode=0o700)
    os.chown(state, account.pw_uid, account.pw_gid)
    state.chmod(0o700)
    for subdir in ('games', 'work', 'secrets'):
        sub = state / subdir
        sub.mkdir(parents=True, exist_ok=True, mode=0o700)
        os.chown(sub, account.pw_uid, account.pw_gid)
        sub.chmod(0o700)
    private = directory / 'agent'
    private.mkdir(exist_ok=True, mode=0o700)
    private.chmod(0o700)
    cleaned = {k: v for k, v in c.items() if k not in ('address', 'record', 'role', 'certificate_export')}
    if isinstance(cleaned.get('uci_setup'), dict):
        cleaned['uci_setup'] = {k: v for k, v in cleaned['uci_setup'].items() if k != 'enrollment'}
    identity.write(private / 'installation.json', json.dumps(cleaned, indent=2))
    for name in ['chess-host.py', 'identity-runtime.py']:
        identity.write(private / name, Path(__file__).with_name(name).read_text(), 0o700)
    for filename, content in c.get('public_files', {}).items():
        if Path(filename).name != filename:
            raise ValueError('Public configuration must remain inside the installation directory.')
        identity.write(directory / filename, content if isinstance(content, str) else json.dumps(content, indent=2), 0o644)
    if secrets_path:
        render(c, private, json.loads(Path(secrets_path).read_text()))
    else:
        for field, destination in c.get('secret_files', {}).items():
            if not Path(destination['path']).is_file():
                raise ValueError('Missing host-local credential file for ' + field + ': ' + destination['path'])
    units = Path('/etc/systemd/system')
    for argument in c.get('command', []):
        if not re.fullmatch(r'/[a-zA-Z0-9_./-]+', argument):
            raise ValueError('Runtime command must contain absolute executable/file paths.')
    effective_env = dict(c.get('environment', {}))
    effective_env.setdefault('LAPLACE_CHESS_GAMES', str(state / 'games'))
    effective_env.setdefault('LAPLACE_WORK', str(state / 'work'))
    effective_env.setdefault('LAPLACE_INSTALL_PREFIX', '/opt/laplace')
    effective_env.setdefault('LAPLACE_TIER0', '/opt/laplace/share/laplace/tier0.bin')
    effective_env.setdefault('LAPLACE_HIGHWAY', '/opt/laplace/share/laplace/highway.bin')
    effective_env.setdefault('LAPLACE_CHESS', '/opt/laplace/share/laplace/tier0.chess')
    effective_env.setdefault('LAPLACE_RECIPES', '/opt/laplace/share/laplace/recipes')
    effective_env.setdefault('LAPLACE_MANIFEST', '/opt/laplace/share/laplace/manifest')
    environment = ''.join('Environment=' + json.dumps(k + '=' + v) + '\n' for k, v in effective_env.items())
    files = ''.join('EnvironmentFile=' + p + '\n' for p in c.get('environment_files', []))
    unit = f'[Unit]\nDescription=Laplace monorepo Lichess profile controller\nAfter=network-online.target\n[Service]\nUser={c["user"]}\nGroup={c["user"]}\nUMask=0077\nWorkingDirectory={state}\n{environment}{files}ExecStart=' + ' '.join(c.get('command', []))
    unit += f'\nRestart=on-failure\nRestartSec=5\nTimeoutStopSec=40\nNoNewPrivileges=true\nProtectSystem=strict\nProtectHome=true\nReadWritePaths={state}\n[Install]\nWantedBy=multi-user.target\n'
    if c.get('command'):
        identity.write(units / (c['service'] + '.service'), unit, 0o644)
        trigger = c.get('restart_trigger')
        if not trigger or not re.fullmatch(r'/[a-zA-Z0-9_./-]+', trigger) or not Path(trigger).parent.is_dir():
            raise ValueError('Declare a restart_trigger inside the installed runner lock directory.')
        restart = c['service'] + '-restart'
        identity.write(units / (restart + '.service'), '[Unit]\nDescription=Restart the declared monorepo chess controller after delivery\n[Service]\nType=oneshot\nExecStart=/usr/bin/systemctl restart ' + c['service'] + '.service\n', 0o644)
        identity.write(units / (restart + '.path'), '[Unit]\nDescription=Monorepo chess delivery restart request\n[Path]\nPathChanged=' + trigger + '\n[Install]\nWantedBy=multi-user.target\n', 0o644)
        identity.write(directory / 'deployment.json', json.dumps({'service': c['service'] + '.service', 'trigger': trigger}), 0o644)
    uci_render = arm_uci_delivery(c, units)
    identity.run(['systemctl', 'daemon-reload'])
    if c.get('command'):
        identity.run(['systemctl', 'enable', '--now', restart + '.path'])
    if uci_render:
        identity.run(['systemctl', 'enable', '--now', uci_render + '.path'])
    if c.get('command'):
        identity.run(['systemctl', 'enable', c['service'] + '.service'])
        identity.run(['systemctl', 'restart', c['service'] + '.service'])
    status = {}
    if c.get('health_url') and c.get('health_token_file'):
        for _ in range(20):
            try:
                token = Path(c['health_token_file']).read_text().strip()
                request = urllib.request.Request(c['health_url'], headers={'Authorization': 'Bearer ' + token})
                with urllib.request.urlopen(request, timeout=2) as response:
                    status = json.load(response)
                    if response.status == 200:
                        break
            except OSError:
                time.sleep(.5)
        else:
            raise RuntimeError('Installed controller did not answer its authenticated status request.')
    if c.get('api_service'):
        if not re.fullmatch(r'[a-zA-Z0-9_-]+\.service', c['api_service']):
            raise ValueError('Invalid API service identity.')
        dropin = units / (c['api_service'] + '.d')
        dropin.mkdir(exist_ok=True)
        identity.write(dropin / '95-lichess-control.conf', '[Service]\nEnvironment=LAPLACE_LICHESS_CONTROL_CLIENT=' + str(directory / 'api-client.json') + '\n', 0o644)
        if c.get('match_engines'):
            identity.write(dropin / '96-chess-engines.conf', match_engine_environment(c['match_engines']), 0o644)
        identity.run(['systemctl', 'daemon-reload'])
        identity.run(['systemctl', 'restart', c['api_service']])
    if c.get('nginx_server_file'):
        site = Path(c['nginx_server_file'])
        snippet = Path('/etc/nginx/laplace-mono/lichess-control.location.conf')
        snippet.parent.mkdir(exist_ok=True, mode=0o755)
        original = site.read_text()
        old_snippet = snippet.read_bytes() if snippet.exists() else None
        upstream = c['health_url'].removesuffix('/status')
        if not re.fullmatch(r'http://127\.0\.0\.1:[0-9]+', upstream):
            raise ValueError('Controller ingress requires a loopback upstream.')
        try:
            identity.write(snippet, 'location /internal/laplace-mono/lichess/ {\n    allow 100.64.0.0/10;\n    deny all;\n    proxy_pass ' + upstream + '/;\n    proxy_http_version 1.1;\n    proxy_buffering off;\n}\n', 0o644)
            include = '    include /etc/nginx/laplace-mono/*.location.conf;'
            if include.strip() not in original:
                updated, count = re.subn(r'(server_name[^;]+;)', r'\1\n' + include, original)
                if count != 1:
                    raise ValueError('Expected one declared server for controller ingress.')
                identity.write(site, updated, 0o644)
            identity.run(['nginx', '-t'])
            identity.run(['systemctl', 'reload', 'nginx'])
        except BaseException:
            identity.write(site, original, 0o644)
            if old_snippet is None:
                snippet.unlink(missing_ok=True)
            else:
                identity.write(snippet, old_snippet, 0o644)
            raise
    print(json.dumps({'host': c['host'], 'controller': status.get('controller'), 'phase': status.get('phase'), 'selection': status.get('selection'), 'credentials': 'host-local'}))


def configure_routing(c, source, routing_path):
    if os.geteuid() != 0 or c['host'] != socket.gethostname().lower().split('.')[0]:
        raise ValueError('Run routing setup as root on its declared host.')
    directory = Path(c['directory'])
    if Path(source).resolve() != (directory / 'agent/installation.json').resolve():
        raise ValueError('Routing setup requires the retained installation declaration, so later setup preserves the selected routes.')
    deployed = directory / 'controller.json'
    previous = json.loads(deployed.read_text())
    candidate = dict(previous, version=2, profiles={}, routing=json.loads(Path(routing_path).read_text()))
    temporary = directory / 'controller.pending.json'
    old_installation = Path(source).read_bytes()
    old_controller = deployed.read_bytes()
    token = Path(previous['tokenFile']).read_text().strip()
    origin = c['health_url'].rsplit('/', 1)[0]

    def request(route, body=None):
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(origin + '/' + route, data=data,
            headers={'Authorization': 'Bearer ' + token, 'Content-Type': 'application/json'})
        with urllib.request.urlopen(req, timeout=10) as response:
            return json.load(response)

    def select(selected, revision):
        return request('selection', dict(profile=selected.get('profile'), readSource=selected.get('readSource'),
            recordingTarget=selected.get('recordingTarget'), expectedRevision=revision, actor='installation-routing'))

    def ready(selected):
        for _ in range(120):
            try:
                current = request('status')
                if current['selection']['revision'] != selected['selection']['revision']:
                    raise ValueError('Selection changed concurrently; preserving the operator selection.')
                if current['phase'] == 'failed':
                    raise ValueError(current.get('error') or 'Controller activation failed.')
                if current['phase'] == 'off' and selected['selection']['profile'] is None:
                    return current
                if current['phase'] == 'running' and (current.get('bot') or {}).get('connected'):
                    return current
            except (OSError, urllib.error.URLError):
                pass
            time.sleep(1)
        raise RuntimeError('Controller did not reach its selected routing state.')

    try:
        identity.write(temporary, json.dumps(candidate, indent=2), 0o644)
        environment = [k + '=' + v for k, v in c['environment'].items()]
        identity.run(['runuser', '-u', c['user'], '--', 'env', *environment, *c['command'],
            '--verify-routing', str(temporary), '--selection', previous['stateFile']])
        original = request('status')['selection']
        restored = dict(original)
        if original.get('profile') and not original.get('readSource'):
            mapping = candidate['routing'].get('legacySelections', {}).get(original['profile'])
            if not mapping:
                raise ValueError('Declare the original read/write destination before upgrading this combined profile.')
            restored.update(mapping)
        off = select({}, original['revision'])
        print('Draining the shared bot before applying independent routing...', flush=True)
        for _ in range(1800):
            status = request('status')
            if status['selection']['revision'] != off['selection']['revision']:
                raise ValueError('Selection changed during drain; no routing configuration was changed.')
            if status['phase'] == 'off':
                break
            time.sleep(1)
        else:
            select(original, off['selection']['revision'])
            raise RuntimeError('Games are still active; original selection restored and no routing configuration changed.')
        try:
            c['public_files']['controller.json'] = candidate
            identity.write(deployed, json.dumps(candidate, indent=2), 0o644)
            identity.write(Path(source), json.dumps(c, indent=2))
            identity.run(['systemctl', 'restart', c['service'] + '.service'])
            ready(off)
            selected = select(restored, off['selection']['revision'])
            status = ready(selected)
        except Exception:
            try:
                current = request('status')
            except (OSError, urllib.error.URLError):
                current = None
            if current and current['selection'].get('actor') != 'installation-routing':
                raise
            identity.run(['systemctl', 'stop', c['service'] + '.service'])
            identity.write(deployed, old_controller, 0o644)
            identity.write(Path(source), old_installation)
            state = Path(previous['stateFile'])
            reverted = dict(off['selection'], revision=(current or off)['selection']['revision'])
            identity.write(state, json.dumps(reverted))
            account = pwd.getpwnam(c['user'])
            os.chown(state, account.pw_uid, account.pw_gid)
            identity.run(['systemctl', 'start', c['service'] + '.service'])
            ready({'selection': reverted})
            ready(select(original, reverted['revision']))
            raise
        receipt = {'verified_utc': time.time(), 'controller': status['controller'], 'phase': status['phase'],
            'selection': status['selection'], 'routing': status['routing']}
        identity.write(Path(c['state']) / 'routing-installation.json', json.dumps(receipt, indent=2))
        print(json.dumps(receipt))
    finally:
        temporary.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('operation', choices=['install', 'render', 'configure-routing', 'configure-match-engines'])
    parser.add_argument('--configuration', required=True)
    parser.add_argument('--secrets', help='Local JSON file containing chess credentials')
    parser.add_argument('--routing')
    parser.add_argument('--engines')
    args = parser.parse_args()
    c = config(args.configuration)
    if args.operation == 'configure-match-engines':
        if not args.engines:
            parser.error('Match-engine setup requires --engines <declaration.json>.')
        configure_match_engines(c, args.configuration, args.engines, args.secrets)
    elif args.operation == 'configure-routing':
        if not args.routing:
            parser.error('Routing setup requires --routing <declaration.json>.')
        configure_routing(c, args.configuration, args.routing)
    elif args.operation == 'install':
        install(c, args.configuration, args.secrets)
    else:
        if not args.secrets:
            parser.error('render requires --secrets <local.json>.')
        render(c, Path(c['directory']) / 'agent', json.loads(Path(args.secrets).read_text()))


if __name__ == '__main__':
    main()
