#!/usr/bin/env bash
set -euo pipefail
: "${TMPDIR:?set TMPDIR to build scratch}"
root=$(cd "$(dirname "$0")/.." && pwd)
work=$(mktemp -d "$TMPDIR/app-migration-check.XXXXXX")
export ROOT="$root"
unset LAPLACE_PLATFORM_OWNER_POLICY_FILE
export LAPLACE_WORK_ROOT="$work/no-owner-policy"
trap 'rm -rf "$work"' EXIT
sed -n '/^revision() {/,/^}/p; /^phase_migrate_app() {/,/^}/p' "$root/deploy/linux/site.sh" > "$work/functions.sh"
mkdir -p "$work/stage/app/wwwroot" "$work/stage/app/migrations/db/schema"
revision=1111111111111111111111111111111111111111
printf '%s\n' "$revision" > "$work/stage/app/.laplace-source-revision"
printf '%s\n' "$revision" > "$work/stage/app/wwwroot/.laplace-web-source-revision"
cat > "$work/run.sh" <<'SCRIPT'
set -euo pipefail
fail() { echo "$*" >&2; exit 1; }
source "$SITE_WORK/functions.sh"
mkdir -p "$SITE_WORK/bin"
cat > "$SITE_WORK/bin/dotnet" <<'DOTNET'
#!/usr/bin/env bash
  [[ "$1" == "$SITE_WORK/stage/app/migrations/Laplace.Migrations.dll" ]] || exit 13
  printf '%s\n' "$2" >> "$SITE_WORK/order"
  case "$2" in
    app-up) exit "${MIGRATION_EXIT:-0}" ;;
    app-check) exit "${CHECK_EXIT:-0}" ;;
    *) exit 14 ;;
  esac
DOTNET
chmod +x "$SITE_WORK/bin/dotnet"
export PATH="$SITE_WORK/bin:$PATH"
phase_migrate_app
printf 'publish\n' >> "$SITE_WORK/order"
SCRIPT
export SITE_WORK="$work" GITHUB_SHA="$revision"
if env -u LAPLACE_APP_DB bash "$work/run.sh" > "$work/result" 2>&1; then echo 'FAIL accepted missing application database'; exit 1; fi
[[ ! -e "$work/order" ]]
echo 'PASS missing application database blocks migration and publication'
if LAPLACE_APP_DB=fixture MIGRATION_EXIT=1 bash "$work/run.sh" > "$work/result" 2>&1; then echo 'FAIL accepted migration failure'; exit 1; fi
[[ "$(cat "$work/order")" == app-up ]]
echo 'PASS failed migration blocks publication'
rm "$work/order"
if LAPLACE_APP_DB=fixture CHECK_EXIT=1 bash "$work/run.sh" > "$work/result" 2>&1; then echo 'FAIL accepted application drift'; exit 1; fi
[[ "$(cat "$work/order")" == $'app-up\napp-check' ]]
echo 'PASS failed schema verification blocks publication'
rm "$work/order"
LAPLACE_APP_DB=fixture bash "$work/run.sh"
[[ "$(cat "$work/order")" == $'app-up\napp-check\npublish' ]]
echo 'PASS successful staged migration precedes publication'
# Receiving a release must not replace serving caches before migrations succeed.
sed -n '/^site_caches=/p; /^prepare_connector() {/,/^}/p; /^runtime_inventory() {/,/^}/p; /^record_runtime() (/,/^)/p; /^verify_runtime() {/,/^}/p; /^phase_receive() {/,/^}/p; /^verify_cli_package() {/,/^}/p' "$root/deploy/linux/site.sh" >> "$work/functions.sh"
mkdir -p "$work/bundle/app/wwwroot" "$work/bundle/share/laplace" "$work/installed/share/laplace"
cp "$work/stage/app/.laplace-source-revision" "$work/bundle/app/"
cp "$work/stage/app/wwwroot/.laplace-web-source-revision" "$work/bundle/app/wwwroot/"
for file in wwwroot/index.html Laplace.Endpoints.OpenAICompat.dll mcp-runtime/Laplace.Endpoints.Mcp.dll \
    migrations/Laplace.Migrations.dll lichess-runtime/Laplace.Endpoints.Lichess.dll cli/Laplace.Cli.dll \
    bin/lpm uci/laplace-uci uci-connector/laplace-uci-connect uci-connector/revision.txt \
    uci-connector/setup.py uci-connector/installations/{hart-server,hart-prod}.json \
    {.,cli,mcp-runtime}/share/laplace/{firmware/program.firmware,manifest/banks.tsv}; do
  mkdir -p "$work/bundle/app/$(dirname "$file")"
  printf '%s\n' "${file##*/}" > "$work/bundle/app/$file"
