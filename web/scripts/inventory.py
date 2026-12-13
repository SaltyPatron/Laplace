"""Run after building OpenAICompat. Inventory evidence, never an authorization policy."""
from pathlib import Path
from collections import Counter
import json
import re
import subprocess
import sys

root = Path(__file__).resolve().parents[2]
files = {path: (root / path).read_text(encoding='utf8') for path in
         subprocess.check_output(['git', 'ls-files', 'web/src', 'app'], cwd=root, text=True).splitlines()
         if path.endswith(('.tsx', '.ts', '.cs')) and not re.search(r'Tests/|stories\.|\.test\.|\.spec\.', path)}
rows = []
api_host = 'Laplace.Endpoints.OpenAICompat'


def location(path, match):
    return path + '#' + str(files[path].count('\n', 0, match.start()) + 1)


def add(kind, audience, path, target, source, condition):
    rows.append((kind, audience, path, target, source, condition))


for file, base in [('App.tsx', ''), ('explore/ExploreView.tsx', '/explore'), ('chess/db/ChessDbView.tsx', '/chess'),
                   ('chess/lab/LabView.tsx', '/lab'), ('compete/EventsView.tsx', '/events')]:
    file = 'web/src/' + file
    for match in re.finditer(r'<Route\s+(?:path="([^"]+)"|index)\s+element=\{\s*\(?\s*<(\w+)', files[file]):
        path = base + ('/' if base and match[1] else '') + (match[1] or '')
        audience = 'operator' if path == '/operator' else 'developer' if path == '/developers' else (
            'contextual' if ':' in path or match[2].endswith(('Navigate', 'Redirect')) else 'user-facing')
        add('route', audience, path, match[2], location(file, match), 'Preserve URL and verify effective access')

for file, url in [('admin/AdminView.tsx', '/operator?section='), ('auth/SettingsView.tsx', '/settings?section='),
                  ('explore/entity/EntityTabPanel.tsx', '/explore/entity/:idHex?inspect=1&detail=')]:
    file = 'web/src/' + file
    match = re.search(r'const (?:SECTIONS|TAB_IDS).*?= \[([^\]]+)\]', files[file])
    for section in re.findall("'([^']+)'", match[1]):
        permission = re.search("id: '" + section + "'.*?permission: '([^']+)'", files[file])
        add('section', 'operator' if url.startswith('/operator') else 'contextual', url + section, section,
            location(file, match), permission[1] if permission else 'Check principal and workspace')
file = 'web/src/arena/ArenaView.tsx'
for match in re.finditer("id: '([^']+)', label: '([^']+)'", files[file]):
    add('section', 'user-facing', '/arena/' + match[1].replace('_', '-'), match[2], location(file, match), 'Explicit start')


def normalize(path):
    return re.sub(r'\$?\{[^}]*\}', '{}', path.split('?')[0]).rstrip('/')


clients = {}
handlers = {}
for file, source in files.items():
    if file.startswith('web/'):
        for match in re.finditer(r"""['"` ](/(?:v1/|chess/|health|diagnostics/)[^'"`\s]*)""", source):
            clients.setdefault(normalize(match[1]), location(file, match))
        continue
    for match in re.finditer(r'\.Map(Get|Post|Put|Delete|Patch|Methods)\(\s*\$?"(/[^"]*)"(?:, \[([^\]]+)\])?', source):
        host = file.split('/')[1]
        methods = re.findall('"([A-Z]+)"', match[3]) if match[1] == 'Methods' else [match[1].upper()]
        paths = ['/chess/lichess/start', '/chess/lichess/stop'] if match[2] == '/chess/lichess/{action}' else [match[2]]
        for verb in methods:
            for path in paths:
                key = (verb, normalize(path))
                if host == api_host and match[1] != 'Methods':
                    if key in handlers:
                        raise ValueError('Ambiguous mapping ' + str(key))
                    handlers[key] = (path, location(file, match))
                else:
                    add('host', 'integration', verb + ' ' + path, host, location(file, match), 'Check enabled host and transport policy')

spec = json.loads((root / 'web/openapi/openapi.json').read_text(encoding='utf8'))['paths']
operations = {(method.upper(), normalize(path)): path for path, methods in spec.items() for method in methods
              if method in ('get', 'put', 'delete', 'post', 'patch', 'options', 'head')}
for key in sorted(operations.keys() | handlers.keys()):
    verb, norm = key
    path, source = handlers.get(key, (operations.get(key), 'unresolved'))
    audience, scope = 'integration', 'Check method and server authority'
    if path == '/diagnostics/client' and key in handlers:
        audience, scope = 'integration', 'Intentionally excluded from OpenAPI. Rate limited client diagnostic'
    elif key not in operations or key not in handlers:
        audience, scope = 'unresolved', '#2112 reconcile generated spec and host before cleanup'
    elif path in ('/chess/lichess/start', '/chess/lichess/stop'):
        audience, scope = 'retired', '410 retained for compatibility. Use /chess/lichess/selection'
    elif path.startswith(('/v1/admin/', '/v1/recipe-studio/', '/v1/billing/operator/')):
        audience, scope = 'operator', 'Check PlatformPolicy or billing operator rules'
    elif path == '/v1/op':
        audience, scope = 'developer', 'Dynamic installed operation. Check operation policy and signature'
    elif path.startswith(('/v1/account', '/v1/auth/', '/v1/billing/', '/v1/content')):
        audience, scope = 'contextual', 'Check principal, membership and endpoint guards'
    elif path.startswith(('/v1/embeddings', '/v1/rerank', '/v1/models', '/v1/completions')):
        audience = 'developer'
    elif norm in clients:
        audience = 'contextual'
    client = clients.get(norm, 'Direct API or dynamic client')
    if path.startswith('/v1/account/receipts/'):
        client = clients['/v1/account/receipts'] + ' (review/remove)'
    if path.startswith('/v1/auth/conversations/receipts/'):
        client = 'web/src/explore/walk (dynamic receipt address)'
    add('http', audience, verb + ' ' + path, client, source, scope)

file = 'app/Laplace.Mcp/SubstrateTools.cs'
for match in re.finditer(r'^        new\("([^"]+)", "([^"]+)"', files[file], re.M):
    detail = 'Check tools/list for this principal'
    policy = {
        'chat': 'HTTP conversation authority, quote and firmware',
        'ingest': 'ingestion.manage', 'reindex': 'ingestion.manage',
        'pipeline': 'platform.read', 'source_status': 'platform.read',
        'op': 'dynamic PlatformPolicy.ForOperation and installed signature',
        'feedback': 'attestation capability for observation', 'witness': 'attestation capability for observation',
        'ask': 'external provider credentials. Calling this tool may send content externally',
    }.get(match[1])
    if policy:
        detail += '. API host checks ' + policy + ' (see EndpointMappings.Mcp.Chat.cs and tool implementation)'
    audience = 'operator' if match[1] in ('ingest', 'reindex', 'pipeline', 'source_status') else 'integration'
    add('tool', audience, match[1], match[2], location(file, match), detail)

output = root / 'web/surface-inventory.tsv'
content = 'kind\taudience\taddress\tdestination or candidate client\tdeclaration\tscope or disposition\n'
content += ''.join('\t'.join(row) + '\n' for row in sorted(rows))
print(dict(Counter(row[0] for row in rows)), 'OpenAPI', len(operations))
if '--check' in sys.argv:
    if output.read_text(encoding='utf8') != content:
        sys.exit('Rebuild OpenAICompat and regenerate the inventory')
else:
    output.write_text(content, encoding='utf8')