done
source "$work/functions.sh"
for component in . cli mcp-runtime uci lichess-runtime migrations; do
  for library in liblaplace.so liblaplace_engine_abi.so; do
    printf '%s' "$library" > "$work/bundle/app/$component/$library"
  done
  [[ "$component" != migrations ]] || continue
  mkdir -p "$work/bundle/app/$component/share/laplace"
  for cache in "${site_caches[@]}"; do
    printf '%s' "$cache" > "$work/bundle/app/$component/share/laplace/$cache"
  done
done
printf '#!/bin/sh\nexit 0\n' > "$work/bundle/app/cli/Laplace.Cli"
chmod 755 "$work/bundle/app/cli/Laplace.Cli"
cat > "$work/bundle/app/cli/laplace" <<'ENGINE'
#!/usr/bin/env bash
set -euo pipefail
[[ $1 == firmware && $2 == --operation && $3 == pull && $4 == --firmware && -s $5 ]]
[[ -s "$LAPLACE_TIER0" && -s "$LAPLACE_HIGHWAY" ]]
[[ "$LAPLACE_GRAMMARS" == "$(dirname "$0")/grammars" ]]
[[ $6 == --routes ]]
cp "$(dirname "$LAPLACE_TIER0")/tier0.routes" "$7"
printf '{"paths":[]}\n'
ENGINE
chmod 755 "$work/bundle/app/cli/laplace"
for component in . mcp-runtime uci lichess-runtime migrations; do
  cp "$work/bundle/app/cli/laplace" "$work/bundle/app/$component/laplace"
done
printf new > "$work/bundle/share/laplace/cache"
printf old > "$work/installed/share/laplace/cache"
unset LAPLACE_DELIVERY_ENVIRONMENT LAPLACE_OPERATIONS_REVISION
source "$work/functions.sh"
record_runtime "$work/bundle/app"
python3 "$root/deploy/linux/deduplicate-release.py" "$work/bundle/app" "$work/bundle/share/laplace" | gzip -n > "$work/bundle/laplace-site.tar.gz"
export LAPLACE_BUNDLE_SHA256
LAPLACE_BUNDLE_SHA256=$(sha256sum "$work/bundle/laplace-site.tar.gz" | cut -d' ' -f1)
if LAPLACE_BUNDLE_SHA256=$(printf '%064d' 0) bash -c 'set -euo pipefail; fail() { echo "$*" >&2; exit 1; }; say() { :; }; source "$SITE_WORK/functions.sh"; phase_receive' > "$work/mismatch" 2>&1; then
  echo 'FAIL accepted a different archive'; exit 1
fi
grep -q 'received bundle differs from the cloud digest' "$work/mismatch"
[[ -d "$work/stage/app/migrations/db/schema" ]]
# The archive is well formed, but neither executable supplies an actual firmware identity.
if LAPLACE_INSTALL_PREFIX="$work/installed" bash -c 'set -euo pipefail; fail() { echo "$*" >&2; exit 1; }; say() { :; }; source "$SITE_WORK/functions.sh"; phase_receive' > "$work/receive-result" 2>&1; then
  echo 'FAIL accepted empty declarations from a zero-exit compiler'; exit 1
fi
grep -q 'Native compiler returned no valid pull program identity' "$work/receive-result"
[[ "$(cat "$work/installed/share/laplace/cache")" == old ]]
[[ "$(cat "$work/stage/share/laplace/cache")" == new ]]
[[ -x "$work/stage/app/cli/Laplace.Cli" ]]
echo 'PASS empty compiler output blocks promotion and leaves the serving caches intact'
mv "$work/stage/app/cli/laplace" "$work/stage/app/cli/laplace.expected"
printf '#!/bin/sh\nexit 127\n' > "$work/stage/app/cli/laplace"
chmod 755 "$work/stage/app/cli/laplace"
if bash -c 'set -euo pipefail; fail() { echo "$*" >&2; exit 1; }; source "$SITE_WORK/functions.sh"; verify_runtime "$SITE_WORK/stage/app"' > "$work/wrong-engine" 2>&1; then
  echo 'FAIL accepted a changed Engine with matching source receipts'; exit 1
fi
grep -q 'Mismatched native CLI in cli' "$work/wrong-engine"
if bash -c 'set -euo pipefail; source "$SITE_WORK/functions.sh"; verify_cli_package "$SITE_WORK/stage/app/cli"' > "$work/missing-native-result" 2>&1; then
  echo 'FAIL accepted Native query compiler loader failure'; exit 1
fi
mv "$work/stage/app/cli/laplace.expected" "$work/stage/app/cli/laplace"
grep -q 'failed with exit 127' "$work/missing-native-result"
echo 'PASS Native query compiler launch failure blocks receipt'
rm "$work/stage/app/cli/share/laplace/highway.bin"
if bash -c 'set -euo pipefail; source "$SITE_WORK/functions.sh"; verify_cli_package "$SITE_WORK/stage/app/cli"' > "$work/missing-cache-result" 2>&1; then
  echo 'FAIL accepted CLI package without its highway cache'; exit 1
fi
grep -q 'missing highway.bin' "$work/missing-cache-result"
echo 'PASS missing CLI cache is rejected even when its executable starts'

# Selecting a restricted substrate identity does not change the application login.
sed -n '/^export PGHOST=/,/^export LAPLACE_EXTERNAL=/p' "$root/deploy/linux/site.sh" > "$work/connections.sh"
(
  unset LAPLACE_APP_ROLE LAPLACE_APP_DB LAPLACE_APP_PGPORT
  export LAPLACE_ROLE=application_owner LAPLACE_DATABASE_ROLE=substrate_runtime
  export LAPLACE_PGHOST=substrate.invalid LAPLACE_PGPORT=5432 LAPLACE_DBNAME=substrate
  export LAPLACE_APP_DBNAME=application LAPLACE_APP_PGHOST=127.0.0.1 LAPLACE_DB_SSLMODE=Require
  source "$work/connections.sh"
  [[ "$LAPLACE_DB" == 'Host=substrate.invalid;Port=5432;Username=substrate_runtime;Database=substrate;SSL Mode=Require' ]]
  [[ "$LAPLACE_APP_DB" == 'Host=127.0.0.1;Port=5432;Username=application_owner;Database=application' ]]
)
echo 'PASS substrate selection preserves the distinct application identity'

sed -n '/^runtime_env() {/,/^}/p; /^api_env() {/,/^}/p' "$root/deploy/linux/site.sh" >> "$work/functions.sh"
mkdir -p "$work/runtime" "$work/prefix/share/laplace"
touch "$work/runtime/laplace-api.env"
printf fixture > "$work/prefix/share/laplace/tier0.bin"
export LAPLACE_APP_DIR="$work/runtime" LAPLACE_INSTALL_PREFIX="$work/prefix" LAPLACE_API_URL=http://127.0.0.1:5187 LAPLACE_EXTERNAL="$work/external"
export LAPLACE_DB='Host=substrate;Username=substrate_runtime;Database=substrate'
export LAPLACE_APP_DB='Host=application;Username=schema_owner;Database=app'
export LAPLACE_APP_RUNTIME_DB='Host=application;Username=runtime;Database=app;Maximum Pool Size=2'
export LAPLACE_DATA="$work/corpus & data|archive" LAPLACE_DATA_ROOT="$work/state"
bash -c 'set -euo pipefail; fail(){ exit 1; }; source "$SITE_WORK/functions.sh"; api_env; [[ "$LAPLACE_APP_DB" == *Username=schema_owner* ]]'
grep -Fxq "LAPLACE_APP_DB=$LAPLACE_APP_RUNTIME_DB" "$work/runtime/laplace-api.env"
grep -Fxq "LAPLACE_DATA=$LAPLACE_DATA" "$work/runtime/laplace-api.env"
grep -Fxq "LAPLACE_INSTALL_PREFIX=$LAPLACE_INSTALL_PREFIX" "$work/runtime/laplace-api.env"
echo 'PASS runtime configuration uses the restricted login without changing the migration identity'
if env -u LAPLACE_APP_DB bash -c 'set -euo pipefail; fail(){ exit 1; }; source "$SITE_WORK/functions.sh"; api_env'; then
  echo 'FAIL accepted runtime identity without a declared migration target'; exit 1
fi
echo 'PASS incomplete application identity declaration is rejected'

# Runtime substrate and MCP use their own identities; migration retains DDL access.
export LAPLACE_DB='Host=/tmp;Username=migration_owner;Database=substrate'
export LAPLACE_DATABASE_RUNTIME_DB='Host=127.0.0.1;Username=api_substrate;Database=substrate;SSL Mode=Require;Maximum Pool Size=2'
export LAPLACE_MCP_RUNTIME_DB='Host=/tmp;Username=mcp_substrate;Database=substrate;Maximum Pool Size=2'
export LAPLACE_MCP_LOG_DIR="$work/mcp-state/logs" LAPLACE_MCP_HTTP_PORT=5190 LAPLACE_MCP_ORIGIN=https://mcp.example
export LAPLACE_MCP_STATE_DIR="$work/mcp-state"
export PGPORT=5432
sed -n '/^mcp_env() {/,/^}/p' "$root/deploy/linux/site.sh" >> "$work/functions.sh"
bash -c 'set -euo pipefail; fail(){ exit 1; }; source "$SITE_WORK/functions.sh"; api_env; mcp_env; [[ "$LAPLACE_DB" == *Username=migration_owner* ]]'
grep -Fxq "LAPLACE_DB=$LAPLACE_DATABASE_RUNTIME_DB" "$work/runtime/laplace-api.env"
grep -Fxq "LAPLACE_DB=$LAPLACE_MCP_RUNTIME_DB" "$work/runtime/laplace-mcp.env"
grep -Fxq "LAPLACE_OPS_LOG_DIR=$LAPLACE_MCP_LOG_DIR" "$work/runtime/laplace-mcp.env"
grep -Fxq "LAPLACE_AGENTS_CONFIG=$LAPLACE_MCP_STATE_DIR/agents.json" "$work/runtime/laplace-mcp.env"
grep -Fxq "LAPLACE_OUT=$LAPLACE_MCP_STATE_DIR/out" "$work/runtime/laplace-mcp.env"
echo 'PASS API/MCP substrate identities and MCP writable state remain separate from deployment'

# The seed child receives corpus input without rewriting the persistent state root.
sed -n '/^phase_seed() {/,/^}/p' "$root/deploy/linux/site.sh" >> "$work/functions.sh"
mkdir -p "$work/source/scripts" "$LAPLACE_INSTALL_PREFIX/lib" "$SITE_WORK/cli"
printf fixture > "$LAPLACE_INSTALL_PREFIX/lib/liblaplace.so"
printf fixture > "$LAPLACE_INSTALL_PREFIX/lib/liblaplace_engine_abi.so"
printf 'printf "%%s\\n" "$INGEST" "$LAPLACE_DATA_ROOT" > "$SITE_WORK/seed-roots"\n' > "$work/source/scripts/ensure-foundation.sh"
ROOT="$work/source" LAPLACE_DBNAME=fixture LAPLACE_SEED_ARGS= bash -c 'set -euo pipefail; say(){ :; }; dotnet_app(){ :; }; source "$SITE_WORK/functions.sh"; phase_seed'
printf '%s\n' "$LAPLACE_DATA" "$LAPLACE_DATA_ROOT" > "$work/expected-seed-roots"
cmp "$SITE_WORK/seed-roots" "$work/expected-seed-roots"
echo 'PASS seed corpus input and persistent state roots stay distinct'
