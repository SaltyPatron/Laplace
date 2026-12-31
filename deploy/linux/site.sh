#!/usr/bin/env bash
# The monorepo's site on a machine Laplace-Operations declares (hart-server): the engine, its perf-caches and the
# PostgreSQL extensions built against the Operations cluster, installed under $LAPLACE_INSTALL_PREFIX, the database
# laplace made and migrated, the API + SPA published to $LAPLACE_APP_DIR and restarted, and read back.
#
# Installation, publication, maintenance and qualification share the declared
# PostgreSQL installation, storage roots and setup-owned restart triggers.
#
#   deploy/linux/site.sh                  every phase below, in order
#   deploy/linux/site.sh build install    one phase, or several
#   deploy/linux/site.sh seed             the foundation (scripts/ensure-foundation.sh) into the database
#   deploy/linux/site.sh reset seed       the database dropped and made again, then the foundation
#
# Phases: externals build install database extensions migrate app publish restart smoke   (and: configure migrate_app reset seed serve)
#         bundle: what the hosting host receives, after app; receive: on the hosting host, before publish
#         reconcile: drain installed highway work; chess-lab: update the declared external chess tools
#         qualification: build all components and run development suites without changing installed services
#         competitive: qualification, installation, database suites, model synthesis and authenticated live suites
#
# The machine is set up once by root with deploy/linux/site-host.sh (directories, the unit, nginx, the restart
# trigger); the runner that runs this is Laplace-Operations' agents.sh's (labels laplace,Laplace). Every value below is
# an environment variable with this machine's value as its default.
set -euo pipefail
umask 0002

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
# shellcheck source=deploy/linux/host-lock.sh
source "$ROOT/deploy/linux/host-lock.sh"
source "$ROOT/deploy/linux/native-runtime.sh"
# the Operations environment, when the runner did not already give it (runner/.env carries the build and work roots)
if [[ -z "${LAPLACE_PG_DIR:-}" && -r "${LAPLACE_OPERATIONS:-/repos/src/Laplace-Operations}/laplace.env" ]]; then
  # shellcheck disable=SC1090,SC1091
  set +u; . "${LAPLACE_OPERATIONS:-/repos/src/Laplace-Operations}/laplace.env"; set -u
fi
# the machine's own declaration (Laplace-Operations: /etc/laplace/machine.env), whichever way the rest arrived: where
# its databases are (LAPLACE_PGHOST, LAPLACE_APP_DBNAME, LAPLACE_APP_PGHOST), what the runner's environment does not carry
machine_values=$(python3 "$ROOT/scripts/machine-env.py")
eval "$machine_values"
unset machine_values

LAPLACE_PG_PREFIX="${LAPLACE_PG_PREFIX:-${LAPLACE_PG_DIR:-/usr/local/pgsql}}"
LAPLACE_INSTALL_PREFIX="${LAPLACE_INSTALL_PREFIX:-/opt/laplace}"
LAPLACE_APP_DIR="${LAPLACE_APP_DIR:-$LAPLACE_INSTALL_PREFIX/app}"
LAPLACE_DEPSRC="${LAPLACE_DEPSRC:-/repos/src}"
# LAPLACE_DATA_ROOT is persistent installation state (also on Windows), not
# the corpus estate. Keep source material on its independently declared root.
export LAPLACE_DATA="${LAPLACE_DATA:-/vault/Data}"
SITE_WORK="${LAPLACE_SITE_WORK:-${LAPLACE_WORK:-/repos/work}/mono-site}"
SITE_BUILD="${LAPLACE_SITE_BUILD:-${LAPLACE_BUILD:-/repos/build}/Laplace/release}"
# Older runner .env files pointed LAPLACE_GRAMMARS at the shared /repos/build/grammars.
# Keep the Laplace runner's grammar build isolated under its own LAPLACE_BUILD.
if [[ ${GITHUB_ACTIONS:-} == true && ${LAPLACE_BUILD:-} == */agents/Laplace && ${LAPLACE_GRAMMARS:-} != "$LAPLACE_BUILD/grammars" ]]; then
  export LAPLACE_GRAMMARS="$LAPLACE_BUILD/grammars"
fi
# the PostGIS the cluster runs is already installed; laplace_geom has been removed from this substrate
LAPLACE_LOCKS="${LAPLACE_LOCKS:-/run/lock/laplace}"
LAPLACE_API_URL="${LAPLACE_API_URL:-http://127.0.0.1:5187}"
LAPLACE_SITE_URL="${LAPLACE_SITE_URL:-http://127.0.0.1:8080}"
# the MCP endpoint (laplace-mcp.service): its loopback port, and the one browser origin it answers (a caller that
# sends no Origin, as MCP clients do, is judged by its bearer token alone)
LAPLACE_MCP_HTTP_PORT="${LAPLACE_MCP_HTTP_PORT:-5190}"   # 5188 is Laplace-MCP's lpm serve where a host runs it, 5189 the Lichess service
LAPLACE_MCP_ORIGIN="${LAPLACE_MCP_ORIGIN:-https://mcp.hartonomous.com}"
LAPLACE_MCP_URL="http://127.0.0.1:$LAPLACE_MCP_HTTP_PORT"

export PGHOST="${LAPLACE_PGHOST:-/tmp}" PGPORT="${LAPLACE_PGPORT:-5432}" PGUSER="${LAPLACE_DATABASE_ROLE:-${LAPLACE_ROLE:-laplace}}"
_runtime_db="$(printf '%s' "${LAPLACE_DATABASE_RUNTIME_DB:-}" | sed -nE 's/.*[Dd]atabase=([^;]+).*/\1/p')"
export LAPLACE_DBNAME="${LAPLACE_DBNAME:-${_runtime_db:-laplace}}"
unset _runtime_db
export PGDATABASE="$LAPLACE_DBNAME"
export PGCONNECT_TIMEOUT="${PGCONNECT_TIMEOUT:-10}"
export LAPLACE_DB="Host=$PGHOST;Port=$PGPORT;Username=$PGUSER;Database=$LAPLACE_DBNAME${LAPLACE_DB_SSLMODE:+;SSL Mode=$LAPLACE_DB_SSLMODE}"
# The application's own database (the app schema: accounts, sessions, keys, billing) when the host declares one:
# LAPLACE_APP_DBNAME names it, LAPLACE_APP_PGHOST/PGPORT/ROLE say where (default: the same server). The migrator
# makes it and routes the app schema's scripts to it; the API reads it as LAPLACE_APP_DB. Unset: one database.
if [[ -n "${LAPLACE_APP_DBNAME:-}" ]]; then
  export LAPLACE_APP_DB="Host=${LAPLACE_APP_PGHOST:-$PGHOST};Port=${LAPLACE_APP_PGPORT:-$PGPORT};Username=${LAPLACE_APP_ROLE:-${LAPLACE_ROLE:-laplace}};Database=$LAPLACE_APP_DBNAME"
fi
export LAPLACE_EXTERNAL="${LAPLACE_EXTERNAL:-$SITE_WORK/external}"
export LAPLACE_INSTALL_PREFIX LAPLACE_ENGINE_BUILD="$SITE_BUILD/engine"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export PATH="$LAPLACE_PG_PREFIX/bin:$PATH"

# The PostgreSQL cluster's own build, where there is one (the database host): the extensions are built against it and
# installed under this prefix for its major. A hosting host has no such build and runs only receive, publish, restart
# and smoke, which need none of this; a phase that does need it says so when it runs.
if [[ -x "$LAPLACE_PG_PREFIX/bin/pg_config" ]]; then
  PG_MAJOR="$("$LAPLACE_PG_PREFIX/bin/pg_config" --version | sed -E 's/^PostgreSQL ([0-9]+).*/\1/')"
else
  PG_MAJOR=""
fi
EXT_LIBDIR="$LAPLACE_INSTALL_PREFIX/lib/postgresql/${PG_MAJOR:-none}"
EXT_SHARE="$LAPLACE_INSTALL_PREFIX/share/postgresql/${PG_MAJOR:-none}"
site_caches=(tier0.bin tier0.flags tier0.flags.layout highway.bin tier0.chess tier0.routes)
database_caches=(tier0:tier0.bin flags:tier0.flags highway:highway.bin chess:tier0.chess routes:tier0.routes)
need_pg() { [[ -n "$PG_MAJOR" ]] || fail "no PostgreSQL build at $LAPLACE_PG_PREFIX: this phase runs on the database host"; }
SUMMARY="${GITHUB_STEP_SUMMARY:-/dev/null}"

say()  { echo; echo "=== $*   $(date -u +%H:%M:%S)"; }
fail() { echo "::error::$*" >&2; exit 1; }
host_lock() {
  local mode="${1:-exclusive}" path="${LAPLACE_HOST_LOCK:-$LAPLACE_LOCKS/host-resource.lock}"
  local wait="${LAPLACE_HOST_LOCK_WAIT_SECONDS:-0}" rc=0 hold_mode="$mode"
  [[ "$wait" == wait || "$wait" =~ ^[0-9]+$ ]] || fail "LAPLACE_HOST_LOCK_WAIT_SECONDS must be a nonnegative integer or wait"
  case "$mode" in
    shared|exclusive) ;;
    app)
      path="${LAPLACE_APP_LOCK:-$LAPLACE_LOCKS/app-publish.lock}"
      hold_mode=exclusive ;;
    *) fail "invalid host lock mode: $mode" ;;
  esac
  [[ -d "$(dirname "$path")" ]] || fail "missing shared host lock directory: $path"
  local started=$SECONDS
  host_lock_hold "$hold_mode" 8 "$path" "$wait" || rc=$?
  printf 'Host lock %s (%s) for [%s]: wait=%ss status=%s\n' "$mode" "$path" "${phases[*]:-}" "$((SECONDS-started))" "$rc" >&2
  case $rc in
    0) ;;
    3) fail "host lock deadline expired: $path; no deployment phase ran" ;;
    *) fail "host lock could not be acquired (status $rc): $path; no deployment phase ran" ;;
  esac
}
revision() {
  local app="$1" rev web expected_web=""
  [[ -r "$app/.laplace-source-revision" && -r "$app/wwwroot/.laplace-web-source-revision" ]] || fail "missing application or web revision receipt in $app"
  rev=$(cat "$app/.laplace-source-revision"); web=$(cat "$app/wwwroot/.laplace-web-source-revision")
  if [[ -r "$app/.laplace-components.tsv" && "${LAPLACE_USE_LEGACY_WEB:-}" != 1 ]]; then
    expected_web=$(awk -F'\t' '$1=="ui"{print $3}' "$app/.laplace-components.tsv")
  elif [[ -n "${LAPLACE_UI_ROOT:-}" && -d "${LAPLACE_UI_ROOT}/.git" && "${LAPLACE_USE_LEGACY_WEB:-}" != 1 ]]; then
    expected_web=$(git -c "safe.directory=$LAPLACE_UI_ROOT" -C "$LAPLACE_UI_ROOT" rev-parse HEAD 2>/dev/null || true)
  fi
  [[ -n "$expected_web" ]] || expected_web="$rev"
  [[ "$rev" =~ ^[0-9a-f]{40}$ && "$web" =~ ^[0-9a-f]{40}$ && "$web" == "$expected_web" ]] || fail "invalid or mismatched application/web revisions in $app (app=$rev web=$web expected=$expected_web)"
  [[ -z "${GITHUB_SHA:-}" || "$rev" == "$GITHUB_SHA" ]] || fail "bundle revision $rev differs from workflow revision $GITHUB_SHA"
  printf '%s\n' "$rev"
}

# The same application commit can be built against several component locks.
# Record the lock and the runtime files actually shipped to each entry point.
runtime_inventory() {
  local -a files=(.laplace-source-revision wwwroot/.laplace-web-source-revision wwwroot/index.html
    Laplace.Endpoints.OpenAICompat.dll mcp-runtime/Laplace.Endpoints.Mcp.dll
    migrations/Laplace.Migrations.dll lichess-runtime/Laplace.Endpoints.Lichess.dll
    cli/Laplace.Cli.dll bin/lpm uci/laplace-uci
    uci-connector/laplace-uci-connect uci-connector/revision.txt uci-connector/setup.py
    uci-connector/installations/hart-server.json uci-connector/installations/hart-prod.json)
  if [[ -e .laplace-operations-revision ]]; then
    files+=(.laplace-operations-revision .laplace-components.tsv)
  fi
  local component library cache LC_ALL=C
  for component in . cli mcp-runtime uci lichess-runtime migrations; do
    cmp -s laplace "$component/laplace" || fail "Mismatched native CLI in $component"
    files+=("$component/laplace")
    for library in liblaplace.so liblaplace_engine_abi.so; do
      cmp -s "$library" "$component/$library" || fail "Mismatched $library in $component"
      files+=("$component/$library")
    done
    for library in "$component"/lib*.so*; do
      case "${library##*/}" in liblaplace.so|liblaplace_engine_abi.so) continue ;; esac
      files+=("$library")
    done
    if [[ "$component" != migrations ]]; then
      for cache in "${site_caches[@]}"; do
        cmp -s "share/laplace/$cache" "$component/share/laplace/$cache" || fail "Mismatched $cache in $component"
        files+=("$component/share/laplace/$cache")
      done
    fi
  done
  for component in . cli mcp-runtime; do
    files+=("$component/share/laplace/firmware/program.firmware" "$component/share/laplace/manifest/banks.tsv")
  done
  sha256sum "${files[@]}"
}

record_runtime() (
  cd "$1" || exit 1
  if [[ -n "${LAPLACE_OPERATIONS_REVISION:-}" ]]; then
    local ops="$ROOT/.ci-dependencies/Laplace-Operations"
    [[ "$(git -C "$ops" rev-parse HEAD)" == "$LAPLACE_OPERATIONS_REVISION" ]] || fail "Operations checkout changed before staging"
    cp "$ops/components.lock.tsv" .laplace-components.tsv
    printf '%s\n' "$LAPLACE_OPERATIONS_REVISION" > .laplace-operations-revision
    [[ "$(<uci-connector/revision.txt)" == "$(awk -F'\t' '$1=="uci"{print $3}' .laplace-components.tsv)" ]] || fail "UCI connector differs from selected lock"
    local locked_ui
    locked_ui=$(awk -F'\t' '$1=="ui"{print $3}' .laplace-components.tsv)
    if [[ -n "$locked_ui" && "${LAPLACE_USE_LEGACY_WEB:-}" != 1 ]]; then
      [[ "$(<wwwroot/.laplace-web-source-revision)" == "$locked_ui" ]] || fail "Laplace-UI bundle differs from selected lock"
    fi
  elif [[ -n "${LAPLACE_DELIVERY_ENVIRONMENT:-}" ]]; then
    fail "delivery requires an Operations revision"
  fi
  runtime_inventory > .laplace-runtime.sha256
)

verify_runtime() {
  local app=$1 expected=${2:-$1}
  [[ -s "$app/.laplace-runtime.sha256" ]] || fail "missing runtime inventory at $app"
  [[ "${LAPLACE_VERIFY_INSTALLED:-}" == 1 || -z "${LAPLACE_DELIVERY_ENVIRONMENT:-}" || -n "${LAPLACE_OPERATIONS_REVISION:-}" ]] || fail "delivery requires an Operations revision"
  if [[ -n "${LAPLACE_OPERATIONS_REVISION:-}" ]]; then
    [[ "$(<"$app/.laplace-operations-revision")" == "$LAPLACE_OPERATIONS_REVISION" ]] || fail "different Operations revision in $app"
    cmp -s "$ROOT/.ci-dependencies/Laplace-Operations/components.lock.tsv" "$app/.laplace-components.tsv" || fail "different component lock in $app"
  fi
  if [[ "$app" != "$expected" ]]; then
    cmp -s "$expected/.laplace-runtime.sha256" "$app/.laplace-runtime.sha256" || fail "installed runtime differs from the staged selection"
  fi
  (cd "$app" && runtime_inventory | diff -u .laplace-runtime.sha256 -) || fail "runtime file mismatch in $app"
}
sql()  { psql -X -v ON_ERROR_STOP=1 -At "$@"; }
oneapi() {
  [[ -n "${SETVARS_COMPLETED:-}" ]] && return 0
  [[ -r /opt/intel/oneapi/setvars.sh ]] || fail "oneAPI is not at /opt/intel/oneapi"
  set +u; . /opt/intel/oneapi/setvars.sh >/dev/null 2>&1 || true; set -u
}

# ------------------------------------------------------------------------------------------------ externals
# The pinned sources the build reads under one root (LAPLACE_EXTERNAL), as links to what the machine already has:
# the Operations dependency sources, the distribution's Eigen, the grammars under the data.
phase_externals() {
  say externals
  local e="$LAPLACE_EXTERNAL" name target
  mkdir -p "$e"
  while read -r name target; do
    # A configured dependency root can hold the source itself. Never create a
    # nested link inside that checkout or replace it with the default mapping.
    if [[ -d "$e/$name" && ! -L "$e/$name" ]]; then
      printf '  %-22s %s\n' "$name" "$e/$name"
      continue
    fi
    [[ -e "$target" ]] || fail "external $name: $target is not on this machine"
    ln -sfnT "$target" "$e/$name"; printf '  %-22s %s\n' "$name" "$target"
  done <<EOF
blake3                $LAPLACE_DEPSRC/blake3
laplace-native        ${LAPLACE_NATIVE:-$LAPLACE_DEPSRC/Laplace-Native}
tree-sitter           $LAPLACE_DEPSRC/tree-sitter
fathom                $LAPLACE_DEPSRC/Fathom
spectra               $LAPLACE_DEPSRC/spectra
eigen                 ${LAPLACE_EIGEN:-/usr/include/eigen3}
tree-sitter-grammars  $LAPLACE_DATA/TreeSitter
EOF
}

# ------------------------------------------------------------------------------------------------ build
configure_site_build() {
  # oneAPI's latest symlink can move while CMake still has versioned MKL and
  # OpenMP paths cached. Keep incremental builds when the toolchain is stable.
  local oneapi_root=$1 paths stamp="$SITE_BUILD/.oneapi-paths"
  shift
  paths=$(realpath -m "$oneapi_root"/{compiler,mkl,tbb}/latest)
  local -a refresh=(-U 'ICU_*')
  if [[ ! -f "$stamp" || $(<"$stamp") != "$paths" ]]; then
    refresh=(--fresh)
    rm -f -- "$stamp"  # A failed configure must not leave a valid stamp.
  fi
  cmake "${refresh[@]}" -S "$ROOT" -B "$SITE_BUILD" -G Ninja -DCMAKE_BUILD_TYPE=Release "$@" || return
  printf '%s\n' "$paths" > "$stamp"
}

cache_digest() (
  cd "$1" || exit 1
  sha256sum "${site_caches[@]}" | sha256sum | cut -d' ' -f1
)

# Exchange a digest over the release graph. No prepared data leaves staging.
phase_seal_caches() {
  local digest
  digest=$(cache_digest "$LAPLACE_INSTALL_PREFIX/share/laplace")
  echo "Staging cache digest $digest"
  echo "digest=$digest" >> "${GITHUB_OUTPUT:?}"
}

# configure_native_build_tree's configuration (scripts/pipeline.sh), against the Operations cluster, staged install.
phase_build() {
  need_pg
  say "build: engine, perf-caches, extensions"
  oneapi
  local ucd="${LAPLACE_UCD_PATH:-$LAPLACE_DATA/UCD/Public/UCD/latest}"
  local recipe_engine="${LAPLACE_RECIPE_ENGINE_SOURCE:-$LAPLACE_DEPSRC/Laplace-Engine}"
  local grammars="${LAPLACE_GRAMMARS:-/repos/build/grammars}"
  local operations_source="${LAPLACE_OPERATIONS:-$LAPLACE_DEPSRC/Laplace-Operations}"
  local operations_contract="$SITE_BUILD/operations-build-contract"
  local native_source="${LAPLACE_NATIVE:-$LAPLACE_EXTERNAL/laplace-native}"
  local eigen_dir="$LAPLACE_EXTERNAL/eigen"
  [[ -f "$eigen_dir/Eigen/Core" ]] || eigen_dir=/usr/include/eigen3
  bash "$ROOT/scripts/ci/materialize-operations-contract.sh" "$operations_source" "$operations_contract"
  export LAPLACE_OPERATIONS="$operations_contract"
  local grammar_source="${LAPLACE_GRAMMAR_SRC:-$LAPLACE_EXTERNAL/tree-sitter-grammars}"
  grammar_source=$(cd "$grammar_source" && pwd -P)
  LAPLACE_GRAMMAR_SRC="$grammar_source" \
  LAPLACE_TREESITTER="${LAPLACE_TREESITTER:-$LAPLACE_DEPSRC/tree-sitter}" \
    bash "$recipe_engine/tools/build_grammars.sh" "$recipe_engine/recipes/formats/grammars" "$grammars"
  LAPLACE_GRAMMAR_SRC="$grammar_source" \
  LAPLACE_TREESITTER="${LAPLACE_TREESITTER:-$LAPLACE_DEPSRC/tree-sitter}" \
    bash "$recipe_engine/tools/build_grammars.sh" "$grammar_source" "$grammars"

  local native_pkg
  native_pkg=$(LAPLACE_SRC="$LAPLACE_DEPSRC" \
    LAPLACE_BUILD="${LAPLACE_BUILD:-/repos/build}" \
    LAPLACE_ICU_DIR="${LAPLACE_ICU_DIR:-${LAPLACE_DEPS:-/repos/deps}/icu78}" \
    LAPLACE_COREMATH="${LAPLACE_COREMATH:-$LAPLACE_DEPSRC/core-math}" \
    LAPLACE_BLAKE3_DIR="${LAPLACE_BLAKE3_DIR:-$LAPLACE_DEPSRC/blake3/c}" \
    LAPLACE_EIGEN_DIR="$eigen_dir" \
    LAPLACE_SPECTRA_DIR="$LAPLACE_EXTERNAL/spectra" \
    bash "$operations_source/native-package.sh" "$native_source") 8>&-

  mkdir -p "$SITE_BUILD/csharp"
  # The incremental build directory can belong to a later or earlier package.
  if [[ -s "$native_pkg/csharp/LaplaceNative.g.cs" && -s "$native_pkg/csharp/Abi.g.cs" ]]; then
    cp -f "$native_pkg/csharp/"{LaplaceNative,Abi}.g.cs "$SITE_BUILD/csharp/"
  else
    cmake -DCC=icx -DNODE="$(command -v node)" -DSOURCE="$native_source" -DOUT="$SITE_BUILD/csharp" -P "$native_source/tools/csharp/generate.cmake" 8>&-
  fi

  local engine_pkg
  engine_pkg=$(LAPLACE_SRC="$LAPLACE_DEPSRC" \
    LAPLACE_BUILD="${LAPLACE_BUILD:-/repos/build}" \
    LAPLACE_ICU_DIR="${LAPLACE_ICU_DIR:-${LAPLACE_DEPS:-/repos/deps}/icu78}" \
    LAPLACE_PG_DIR="$LAPLACE_PG_PREFIX" \
    LAPLACE_TREESITTER="${LAPLACE_TREESITTER:-$LAPLACE_DEPSRC/tree-sitter}" \
    LAPLACE_GRAMMARS="$grammars" \
    bash "$operations_source/package.sh" laplace-engine "$recipe_engine" \
      "LaplaceNative_DIR=$native_pkg/lib/cmake/LaplaceNative" \
      "LAPLACE_TIER0=$SITE_BUILD/share/laplace/tier0.bin" \
      "LAPLACE_RECIPES=$recipe_engine/recipes" \
      "LAPLACE_INSTALL_RECIPE_RESOURCES=ON" \
      "LAPLACE_CONNINFO=") 8>&-
  python3 "$ROOT/deploy/linux/verify-native-release.py" "$native_pkg/lib/liblaplace.so" \
    "$engine_pkg/lib/liblaplace_engine_abi.so" "$recipe_engine" 8>&-
  printf '%s\n' "$native_pkg" > "$SITE_BUILD/.native-package"
  printf '%s\n' "$engine_pkg" > "$SITE_BUILD/.engine-package"

  mkdir -p "$SITE_BUILD/share/laplace"
  local native_sha prepared_inputs
  native_sha=$(git -c "safe.directory=$native_source" -C "$native_source" rev-parse HEAD)
  prepared_inputs="${LAPLACE_BUILD%/agents/*}/native-prepared-inputs/$native_sha"
  if [[ -d "$prepared_inputs" ]]; then
    GITHUB_ENV=/dev/null python3 "$native_source/scripts/ci-inputs.py" verify "$prepared_inputs"
    cp -f "$prepared_inputs/tier0.bin" "$SITE_BUILD/share/laplace/tier0.bin"
    cp -f "$prepared_inputs/tier0.flags" "$SITE_BUILD/share/laplace/tier0.flags"
    cp -f "$prepared_inputs/tier0.flags.layout" "$SITE_BUILD/share/laplace/tier0.flags.layout"
    cp -f "$prepared_inputs/tier0.highway" "$SITE_BUILD/share/laplace/highway.bin"
  elif [[ -d "$ucd" && -f "$native_source/scripts/ci-inputs.py" ]]; then
    local stage_root stage_inputs
    # Only Native publishes shared inputs. Never remove another runner's
    # qualified cache when preparing a missing input in this build.
    stage_root=$(mktemp -d "$SITE_BUILD/.stage.XXXXXXXX")
    stage_inputs="$stage_root/inputs"
    GITHUB_ENV=/dev/null \
    LD_LIBRARY_PATH="$native_pkg/lib:${LD_LIBRARY_PATH:-}" \
    LAPLACE_NATIVE="$native_source" \
    LAPLACE_MANIFEST="$native_source/manifest" \
    LAPLACE_FIRMWARE="$recipe_engine/firmware/program.firmware" \
      python3 "$native_source/scripts/ci-inputs.py" prepare "$stage_inputs" --engine "$engine_pkg/bin/laplace" --ucd "$ucd" 8>&-
    mv -f "$stage_inputs"/tier0.{bin,flags,flags.layout} "$SITE_BUILD/share/laplace/"
    mv -f "$stage_inputs/tier0.highway" "$SITE_BUILD/share/laplace/highway.bin"
    rm -rf "$stage_root"
  else
    fail "Prepared Native inputs missing for $native_sha and UCD directory unavailable at $ucd"
  fi
  # Generate the image from this build's firmware and ROMs, even on a warm runner.
  local prepared="$SITE_BUILD/share/laplace"
  LD_LIBRARY_PATH="$native_pkg/lib:${LD_LIBRARY_PATH:-}" \
    LAPLACE_TIER0="$prepared/tier0.bin" LAPLACE_FLAGS="$prepared/tier0.flags" \
    LAPLACE_HIGHWAY="$prepared/highway.bin" LAPLACE_MANIFEST="$native_source/manifest" \
    "$engine_pkg/bin/laplace" firmware --operation pull --firmware "$recipe_engine/firmware/program.firmware" \
      --routes "$prepared/tier0.routes" >/dev/null 8>&-
  # The native chess/substrate reader (lpm) the API proxies; every serving host gets it in the bundle.
  local mcp_source="${LAPLACE_MCP_SOURCE:-$LAPLACE_DEPSRC/Laplace-MCP}" mcp_pkg
  [[ -f "$mcp_source/CMakeLists.txt" ]] || fail "Laplace-MCP source is missing at $mcp_source (LAPLACE_MCP_SOURCE)"
  mcp_pkg=$(LAPLACE_SRC="$LAPLACE_DEPSRC" \
    LAPLACE_BUILD="${LAPLACE_BUILD:-/repos/build}" \
    LAPLACE_ICU_DIR="${LAPLACE_ICU_DIR:-${LAPLACE_DEPS:-/repos/deps}/icu78}" \
    LAPLACE_PG_DIR="$LAPLACE_PG_PREFIX" \
    bash "$operations_source/package.sh" laplace-mcp "$mcp_source" \
      "LaplaceNative_DIR=$native_pkg/lib/cmake/LaplaceNative" \
      "LaplaceEngine_DIR=$engine_pkg/lib/cmake/LaplaceEngine") 8>&-
  [[ -x "$mcp_pkg/bin/lpm" ]] || fail "Laplace-MCP package has no bin/lpm: $mcp_pkg"
  printf '%s\n' "$mcp_pkg" > "$SITE_BUILD/.mcp-package"

  local modular_chess=/hosting/laplace/modular/current/share/prepared/tier0.chess
  local openings="${LAPLACE_CHESS_OPENINGS:-$LAPLACE_DATA/Games/Chess/openings}"
  if [[ -n "${LAPLACE_QUALIFIED_CACHES:-}" ]]; then
    # Use exactly the public source revision that produced the staging ROM.
    # This fetch and the compilation run on the cloud runner itself.
    openings=$(bash "$ROOT/deploy/linux/opening-source.sh" "$SITE_BUILD" "$ROOT")
    export LAPLACE_CHESS_OPENINGS="$openings"
  fi
  if [[ -z "${LAPLACE_QUALIFIED_CACHES:-}" && -s "$modular_chess" ]]; then
    cp -f "$modular_chess" "$prepared/tier0.chess"
  else
    local letter
    for letter in a b c d e; do
      [[ -s "$openings/$letter.tsv" ]] || fail "Missing chess opening catalog $openings/$letter.tsv"
    done
    env -u LAPLACE_CHESS LD_LIBRARY_PATH="$native_pkg/lib:${LD_LIBRARY_PATH:-}" \
      LAPLACE_TIER0="$prepared/tier0.bin" LAPLACE_FLAGS="$prepared/tier0.flags" \
      LAPLACE_HIGHWAY="$prepared/highway.bin" LAPLACE_RECIPES="$recipe_engine/recipes" \
      LAPLACE_GRAMMARS="$grammars" LAPLACE_MANIFEST="$native_source/manifest" \
      LAPLACE_FIRMWARE="$recipe_engine/firmware/program.firmware" LAPLACE_DATA="$LAPLACE_DATA" \
      LAPLACE_CONNINFO="host=127.0.0.1 port=1 connect_timeout=1 dbname=unused" \
      "$engine_pkg/bin/laplace" chess -o "$prepared/tier0.chess" -t "$prepared/tier0.bin" \
        -r "$recipe_engine/recipes" -s openings "$openings"/{a,b,c,d,e}.tsv 8>&-
  fi
  env -u LAPLACE_CHESS LD_LIBRARY_PATH="$native_pkg/lib:${LD_LIBRARY_PATH:-}" \
    LAPLACE_TIER0="$prepared/tier0.bin" LAPLACE_FIRMWARE="$recipe_engine/firmware/program.firmware" \
    "$engine_pkg/bin/laplace" chess -o "$prepared/tier0.chess" -t "$prepared/tier0.bin" --verify 8>&-
  if [[ -n "${LAPLACE_QUALIFIED_CACHES:-}" ]]; then
    [[ "$(cache_digest "$prepared")" == "$LAPLACE_QUALIFIED_CACHES" ]] || fail "Cloud caches differ from staging"
    echo "Verified all ${#site_caches[@]} staging caches on cloud: $LAPLACE_QUALIFIED_CACHES"
  fi
  configure_site_build /opt/intel/oneapi \
    -DCMAKE_TOOLCHAIN_FILE="$ROOT/cmake/toolchains/intel-oneapi.cmake" \
    -DLAPLACE_REQUIRE_MKL=ON -DBUILD_TESTING="${LAPLACE_SITE_BUILD_TESTING:-OFF}" \
    -DCMAKE_INSTALL_PREFIX="$LAPLACE_INSTALL_PREFIX" \
    -DLAPLACE_PG_PREFIX="$LAPLACE_PG_PREFIX" \
    -DLaplaceNative_DIR="$native_pkg/lib/cmake/LaplaceNative" \
    -DLAPLACE_ICU_DIR="${LAPLACE_ICU_DIR:-${LAPLACE_DEPS:-/repos/deps}/icu78}" \
    -DICU_ROOT="${LAPLACE_ICU_DIR:-${LAPLACE_DEPS:-/repos/deps}/icu78}" \
    -DLAPLACE_EXTERNAL="$LAPLACE_EXTERNAL" \
    -DLAPLACE_NATIVE="$native_source" \
    -DLAPLACE_OPERATIONS="$operations_contract" \
    -DLAPLACE_RECIPE_ENGINE_SOURCE="$recipe_engine" \
    -DLAPLACE_GRAMMARS="$grammars" \
    -DLAPLACE_EIGEN_DIR="$eigen_dir" \
    -DLAPLACE_SPECTRA_DIR="$LAPLACE_EXTERNAL/spectra" \
    -DLAPLACE_INSTALL_STAGED=ON \
    -DLAPLACE_UCD_PATH="$ucd" \
    -DLAPLACE_TIER0="${LAPLACE_INSTALL_PREFIX}/share/laplace/tier0.bin" \
    -DLAPLACE_UCDXML_ZIP="$ucd/ucdxml/ucd.all.grouped.zip" \
    -DLAPLACE_DUCET_FILE="$ucd/uca/allkeys.txt" \
    -DLAPLACE_UCD_CONFORMANCE_DIR="$ucd/ucd" 8>&-
  LD_LIBRARY_PATH="$SITE_BUILD:$native_pkg/lib:$LAPLACE_INSTALL_PREFIX/lib:${LD_LIBRARY_PATH:-}" \
    cmake --build "$SITE_BUILD" --target all 8>&-
  [[ -s "$SITE_BUILD/share/laplace/tier0.bin" || -s "$LAPLACE_INSTALL_PREFIX/share/laplace/tier0.bin" ]] || fail "tier-0 perf-cache not produced"
  [[ -s "$SITE_BUILD/share/laplace/highway.bin" || -s "$LAPLACE_INSTALL_PREFIX/share/laplace/highway.bin" ]] || fail "highway perf-cache not produced"
}

# ------------------------------------------------------------------------------------------------ install
# Staged with DESTDIR, then moved into the prefix file by file (rename: a backend or the API that has the old library
# mapped keeps its inode). The oneAPI runtime the libraries load (MKL core, its CPU kernels, the threading layer, the
# compiler runtime) is copied beside them: PostgreSQL loads the modules with plain dlopen and no oneAPI environment,
# and MKL dlopens its kernels by name (the HART-DESKTOP lesson: the runtime beside what loads it).
phase_install() {
  need_pg
  say "install into $LAPLACE_INSTALL_PREFIX"
  oneapi
  [[ -d "$LAPLACE_INSTALL_PREFIX" && -w "$LAPLACE_INSTALL_PREFIX" ]] || fail "$LAPLACE_INSTALL_PREFIX is missing or not writable: sudo deploy/linux/site-host.sh"
  local stage f rel n=0
  local native_pkg engine_pkg recipe_engine native_source grammars
  native_pkg=$(<"$SITE_BUILD/.native-package")
  engine_pkg=$(<"$SITE_BUILD/.engine-package")
  recipe_engine="${LAPLACE_RECIPE_ENGINE_SOURCE:-$LAPLACE_DEPSRC/Laplace-Engine}"
  native_source="${LAPLACE_NATIVE:-$LAPLACE_EXTERNAL/laplace-native}"
  grammars="${LAPLACE_GRAMMARS:-/repos/build/grammars}"
  stage="$(mktemp -d "$SITE_WORK/.install.XXXXXX")"
  DESTDIR="$stage" cmake --install "$SITE_BUILD" >/dev/null 8>&-
  install -D -m 0775 "$engine_pkg/bin/laplace" "$stage$LAPLACE_INSTALL_PREFIX/bin/laplace"
  mkdir -p "$stage$LAPLACE_INSTALL_PREFIX/lib" "$stage$LAPLACE_INSTALL_PREFIX/lib/grammars" "$stage$LAPLACE_INSTALL_PREFIX/bin/grammars" "$stage$LAPLACE_INSTALL_PREFIX/share/laplace"
  cp -a "$native_pkg"/lib/liblaplace.so* "$stage$LAPLACE_INSTALL_PREFIX/lib/"
  cp -a "$engine_pkg"/lib/liblaplace_engine_abi.so* "$stage$LAPLACE_INSTALL_PREFIX/lib/"
  local grammar_dir="$engine_pkg/bin/grammars"
  compgen -G "$grammar_dir/*.so*" >/dev/null || grammar_dir="$engine_pkg/lib/grammars"
  compgen -G "$grammar_dir/*.so*" >/dev/null || grammar_dir="$grammars"
  cp -fL "$grammar_dir"/*.so* "$stage$LAPLACE_INSTALL_PREFIX/lib/grammars/"
  ln -f "$stage$LAPLACE_INSTALL_PREFIX/lib/grammars/"*.so* "$stage$LAPLACE_INSTALL_PREFIX/bin/grammars/"
  if [[ -f "$recipe_engine/recipes/pdf.recipe" ]]; then
    [[ -s "$grammar_dir/pdfium.so" && -s "$grammar_dir/pdfium-LICENSES.txt" ]] ||
      fail "PDF recipe runtime or redistribution notices missing from $grammar_dir"
    local dest
    for dest in lib bin; do
      install -m 0644 "$grammar_dir/pdfium-LICENSES.txt" "$stage$LAPLACE_INSTALL_PREFIX/$dest/grammars/"
    done
  fi
  chmod 0775 "$stage$LAPLACE_INSTALL_PREFIX/lib/grammars"/*.so*
  for f in "${site_caches[@]}"; do
    [[ -s "$SITE_BUILD/share/laplace/$f" ]] || fail "Missing built cache $f"
    install -D -m 0664 "$SITE_BUILD/share/laplace/$f" "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/$f"
  done
  local recipes_src="$engine_pkg/share/laplace/recipes"
  [[ -f "$recipes_src/order" ]] || recipes_src="$recipe_engine/recipes"
  mkdir -p "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/recipes"
  cp -a "$recipes_src/." "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/recipes/"
  local firmware_src="$engine_pkg/share/laplace/firmware"
  [[ -d "$firmware_src" ]] || firmware_src="$recipe_engine/firmware"
  mkdir -p "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/firmware"
  cp -a "$firmware_src/." "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/firmware/"
  mkdir -p "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/manifest"
  cp -a "$native_source/manifest/." "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/manifest/"
  local libdir="$stage$LAPLACE_INSTALL_PREFIX/lib" mcp_pkg
  mcp_pkg=$(<"$SITE_BUILD/.mcp-package")
  cp -L "$mcp_pkg/lib/liblpm.so" "$libdir/"
  stage_native_runtime "$libdir" "$stage$LAPLACE_INSTALL_PREFIX/bin/laplace" \
    "$mcp_pkg/bin/lpm" "$libdir/postgresql/$PG_MAJOR/"*.so ||
    fail "Unable to resolve the selected native release"
  (cd "$libdir" && export LC_ALL=C && sha256sum lib*.so*) > "$SITE_BUILD/.native-runtime.sha256.new"
  rm -rf "$LAPLACE_INSTALL_PREFIX/lib/cmake/LaplaceNative"
  # The recipe tree is data no process maps, and the Engine loads every .recipe in a source's directory: it is
  # replaced whole, so a recipe removed from Laplace-Engine is gone from the installation too.
  mkdir -p "$LAPLACE_INSTALL_PREFIX/share/laplace"
  for f in recipes firmware manifest; do
    [[ -d "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/$f" ]] || fail "No staged $f"
    rm -rf "$LAPLACE_INSTALL_PREFIX/share/laplace/$f"
    mv "$stage$LAPLACE_INSTALL_PREFIX/share/laplace/$f" "$LAPLACE_INSTALL_PREFIX/share/laplace/$f"
  done
  while IFS= read -r -d '' f; do
    rel="${f#"$stage$LAPLACE_INSTALL_PREFIX"/}"
    mkdir -p "$LAPLACE_INSTALL_PREFIX/$(dirname "$rel")"
    if [[ -L "$f" ]]; then ln -sfn "$(readlink "$f")" "$LAPLACE_INSTALL_PREFIX/$rel"; else mv -f "$f" "$LAPLACE_INSTALL_PREFIX/$rel"; fi
    n=$((n + 1))
  done < <(find "$stage$LAPLACE_INSTALL_PREFIX" \( -type f -o -type l \) -print0)
  rm -rf "$stage"
  echo "  $n files"
  (cd "$LAPLACE_INSTALL_PREFIX/lib" && sha256sum --strict --quiet --check "$SITE_BUILD/.native-runtime.sha256.new")
  mv -f "$SITE_BUILD/.native-runtime.sha256.new" "$SITE_BUILD/.native-runtime.sha256"
  # The opening catalog is a.tsv through e.tsv. A declared or partially present catalog installs whole or fails.
  local openings_src="${LAPLACE_CHESS_OPENINGS:-}" candidate letter
  if [[ -n "${LAPLACE_QUALIFIED_CACHES:-}" ]]; then
    openings_src=$(bash "$ROOT/deploy/linux/opening-source.sh" "$SITE_BUILD" "$ROOT")
  fi
  if [[ -z "$openings_src" ]]; then
    for candidate in "$LAPLACE_DATA/Games/Chess/lichess-openings" "$LAPLACE_DATA/Games/Chess/openings"; do
      for letter in a b c d e; do [[ -e "$candidate/$letter.tsv" ]] && { openings_src="$candidate"; break 2; }; done
    done
  fi
  if [[ -n "$openings_src" ]]; then
    for letter in a b c d e; do
      [[ -s "$openings_src/$letter.tsv" ]] || fail "opening catalog $openings_src lacks $letter.tsv"
    done
    mkdir -p "$LAPLACE_INSTALL_PREFIX/share/laplace/chess-openings"
    cp -f "$openings_src"/{a,b,c,d,e}.tsv "$LAPLACE_INSTALL_PREFIX/share/laplace/chess-openings/" \
      || fail "cannot install the opening catalog from $openings_src"
    echo "  chess openings: $openings_src"
  else
    echo "  chess openings: no catalog under LAPLACE_CHESS_OPENINGS or $LAPLACE_DATA/Games/Chess; none installed"
  fi
  git -C "$ROOT" rev-parse HEAD > "$LAPLACE_INSTALL_PREFIX/lib/.laplace-source-revision"
}

# ------------------------------------------------------------------------------------------------ database
# The database on the Operations cluster. Its modules and control files are this prefix's, reached by the database's
# own dynamic_library_path and extension_control_path, so nothing of the monorepo goes into the cluster's directories
# or reaches another database. The perf-cache paths are server settings (PGC_SIGHUP) the extension alone reads.
phase_database() {
  need_pg
  say "database $LAPLACE_DBNAME"
  local q
  if [[ "$(sql -d postgres -c "SELECT 1 FROM pg_database WHERE datname = '$LAPLACE_DBNAME'")" != 1 ]]; then
    sql -d postgres -c "CREATE DATABASE \"$LAPLACE_DBNAME\"" >/dev/null; echo "  made"
  fi
  sql -d postgres \
    -c "ALTER DATABASE \"$LAPLACE_DBNAME\" SET dynamic_library_path = '$EXT_LIBDIR:\$libdir'" \
    -c "ALTER DATABASE \"$LAPLACE_DBNAME\" SET extension_control_path = '$EXT_SHARE:\$system'" \
    -c "ALTER DATABASE \"$LAPLACE_DBNAME\" RESET session_preload_libraries" >/dev/null
  # Clear any stale laplace_substrate.* settings an earlier site wrote so sessions never warn on reserved prefixes.
  local dir="$LAPLACE_INSTALL_PREFIX/share/laplace" g f q
  while IFS= read -r q; do
    [[ -n "$q" ]] || continue
    sql -d postgres -c "ALTER SYSTEM RESET \"$q\"" >/dev/null
    echo "  $q reset: no longer declared"
  done < <(sql -d postgres -c "SELECT DISTINCT name FROM pg_file_settings WHERE name LIKE 'laplace\\_substrate.%' AND sourcefile LIKE '%postgresql.auto.conf'")
  local -a settings=()
  for g in "${database_caches[@]}"; do
    f="$dir/${g#*:}"
    [[ -s "$f" ]] || fail "laplace.${g%%:*}: missing installed cache $f"
    settings+=(-c "ALTER DATABASE \"$LAPLACE_DBNAME\" SET laplace.${g%%:*} = '$f'")
    echo "  laplace.${g%%:*} = $f"
  done
  sql -d postgres -1 "${settings[@]}" >/dev/null
  sql -d postgres -c "SELECT pg_reload_conf()" >/dev/null
}

phase_reset() {
  say "reset: $LAPLACE_DBNAME dropped"
  [[ "$LAPLACE_DBNAME" == laplace || "$LAPLACE_DBNAME" == laplace-mono* ]] || fail "reset drops only a laplace database, not '$LAPLACE_DBNAME'"
  sql -d postgres -c "DROP DATABASE IF EXISTS \"$LAPLACE_DBNAME\" WITH (FORCE)" >/dev/null
  phase_database
}

# ------------------------------------------------------------------------------------------------ migrate + extensions
# Compiler servers may outlive a build. The supervising shell owns the host lock;
# those servers must not retain its file descriptor after the phase completes.
dotnet_app() {
  local -a env_args=(LAPLACE_REUSE_INSTALLED_NATIVE=0)
  [[ ! -r "$SITE_BUILD/.native-package" ]] || env_args+=("LAPLACE_NATIVE_PACKAGE=$(<"$SITE_BUILD/.native-package")")
  [[ ! -r "$SITE_BUILD/.engine-package" ]] || env_args+=("LAPLACE_ENGINE_PACKAGE=$(<"$SITE_BUILD/.engine-package")")
  [[ ! -s "$SITE_BUILD/csharp/LaplaceNative.g.cs" ]] || env_args+=("LaplaceNativeGenerated=$SITE_BUILD/csharp")
  env "${env_args[@]}" dotnet "$@" 8>&-
}
# This checkout's migrator: the declared schema (db/schema) is read from the checkout, never from the installed release.
migrations() {
  local out="$SITE_WORK/migrations"
  [[ -n "${migrations_published:-}" ]] || {
    dotnet_app publish "$ROOT/app/Laplace.Migrations/Laplace.Migrations.csproj" -c Release --no-self-contained -o "$out" -v minimal --nologo
    migrations_published=1
  }
  ( cd "$ROOT" && LD_LIBRARY_PATH="$LAPLACE_INSTALL_PREFIX/lib" dotnet "$out/Laplace.Migrations.dll" "$@" )
}
phase_migrate() {
  need_pg
  say "migrate $LAPLACE_DBNAME"
  migrations up   # the declared schema is applied in full on every deploy
  migrations status
  if [[ -n "${LAPLACE_APP_DB:-}" ]]; then migrations app-check; fi
  verify_substrate_selection || fail "PostgreSQL did not select the installed module and prepared caches after migration"
  [[ "$(sql -c "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'p' AND ((n.nspname = 'public' AND c.relname = 'entity') OR (n.nspname = 'laplace' AND c.relname = 'entities'))")" -ge 1 ]] \
    || fail "partitioned entity storage is missing: the extension installed predates the schema"
}
# Compatible extension updates reconcile replaceable SQL/C bindings in place via
# storage-stamped reconcile scripts; only incompatible storage DDL invokes
# recreate_substrate.
phase_extensions() {
  need_pg
  say "extensions in $LAPLACE_DBNAME"
  local pg_sharedir ext_dir transition candidate
  pg_sharedir="$("$LAPLACE_PG_PREFIX/bin/pg_config" --sharedir)/extension"
  rm -f "$EXT_SHARE/extension"/laplace*--*--*.sql
  if [[ -w "$pg_sharedir" ]]; then rm -f "$pg_sharedir"/laplace*--*--*.sql; fi
  local ext avail installed module stale=()
  for ext in laplace; do
    avail="$(sql -c "SELECT default_version FROM pg_available_extensions WHERE name = '$ext'")"
    installed="$(sql -c "SELECT extversion FROM pg_extension WHERE extname = '$ext'")"
    [[ -n "$avail" ]] || fail "$ext is not available to $LAPLACE_DBNAME (extension_control_path)"
    if [[ -z "$installed" ]]; then installed="none yet: the migrations make it at $avail"
    else
      if [[ "$installed" != "$avail" ]]; then
        ext_dir='' transition=''
        for candidate in "$EXT_SHARE/extension" "$pg_sharedir"; do
          if [[ -f "$candidate/$ext.reconcile.sql" && -f "$candidate/$ext.verify-storage.sql" ]]; then
            ext_dir="$candidate"; break
          fi
        done
        if [[ -n "$ext_dir" ]] && [[ "$(sql -f "$ext_dir/$ext.verify-storage.sql" 2>/dev/null || true)" == ok ]]; then
          transition="$ext_dir/${ext}--${installed}--${avail}.sql"
          cp -f "$ext_dir/$ext.reconcile.sql" "$transition"
        fi
        if [[ "$(sql -c "SELECT count(*) FROM pg_extension_update_paths('$ext') WHERE source = '$installed' AND target = '$avail' AND path IS NOT NULL")" != 1 ]]; then
          [[ -z "$transition" ]] || rm -f "$transition"
          stale+=("$ext $installed -> $avail"); continue
        fi
        if ! PGOPTIONS="-c lock_timeout=${LAPLACE_DDL_LOCK_TIMEOUT:-20s}" sql -c "ALTER EXTENSION $ext UPDATE TO '$avail'" >/dev/null; then
          [[ -z "$transition" ]] || rm -f "$transition"
          return 1
        fi
        [[ -z "$transition" ]] || rm -f "$transition"
        installed="$installed -> $avail (in place)"
      fi
      if [[ "$ext" == laplace ]]; then
        module=''
        for candidate in "$EXT_SHARE/extension/laplace.control" "$pg_sharedir/laplace.control"; do
          if [[ -f "$candidate" ]]; then
            module="$(sed -nE "s/^module_pathname[[:space:]]*=[[:space:]]*'([^']+)'.*/\1/p" "$candidate" | head -1)"
            [[ -z "$module" ]] || break
          fi
        done
        [[ -n "$module" ]] || fail "laplace.control has no module_pathname"
        PGOPTIONS="-c lock_timeout=${LAPLACE_DDL_LOCK_TIMEOUT:-20s}" sql -1 \
          -c "CREATE OR REPLACE FUNCTION public.laplace_restore_function_bindings() RETURNS void LANGUAGE c AS '$module', 'laplace_restore_function_bindings'" \
          -c "SELECT public.laplace_restore_function_bindings()" >/dev/null
      fi
    fi
    echo "  $ext $installed"
  done
  [[ ${#stale[@]} -eq 0 ]] || recreate_substrate "${stale[@]}"
}

# The substrate database recreated from this checkout's declaration (Laplace.Migrations nuke): a replacement made with
# a fresh CREATE EXTENSION and the declared substrate schema, carrying the database's settings and grants, swapped in
# by name; the old database is dropped. The deployment declares whether a version change may recreate its substrate
# (LAPLACE_SUBSTRATE_RECREATE, machine.env or the delivery's environment):
#   version                          the substrate only; a database that also holds the application schema
#                                    (LAPLACE_APP_DBNAME unset or naming it) is refused
#   version-including-application    also a database that still holds the application schema, whose accounts, keys
#                                    and billing are then made again from the declaration (a host whose application
#                                    data is disposable, until it has an application database of its own)
#   unset                            refuse; recreate deliberately (Database maintenance workflow, operation=recreate)
recreate_substrate() {
  local why
  why="$(printf '%s, ' "$@")"; why="${why%, }"
  case "${LAPLACE_SUBSTRATE_RECREATE:-}" in
    version|version-including-application) ;;
    *) fail "$LAPLACE_DBNAME carries $why and extensions have no upgrade path; this host does not declare LAPLACE_SUBSTRATE_RECREATE=version: recreate it deliberately (Database maintenance workflow, database=substrate, operation=recreate)" ;;
  esac
  if [[ -z "${LAPLACE_APP_DBNAME:-}" || "$LAPLACE_APP_DBNAME" == "$LAPLACE_DBNAME" ]]; then
    [[ "$LAPLACE_SUBSTRATE_RECREATE" == version-including-application ]] \
      || fail "$LAPLACE_DBNAME carries $why and extensions have no upgrade path, but it also holds the application schema (LAPLACE_APP_DBNAME=${LAPLACE_APP_DBNAME:-unset}): give the application a database of its own before the substrate is recreated"
    say "recreate $LAPLACE_DBNAME ($why): substrate and the application schema it still holds"
  else
    say "recreate $LAPLACE_DBNAME ($why): substrate only, the application database $LAPLACE_APP_DBNAME is kept"
  fi
  migrations nuke --yes
}

# ------------------------------------------------------------------------------------------------ app + publish
# Each companion runs independently and resolves parsers from its own
# directory. Link only within this release, never to mutable build outputs
# or the currently installed site. Both rsync -H and tar retain these links.
stage_companion() {
  local app=$1 project=$2 dest="$1/$3"
  local parsers="$app/grammars"
  compgen -G "$parsers/*.so*" >/dev/null || fail "no staged grammar libraries at $parsers"
  dotnet_app publish "$ROOT/app/$project/$project.csproj" -c Release --no-self-contained \
    -o "$dest" -v minimal --nologo -p:LaplaceStagedGrammarRoot="$parsers"
  mkdir -p "$dest/grammars"
  ln "$parsers/"*.so* "$dest/grammars/"
}

# Everything is built and staged before the serving copy is touched (publish building before copy): the API with its
# native closure, the SPA, the migrations; then one sync into the app directory and a restart.
phase_app() {
  say "app: API, SPA, migrations, staged"
  local stage="$SITE_WORK/stage"
  rm -rf "$stage"; mkdir -p "$stage"
  dotnet_app publish "$ROOT/app/Laplace.Endpoints.OpenAICompat/Laplace.Endpoints.OpenAICompat.csproj" -c Release --no-self-contained -o "$stage/app" -v minimal --nologo
  stage_companion "$stage/app" Laplace.Migrations migrations
  mkdir -p "$stage/app/migrations/db/schema"
  cp -a "$ROOT/db/schema/." "$stage/app/migrations/db/schema/"
  # Runtime verification travels with the release; an installed host needs no
  # source checkout or build workspace to prove its authenticated native path.
  mkdir -p "$stage/app/operations/scripts/lib" "$stage/app/operations/deploy/linux"
  cp "$ROOT/scripts/verify-application-release.py" "$ROOT/scripts/install-stockfish.py" \
    "$ROOT/scripts/installation_paths.py" "$ROOT/scripts/machine-env.py" "$stage/app/operations/scripts/"
  cp "$ROOT/scripts/lib/chess_source_integrity.py" "$stage/app/operations/scripts/lib/"
  cp "$ROOT/deploy/linux/stockfish-release.json" "$stage/app/operations/deploy/linux/"
  [[ -f "$ROOT/web/openapi/openapi.json" ]] || fail "the endpoint build did not write web/openapi/openapi.json"
  python3 "$ROOT/scripts/web-artifact.py" build \
    --root "$ROOT" --manifest "$SITE_BUILD/web-build.json" 8>&-
  local web_dist
  web_dist="$(python3 "$ROOT/scripts/web-artifact.py" dist-dir --root "$ROOT")"
  [[ -f "$web_dist/index.html" ]] || fail "the web build wrote no dist/index.html"
  mkdir -p "$stage/app/wwwroot"; cp -a "$web_dist/." "$stage/app/wwwroot/"
  git -C "$ROOT" rev-parse HEAD > "$stage/app/.laplace-source-revision"
  python3 "$ROOT/scripts/web-artifact.py" source-sha --root "$ROOT" > "$stage/app/wwwroot/.laplace-web-source-revision"
  # The install phase collected the complete non-platform native closure. Keep
  # it together in every API, CLI, MCP and chess payload sent to another host.
  copy_native_runtime "$LAPLACE_INSTALL_PREFIX/lib" "$stage/app" "$SITE_BUILD/.native-runtime.sha256" || fail "Selected native libraries changed before packaging"
  local f
  for f in liblaplace.so liblaplace_engine_abi.so; do
    [[ -f "$stage/app/$f" ]] || fail "native runtime not staged: $f"
  done
  local zstd_library
  zstd_library=$(python3 "$ROOT/scripts/install-zstd.py" --build-dir "$SITE_BUILD/zstd")
  cp -fL "$zstd_library" "$stage/app/libzstd.so.1"
  mkdir -p "$stage/app/third-party-licenses/zstd"
  cp "$(dirname "$zstd_library")/LICENSE" "$(dirname "$zstd_library")/COPYING" "$stage/app/third-party-licenses/zstd/"
  python3 "$ROOT/scripts/check-zstd-runtime.py" --library "$stage/app/libzstd.so.1" \
    --require-version "$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["version"])' "$ROOT/deploy/zstd-release.json")"
  [[ -f "$stage/app/Laplace.Endpoints.OpenAICompat.dll" ]] || fail "API not staged"
  # the MCP server (laplace-mcp.service) in its own directory of the app, with the same native closure beside it
  stage_companion "$stage/app" Laplace.Endpoints.Mcp mcp-runtime
  [[ -f "$stage/app/mcp-runtime/Laplace.Endpoints.Mcp.dll" ]] || fail "MCP server not staged"
  # Chess entry points belong to the same monorepo release and native closure.
  stage_companion "$stage/app" Laplace.Chess.Uci uci
  stage_companion "$stage/app" Laplace.Endpoints.Lichess lichess-runtime
  [[ -x "$stage/app/uci/laplace-uci" && -f "$stage/app/lichess-runtime/Laplace.Endpoints.Lichess.dll" ]] || fail "chess runtimes not staged"
  # The UCI connector (Laplace-UCI) travels with the release; production publishes it from the installed app.
  local uci_source="${LAPLACE_UCI_SOURCE:-$LAPLACE_DEPSRC/Laplace-UCI}"
  [[ -f "$uci_source/src/Laplace.Uci/Laplace.Uci.csproj" ]] || fail "Laplace-UCI source is missing at $uci_source (LAPLACE_UCI_SOURCE)"
  dotnet_app publish "$uci_source/src/Laplace.Uci/Laplace.Uci.csproj" -c Release -r linux-x64 --self-contained false -o "$stage/app/uci-connector" -v minimal --nologo
  cp "$uci_source/setup.py" "$stage/app/uci-connector/"
  mkdir -p "$stage/app/uci-connector/installations" && cp "$uci_source/installations/"*.json "$stage/app/uci-connector/installations/"
  git -c "safe.directory=$uci_source" -C "$uci_source" rev-parse HEAD > "$stage/app/uci-connector/revision.txt"
  [[ -x "$stage/app/uci-connector/laplace-uci-connect" ]] || fail "UCI connector not staged"
  # Both API and MCP launch the same installed CLI. A serving host must not
  # depend on a runner checkout or an old in-repository build directory.
  stage_companion "$stage/app" Laplace.Cli cli
  local component cache cache_src
  for cache in "${site_caches[@]}"; do
    cache_src="$SITE_BUILD/share/laplace/$cache"
    cmp -s "$cache_src" "$LAPLACE_INSTALL_PREFIX/share/laplace/$cache" || fail "Installed cache differs from build: $cache"
    install -D -m 0644 "$cache_src" "$stage/app/share/laplace/$cache"
    for component in cli mcp-runtime uci lichess-runtime; do
      mkdir -p "$stage/app/$component/share/laplace"
      ln -f "$stage/app/share/laplace/$cache" "$stage/app/$component/share/laplace/$cache"
    done
  done
  install -m 0775 "$LAPLACE_INSTALL_PREFIX/bin/laplace" "$stage/app/laplace"
  # lpm beside the API (ResolveLpmBinary: <app>/bin/lpm; release root <app> holds share/laplace).
  local mcp_pkg
  mcp_pkg=$(<"$SITE_BUILD/.mcp-package")
  install -D -m 0775 "$mcp_pkg/bin/lpm" "$stage/app/bin/lpm"
  cmp -s "$mcp_pkg/lib/liblpm.so" "$stage/app/liblpm.so" || fail "Stale MCP library"
  python3 "$ROOT/deploy/linux/application-loader.py" --relocate "$stage/app"
  ( oneapi
    python3 "$ROOT/deploy/linux/verify-native-release.py" "$stage/app/liblaplace.so" \
      "$stage/app/liblaplace_engine_abi.so" "${LAPLACE_RECIPE_ENGINE_SOURCE:-$LAPLACE_DEPSRC/Laplace-Engine}" 8>&-
  )
  if [[ -e "$stage/app/grammars/pdfium.so" ]]; then
    install -m 0644 "$LAPLACE_INSTALL_PREFIX/lib/grammars/pdfium-LICENSES.txt" "$stage/app/cli/grammars/"
  fi
  if [[ -f "$LAPLACE_DATA/ISO639/iso-639-3_Name_Index.tab" ]]; then
    install -D -m 0644 "$LAPLACE_DATA/ISO639/iso-639-3_Name_Index.tab" "$stage/app/share/laplace/ISO639/iso-639-3_Name_Index.tab"
  fi
  for component in . cli mcp-runtime; do
    for cache in recipes firmware manifest; do
      if [[ -d "$LAPLACE_INSTALL_PREFIX/share/laplace/$cache" ]]; then
        mkdir -p "$stage/app/$component/share/laplace/$cache"
        cp -a "$LAPLACE_INSTALL_PREFIX/share/laplace/$cache/." "$stage/app/$component/share/laplace/$cache/"
      fi
    done
  done
  mkdir -p "$stage/app/cli/third-party-licenses"
  cp -a "$stage/app/third-party-licenses/zstd" "$stage/app/cli/third-party-licenses/"
  [[ -x "$stage/app/cli/Laplace.Cli" ]] || fail "CLI not staged"
  verify_cli_package "$stage/app/cli" || fail "staged CLI runtime verification failed"
  record_runtime "$stage/app"
  prepare_connector
  echo "  staged $(du -sh "$stage/app" | cut -f1) at $stage/app"
}

runtime_env() {
  local state=$1 share="$LAPLACE_INSTALL_PREFIX/share/laplace"
  [[ -s "$share/tier0.bin" ]] || fail "installed canonical Tier-0 cache is missing: $share/tier0.bin"
  cat <<EOF
LAPLACE_CLI_EXE=$LAPLACE_APP_DIR/cli/Laplace.Cli
LAPLACE_ENGINE_EXE=$LAPLACE_APP_DIR/cli/laplace
LAPLACE_TIER0=$share/tier0.bin
LAPLACE_FLAGS=$share/tier0.flags
LAPLACE_HIGHWAY=$share/highway.bin
LAPLACE_CHESS=$share/tier0.chess
LAPLACE_RECIPES=$share/recipes
LAPLACE_GRAMMARS=$LAPLACE_APP_DIR/cli/grammars
LAPLACE_MANIFEST=$share/manifest
LAPLACE_FIRMWARE=$share/firmware/program.firmware
LAPLACE_EXTERNAL=$LAPLACE_EXTERNAL
LAPLACE_DATA=$LAPLACE_DATA
LAPLACE_INSTALL_PREFIX=$LAPLACE_INSTALL_PREFIX
${state:+LAPLACE_AGENTS_CONFIG=$state/agents.json}
${state:+LAPLACE_OUT=$state/out}
${state:+LAPLACE_WORK=$state/work}
EOF
  if [[ -n "$state" && ! -d "$LAPLACE_DATA" ]]; then
    cat <<EOF
LAPLACE_CHESS_GAMES=$state/out/chess/laplace
LAPLACE_FIDE_LINKS_DIR=$state/out/chess/fide/links
LAPLACE_FIDE_SNAPSHOT=$state/out/chess/fide/rating-list.snapshot.json.gz
EOF
  fi
}

api_env() {
  local env_file="$LAPLACE_APP_DIR/laplace-api.env"
  # Only the serving process uses the restricted login. Migrations retain the owner.
  [[ -z "${LAPLACE_APP_RUNTIME_DB:-}" || -n "${LAPLACE_APP_DB:-}" ]] || fail "application runtime selection requires the migration database declaration"
  [[ -f "$env_file" ]] || install -m 0664 "$ROOT/deploy/linux/laplace-api.env.example" "$env_file"
  local shared gc_conserve='' mem_kb
  shared=$(runtime_env "${LAPLACE_API_STATE_DIR:-}") || fail "API runtime selection failed"
  mem_kb=$(awk '/^MemTotal:/{print $2}' /proc/meminfo 2>/dev/null || echo 0)
  if [[ "$mem_kb" =~ ^[0-9]+$ ]] && (( mem_kb > 0 && mem_kb < 8388608 )); then
    gc_conserve=5
  fi
  python3 "$ROOT/deploy/linux/platform-owner-policy.py" --apply-api-env "$env_file" --runtime-stdin <<EOF
$shared
LAPLACE_DB=${LAPLACE_DATABASE_RUNTIME_DB:-$LAPLACE_DB}
LAPLACE_APP_DB=${LAPLACE_APP_RUNTIME_DB:-${LAPLACE_APP_DB:-}}
LD_LIBRARY_PATH=$LAPLACE_APP_DIR:$LAPLACE_INSTALL_PREFIX/lib
ASPNETCORE_URLS=$LAPLACE_API_URL
LAPLACE_UCI=$LAPLACE_APP_DIR/uci/laplace-uci
LAPLACE_DATA_PROTECTION_KEYS=${LAPLACE_DATA_PROTECTION_KEYS:-$LAPLACE_INSTALL_PREFIX/secrets/data-protection}
DOTNET_GCHeapHardLimitPercent=${LAPLACE_API_GC_HEAP_PERCENT:-60}
${gc_conserve:+DOTNET_GCConserveMemory=$gc_conserve}
${LAPLACE_WORKLOAD_POLICY_FILE:+LAPLACE_WORKLOAD_POLICY_FILE=$LAPLACE_WORKLOAD_POLICY_FILE}
${LAPLACE_PUBLIC_BASE_URL:+LAPLACE_PUBLIC_BASE_URL=$LAPLACE_PUBLIC_BASE_URL}
EOF
}

mcp_env() {
  local env_file="$LAPLACE_APP_DIR/laplace-mcp.env"
  {
    runtime_env "${LAPLACE_MCP_STATE_DIR:-}"
    cat <<EOF
LAPLACE_DB=${LAPLACE_MCP_RUNTIME_DB:-$LAPLACE_DB}
LAPLACE_PGPORT=$PGPORT
LD_LIBRARY_PATH=$LAPLACE_APP_DIR/mcp-runtime:$LAPLACE_INSTALL_PREFIX/lib
LAPLACE_MCP_HTTP_PORT=$LAPLACE_MCP_HTTP_PORT
LAPLACE_MCP_ORIGIN=$LAPLACE_MCP_ORIGIN
${LAPLACE_MCP_LOG_DIR:+LAPLACE_OPS_LOG_DIR=$LAPLACE_MCP_LOG_DIR}
EOF
  } > "$env_file.new"
  chmod 0664 "$env_file.new"; mv -f "$env_file.new" "$env_file"
}

phase_publish() {
  say "publish into $LAPLACE_APP_DIR"
  [[ -d "$SITE_WORK/stage/app" ]] || fail "nothing staged: run the app phase first"
  revision "$SITE_WORK/stage/app" >/dev/null
  [[ -d "$LAPLACE_APP_DIR" && -w "$LAPLACE_APP_DIR" ]] || fail "$LAPLACE_APP_DIR is missing or not writable: sudo deploy/linux/site-host.sh"
  # Check the same verifier used by phase_smoke before replacing any installed files.
  python3 "$ROOT/scripts/verify-application-release.py" --base "${LAPLACE_PUBLIC_BASE_URL:-$LAPLACE_API_URL}" \
    --check-identity || fail "release verification identity unavailable; installed application left in place"
  if [[ -d "$SITE_WORK/stage/share/laplace" ]]; then
    [[ -d "$LAPLACE_INSTALL_PREFIX/share" && -w "$LAPLACE_INSTALL_PREFIX/share" ]] || fail "$LAPLACE_INSTALL_PREFIX/share is missing or not writable"
    mkdir -p "$LAPLACE_INSTALL_PREFIX/share/laplace"
    rsync -a --delete "$SITE_WORK/stage/share/laplace/" "$LAPLACE_INSTALL_PREFIX/share/laplace/"
  fi
  rsync -aH --delete --delay-updates \
    --exclude-from="$ROOT/deploy/linux/site-local.exclude" \
    "$SITE_WORK/stage/app/" "$LAPLACE_APP_DIR/"
  verify_runtime "$LAPLACE_APP_DIR" "$SITE_WORK/stage/app"
  python3 "$ROOT/deploy/linux/application-loader.py" "$LAPLACE_APP_DIR"
  mkdir -p "$LAPLACE_APP_DIR/logs"
  api_env
  mcp_env
  echo "  $(cat "$LAPLACE_APP_DIR/.laplace-source-revision")"
}

# Regenerate runtime configuration without rebuilding or replacing application files.
phase_configure() {
  say "configure runtime environment"
  [[ -d "$LAPLACE_APP_DIR" && -w "$LAPLACE_APP_DIR" ]] || fail "$LAPLACE_APP_DIR is not writable"
  api_env
  mcp_env
}

# The runner has no sudo: a root-owned path unit (site-host.sh) restarts laplace-api when this file changes.
phase_restart() {
  say "restart laplace-api"
  local trigger="$LAPLACE_LOCKS/restart-api" i previous current
  previous=$(systemctl show -p InvocationID --value laplace-api)
  [[ -w "$LAPLACE_LOCKS" ]] || fail "$LAPLACE_LOCKS is not writable (Operations setup.sh)"
  date -u +%FT%TZ > "$trigger"
  for i in $(seq 90); do
    sleep 2
    current=$(systemctl show -p InvocationID --value laplace-api)
    [[ -n "$current" && "$current" != "$previous" && "$(systemctl show -p ActiveState --value laplace-api 2>/dev/null)" == active ]] &&
      curl -fsS -m 5 "$LAPLACE_API_URL/health" >/dev/null 2>&1 && { echo "  up after $((i * 2)) s"; restart_mcp; restart_chess_controller; refresh_uci_connector; return 0; }
  done
  systemctl status laplace-api --no-pager 2>&1 | tail -20 || true
  fail "laplace-api did not answer $LAPLACE_API_URL/health within 180 s"
}

# The MCP endpoint restarts the same way on database hosts where a local Unix-domain socket
# and enabled laplace-mcp.service exist. Hosting-only hosts (remote LAPLACE_PGHOST, proxying
# /mcp via LAPLACE_MCP_UPSTREAM) or hosts where root has not declared/enabled it pass over
# local restart while smoke still verifies $LAPLACE_SITE_URL/mcp.
mcp_declared() {
  [[ "${PGHOST:-/tmp}" == /* ]] &&
    systemctl cat laplace-mcp.service >/dev/null 2>&1 &&
    systemctl is-enabled --quiet laplace-mcp.service 2>/dev/null
}
restart_mcp() {
  local trigger="$LAPLACE_LOCKS/restart-mcp" i previous current
  if ! mcp_declared; then
    if [[ "${PGHOST:-/tmp}" != /* ]]; then
      echo "  laplace-mcp.service runs on the database host ($PGHOST), not locally"
    else
      echo "  laplace-mcp.service is not declared on this host: sudo bash deploy/linux/site-host.sh"
    fi
    return 0
  fi
  previous=$(systemctl show -p InvocationID --value laplace-mcp)
  date -u +%FT%TZ > "$trigger"
  for i in $(seq 60); do
    sleep 2
    current=$(systemctl show -p InvocationID --value laplace-mcp)
    [[ -n "$current" && "$current" != "$previous" && "$(systemctl show -p ActiveState --value laplace-mcp 2>/dev/null)" == active ]] &&
      curl -fsS -m 5 "$LAPLACE_MCP_URL/health/live" >/dev/null 2>&1 && { echo "  laplace-mcp up after $((i * 2)) s"; return 0; }
  done
  systemctl status laplace-mcp --no-pager 2>&1 | tail -20 || true
  fail "laplace-mcp did not answer $LAPLACE_MCP_URL/health/live within 120 s"
}

restart_chess_controller() {
  local declaration="${LAPLACE_CHESS_DEPLOYMENT_CONFIG:-/etc/laplace-mono/chess/deployment.json}"
  if [[ ! -f "$declaration" ]]; then
    if systemctl cat laplace-mono-lichess.service >/dev/null 2>&1; then
      fail "The installed chess controller has no delivery declaration: run monorepo chess host setup"
    fi
    return 0
  fi
  local values service trigger previous current i
  values=$(python3 - "$declaration" <<'PY'
import json, re, sys
c = json.load(open(sys.argv[1]))
if not re.fullmatch(r'[a-zA-Z0-9_-]+\.service', c['service']) or not re.fullmatch(r'/[a-zA-Z0-9_./-]+', c['trigger']):
    raise ValueError('Invalid installed chess delivery declaration')
print(c['service'])
print(c['trigger'])
PY
  ) || fail "Cannot read the installed chess delivery declaration"
  service=${values%%$'\n'*}; trigger=${values#*$'\n'}
  systemctl is-active --quiet "${service%.service}-restart.path" || fail "Chess restart path is not installed or active"
  previous=$(systemctl show -p InvocationID --value "$service")
  date -u +%FT%TZ > "$trigger"
  for i in $(seq 90); do
    sleep 2
    current=$(systemctl show -p InvocationID --value "$service")
    if [[ -n "$current" && "$current" != "$previous" && "$(systemctl show -p ActiveState --value "$service")" == active ]]; then
      echo "  $service restarted for the delivered revision"; return 0
    fi
  done
  fail "The installed chess controller did not restart within 180 s"
}

# The runner has no sudo. Chess host setup installs a root path unit that runs
# setup.py --refresh when this trigger changes. A host with no delivery.json has
# not armed that unit yet; API delivery still proceeds.
refresh_uci_connector() {
  local declaration="/etc/laplace-mono/uci/delivery.json"
  [[ -f "$declaration" ]] || { echo "  UCI connector render is not armed on this host"; return 0; }
  local values service trigger unit rest previous current i
  values=$(python3 - "$declaration" <<'PY'
import json, re, sys
c = json.load(open(sys.argv[1]))
if (not re.fullmatch(r'[a-zA-Z0-9_-]+\.service', c['service'])
        or not re.fullmatch(r'/[a-zA-Z0-9_./-]+', c['trigger'])
        or not re.fullmatch(r'[a-z0-9-]+\.path', c['unit'])):
    raise ValueError('Invalid installed UCI delivery declaration')
print(c['service'])
print(c['trigger'])
print(c['unit'])
PY
  ) || fail "Cannot read the installed UCI delivery declaration"
  service=${values%%$'\n'*}
  rest=${values#*$'\n'}
  trigger=${rest%%$'\n'*}
  unit=${rest#*$'\n'}
  systemctl is-active --quiet "$unit" || fail "UCI connector render path is not installed or active"
  previous=$(systemctl show -p InvocationID --value "$service")
  date -u +%FT%TZ > "$trigger"
  for i in $(seq 45); do
    sleep 2
    current=$(systemctl show -p InvocationID --value "$service")
    if [[ -n "$current" && "$current" != "$previous" && "$(systemctl show -p ActiveState --value "$service")" == active ]]; then
      echo "  $service re-rendered for the delivered revision"; return 0
    fi
  done
  fail "The installed UCI connector did not re-render within 90 s"
}

# ------------------------------------------------------------------------------------------------ bundle, receive
# The verified build host supplies the serving host. One directory travels through the pipeline
# as an artifact: the staged app with its native closure, and the perf-caches the API reads. Nothing else of the
# build host's goes along, and the hosting host builds nothing: it needs dotnet, nginx and the directories
# site-host.sh makes.
phase_bundle() {
  say "bundle for the hosting host"
  local b="$SITE_WORK/bundle" digest archive
  [[ -d "$SITE_WORK/stage/app" ]] || fail "nothing staged: run the app phase first"
  revision "$SITE_WORK/stage/app" >/dev/null
  verify_runtime "$SITE_WORK/stage/app"
  [[ "${GITHUB_ACTIONS:-}" != true || ( "$(hostname -s)" == hart-cloud && -n "${LAPLACE_QUALIFIED_CACHES:-}" ) ]] ||
    fail "Only the qualified cloud builder can seal a production deployment"
  mkdir -p "$b"
  # One production delta, scoped to this run and the installed file inventory.
  archive="$b/laplace-site.tar.gz"
  digest=$(python3 "$ROOT/deploy/linux/deduplicate-release.py" "$SITE_WORK/stage/app" \
    "$LAPLACE_INSTALL_PREFIX/share/laplace" | gzip -1n | tee "$archive" | sha256sum)
  if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
    printf 'path=%s\nidentity=laplace-site-%s-%s\nsha256=%s\n' \
      "$archive" "$GITHUB_RUN_ID" "$GITHUB_RUN_ATTEMPT" "${digest%% *}" >> "$GITHUB_OUTPUT"
  fi
  echo "  $(du -h "$archive" | cut -f1) at $archive: $(cat "$SITE_WORK/stage/app/.laplace-source-revision")"
}

verify_cli_package() {
  local cli="$1" cache
  for cache in "${site_caches[@]}"; do
    [[ -s "$cli/share/laplace/$cache" ]] || { echo "CLI package is missing $cache" >&2; return 1; }
  done
  local engine="$cli/laplace" estate="$cli/share/laplace" gdir="$cli/grammars"
  if [[ ! -x "$engine" ]]; then
    engine="$cli/native/recipe-engine/bin/laplace"
    estate="$cli/native/recipe-engine/share/laplace"
    gdir="$(dirname "$engine")/grammars"
  fi
  [[ -x "$engine" && -s "$estate/firmware/program.firmware" ]] || { echo "CLI Native query compiler is missing" >&2; return 1; }
  # The compiled image includes the ordered transitive include tree. Compare
  # the readers on the same root bytes, including the final newline, and
  # check the compiled image against the package's default selection.
  env -u LAPLACE_ENGINE_BUILD -u LAPLACE_INSTALL_PREFIX -u LAPLACE_FIRMWARE \
    LD_LIBRARY_PATH="$cli" LAPLACE_RECIPES="$estate/recipes" LAPLACE_GRAMMARS="$gdir" \
    LAPLACE_TIER0="$cli/share/laplace/tier0.bin" LAPLACE_HIGHWAY="$cli/share/laplace/highway.bin" \
    python3 - "$SITE_WORK" "$cli/Laplace.Cli" "$engine" "$estate/firmware/program.firmware" <<'PY'
import json, re, subprocess, sys, tempfile
from pathlib import Path
work, cli, engine, firmware = sys.argv[1:]
def read(*args):
    result = subprocess.run(args, cwd=work, stdout=subprocess.PIPE)
    if result.returncode:
        raise SystemExit(f"{args[0]} failed with exit {result.returncode}")
    return result.stdout

with tempfile.TemporaryDirectory(dir=work) as temp:
    routes = Path(temp) / "tier0.routes"
    program = json.loads(read(engine, "firmware", "--operation", "pull", "--firmware", firmware, "--routes", str(routes)))
    if routes.read_bytes() != (Path(firmware).parent.parent / "tier0.routes").read_bytes():
        raise SystemExit("Installed routes differ from the packaged firmware and highway")
identity = program.get("firmware_id")
if program.get("operation") != "pull" or not re.fullmatch("[0-9a-f]{32}", identity or "") or not int(identity, 16):
    raise SystemExit("Native compiler returned no valid pull program identity")
source = Path(firmware).read_bytes()
root = json.loads(read(engine, "text", "--segments", source)).get("entity")
if not re.fullmatch("[0-9a-f]{32}", root or "") or not int(root, 16):
    raise SystemExit("Native decomposition returned no firmware source identity")
tree = read(cli, "decompose", source).decode().rstrip("\r\n")
if not re.fullmatch(root + r"\ttier=[0-9]+\tnodes=[1-9][0-9]*", tree):
    raise SystemExit("Managed decomposition differs from the selected native firmware source")
selected = json.loads(read(engine, "firmware", "--operation", "pull"))
if selected.get("operation") != "pull" or selected.get("firmware_id") != identity:
    raise SystemExit("Default firmware image differs from the selected packaged program")
print("Compiled firmware image:", identity, "managed and native source:", tree)
PY
}

prepare_connector() {
  case "${LAPLACE_DELIVERY_ENVIRONMENT:-}" in
    staging|production)
      OPERATIONS="${LAPLACE_OPERATIONS_REVISION:?}" LAPLACE_APP_DIR="$SITE_WORK/stage/app" \
        bash "$ROOT/deploy/linux/activate-connector.sh" "$(hostname -s)" --prepare-only ;;
  esac
}

phase_receive() {
  say "receive the bundle"
  local b="$SITE_WORK/bundle"
  [[ -f "$b/laplace-site.tar.gz" ]] || fail "missing verified archive at $b/laplace-site.tar.gz"
  # Match the independent build job digest before
  # replacing the previous stage, extracting any member or running migrations.
  if [[ "${LAPLACE_DELIVERY_ENVIRONMENT:-}" == production || -n "${LAPLACE_BUNDLE_SHA256:-}" ]]; then
    [[ "${LAPLACE_BUNDLE_SHA256:-}" =~ ^[0-9a-f]{64}$ ]] || fail "missing cloud bundle SHA-256"
    (cd "$b" && printf '%s  laplace-site.tar.gz\n' "$LAPLACE_BUNDLE_SHA256" | sha256sum -c -) || fail "received bundle differs from the cloud digest"
  fi
  rm -rf "$SITE_WORK/stage"; mkdir -p "$SITE_WORK/stage/share"
  tar -xzf "$b/laplace-site.tar.gz" -C "$SITE_WORK/stage" --no-same-owner
  if [[ "${LAPLACE_DELIVERY_ENVIRONMENT:-}" == production || -f "$SITE_WORK/stage/laplace-reuse.json" ]]; then
    python3 "$ROOT/deploy/linux/deduplicate-release.py" restore "$SITE_WORK/stage" \
      "$LAPLACE_APP_DIR" "$LAPLACE_INSTALL_PREFIX/share/laplace"
  fi
  if [[ "${LAPLACE_DELIVERY_ENVIRONMENT:-}" == staging ]]; then
    [[ "$(cache_digest "$SITE_WORK/stage/share/laplace")" == "$(cache_digest "$LAPLACE_INSTALL_PREFIX/share/laplace")" ]] ||
      fail "Received caches differ from the migrated staging database"
  fi
  [[ -f "$SITE_WORK/stage/app/Laplace.Endpoints.OpenAICompat.dll" ]] || fail "bundle API is missing"
  revision "$SITE_WORK/stage/app" >/dev/null
  verify_runtime "$SITE_WORK/stage/app"
  [[ -d "$SITE_WORK/stage/share/laplace" ]] || fail "bundle perf-caches are missing"
  [[ -x "$SITE_WORK/stage/app/cli/Laplace.Cli" ]] || fail "bundle CLI is missing or not executable"
  verify_cli_package "$SITE_WORK/stage/app/cli" || fail "received CLI runtime verification failed"
  python3 "$ROOT/deploy/linux/application-loader.py" "$SITE_WORK/stage/app"
  prepare_connector
  echo "  $(cat "$SITE_WORK/stage/app/.laplace-source-revision")"
}

# ------------------------------------------------------------------------------------------------ smoke
phase_smoke() {
  say smoke
  local rc=0 url code installed_revision client_origin
  if [[ -n "${LAPLACE_DELIVERY_ENVIRONMENT:-}" && "${LAPLACE_VERIFY_INSTALLED:-}" != 1 ]]; then
    verify_runtime "$LAPLACE_APP_DIR" "$SITE_WORK/stage/app"
  else
    verify_runtime "$LAPLACE_APP_DIR"
  fi
  python3 "$ROOT/deploy/linux/application-loader.py" "$LAPLACE_APP_DIR"
  if ! installed_revision=$(revision "$LAPLACE_APP_DIR"); then installed_revision=unknown; rc=1; fi
  if verify_cli_package "$LAPLACE_APP_DIR/cli"; then
    echo '| Installed monorepo CLI caches and native decomposition | passed |' >> "$SUMMARY"
  else
    echo '| Installed monorepo CLI caches and native decomposition | FAILED |' >> "$SUMMARY"
    rc=1
  fi
  {
    echo "### Laplace monorepo site on $(hostname)"
    echo
    echo "| read | status |"
    echo "|---|---|"
  } >> "$SUMMARY"
  for url in "$LAPLACE_API_URL/health" "$LAPLACE_API_URL/" "$LAPLACE_API_URL/openapi/v1.json" "$LAPLACE_API_URL/v1/models" \
             "$LAPLACE_SITE_URL/health" "$LAPLACE_SITE_URL/" "$LAPLACE_SITE_URL/writer"; do
    code="$(curl -s -o /dev/null -w '%{http_code}' -m 20 "$url" || true)"
    printf '  %-44s %s\n' "$url" "$code"; echo "| \`$url\` | $code |" >> "$SUMMARY"
    [[ "$code" == 200 ]] || rc=1
  done
  # What keeps this host serving after a reboot, as Laplace-Operations setup.sh declares it. The runner cannot write
  # /etc, so a host missing these fails the readback here, by name, instead of passing until its next boot takes it
  # down (hart-prod 2026-12-09: nginx failed resolving its tailnet upstream; /run/lock/laplace was gone).
  local declared repair
  for declared in "/etc/tmpfiles.d/laplace.conf:locks" "/etc/systemd/system/nginx.service.d/laplace-network.conf:nginx-repair"; do
    repair=${declared##*:}; declared=${declared%:*}
    if [[ -r "$declared" ]] && grep -q . "$declared"; then
      printf '  %-44s %s\n' "$declared" declared; echo "| boot declaration \`$declared\` | declared |" >> "$SUMMARY"
    else
      printf '  %-44s %s\n' "$declared" "MISSING: sudo Laplace-Operations/setup.sh $repair"
      echo "| boot declaration \`$declared\` | MISSING (sudo Laplace-Operations/setup.sh $repair) |" >> "$SUMMARY"; rc=1
    fi
  done
  # The MCP endpoint, where the host declares it: alive on its port; through the site it refuses a caller without the
  # token (401) and answers one that has it (initialize: 200).
  if mcp_declared || [[ -n "${LAPLACE_MCP_UPSTREAM:-}" ]]; then
    local token init='{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"site.sh smoke","version":"1"}}}'
    if mcp_declared; then
      code="$(curl -s -o /dev/null -w '%{http_code}' -m 20 "$LAPLACE_MCP_URL/health/live" || true)"
      printf '  %-44s %s\n' "$LAPLACE_MCP_URL/health/live" "$code"; echo "| \`$LAPLACE_MCP_URL/health/live\` | $code |" >> "$SUMMARY"; [[ "$code" == 200 ]] || rc=1
    fi
    code="$(curl -s -o /dev/null -w '%{http_code}' -m 20 -X POST -H 'Content-Type: application/json' -d "$init" "$LAPLACE_SITE_URL/mcp" || true)"
    printf '  %-44s %s\n' "$LAPLACE_SITE_URL/mcp, no token" "$code"; echo "| \`$LAPLACE_SITE_URL/mcp\` without a token (401) | $code |" >> "$SUMMARY"; [[ "$code" == 401 ]] || rc=1
    token="$(python3 -c 'import pathlib,shlex,sys; lines=pathlib.Path(sys.argv[1]).read_text().splitlines(); print(next(shlex.split(line.partition("=")[2])[0] for line in lines if line.startswith("LAPLACE_MCP_TOKEN=")))' "$LAPLACE_INSTALL_PREFIX/secrets/mcp.env")"
    code="$(curl -s -o /dev/null -w '%{http_code}' -m 20 -X POST -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' -H "Authorization: Bearer $token" -d "$init" "$LAPLACE_SITE_URL/mcp" || true)"
    printf '  %-44s %s\n' "$LAPLACE_SITE_URL/mcp, initialize" "$code"; echo "| \`$LAPLACE_SITE_URL/mcp\` initialize, with the token | $code |" >> "$SUMMARY"; [[ "$code" == 200 ]] || rc=1
  else
    echo "  laplace-mcp.service is not declared on this host: sudo bash deploy/linux/site-host.sh"; echo "| MCP endpoint | not declared on this host |" >> "$SUMMARY"
  fi
  # An empty substrate database is valid; unavailable SQL, authentication, native execution or
  # incompatible loaded artifacts are deployment failures and block promotion.
  local controller_checks=()
  if [[ -f "${LAPLACE_CHESS_DEPLOYMENT_CONFIG:-/etc/laplace-mono/chess/deployment.json}" ]]; then
    controller_checks+=(--chess-controller)
  fi
  if python3 "$ROOT/scripts/verify-application-release.py" --base "${LAPLACE_PUBLIC_BASE_URL:-$LAPLACE_API_URL}" \
      --state-file "${LAPLACE_VERIFICATION_STATE:-$LAPLACE_APP_DIR/logs/application-verification.json}" "${controller_checks[@]}"; then
    echo '| Authenticated SQL, native storage proof and installed dependencies | passed |' >> "$SUMMARY"
  else
    echo '| Authenticated installed runtime | FAILED |' >> "$SUMMARY"
    rc=1
  fi
  client_origin="${LAPLACE_PUBLIC_BASE_URL:-}"
  if [[ -z "$client_origin" && "$LAPLACE_SITE_URL" == https://* ]]; then
    client_origin="$LAPLACE_SITE_URL"
  fi
  if [[ -z "$client_origin" ]]; then
    client_origin=$(python3 "$ROOT/deploy/linux/configure-nginx.py" \
      --configuration "${LAPLACE_PRIVATE_ORIGINS:-$ROOT/deploy/private-origins.json}" --print-origin) || return 1
  fi
  # Routine verification reads the installed service without admitting synthetic
  # corpus content or creating ingestion runs. Write/round-trip qualification uses
  # --document-roundtrip explicitly against an isolated test installation.
  if [[ -r /usr/local/libexec/laplace-mono/database-sync.py ]]; then
    if grep -q 'perfcache_receipt' /usr/local/libexec/laplace-mono/database-sync.py; then
      echo "::error::Installed /usr/local/libexec/laplace-mono/database-sync.py still references removed perfcache_receipt; run sudo bash deploy/linux/site-host.sh --refresh-only" >&2
      echo '| Installed database-sync.py contract | FAILED (stale perfcache_receipt) |' >> "$SUMMARY"
      rc=1
    elif ! cmp -s "$ROOT/deploy/linux/runtime/database-sync.py" /usr/local/libexec/laplace-mono/database-sync.py; then
      echo "::warning::Installed /usr/local/libexec/laplace-mono/database-sync.py differs from repository copy; run sudo bash deploy/linux/site-host.sh --refresh-only"
      echo '| Installed database-sync.py contract | drift warning (re-run site-host.sh --refresh-only) |' >> "$SUMMARY"
    else
      echo '| Installed database-sync.py contract | current |' >> "$SUMMARY"
    fi
  fi
  if python3 "$ROOT/scripts/run-authenticated-verification.py" --base "$client_origin" -- \
      python3 "$ROOT/scripts/verify-installed-api-client.py" --cli "$LAPLACE_APP_DIR/cli/Laplace.Cli" \
      --base "$client_origin" --work "$SITE_WORK"; then
    echo '| Installed authenticated CLI catalog and substrate read | passed |' >> "$SUMMARY"
  else
    echo '| Installed authenticated CLI catalog and substrate read | FAILED |' >> "$SUMMARY"
    rc=1
  fi
  {
    echo
    echo "- revision: \`$installed_revision\`"
    echo "- database: \`$LAPLACE_DBNAME\` on \`$PGHOST:$PGPORT\`; $(sql -c "SELECT string_agg(extname || ' ' || extversion, ', ' ORDER BY extname) FROM pg_extension WHERE extname LIKE 'laplace%'" 2>/dev/null)"
    echo "- size: $(sql -c "SELECT pg_size_pretty(pg_database_size(current_database()))" 2>/dev/null)"
  } >> "$SUMMARY"
  return "$rc"
}

phase_readback() {
  revision "$LAPLACE_APP_DIR"
  verify_runtime "$LAPLACE_APP_DIR"
  python3 "$ROOT/deploy/linux/application-loader.py" "$LAPLACE_APP_DIR"
}

phase_status() {
  python3 "$ROOT/scripts/site-status.py" --app-dir "$LAPLACE_APP_DIR" \
    --machine-file "${LAPLACE_MACHINE_ENV:-/etc/laplace/machine.env}"
}

phase_reconcile() {
  say "reconcile highway masks in $PGDATABASE on $PGHOST:$PGPORT as $PGUSER"
  bash "$ROOT/scripts/reconcile-highway-masks.sh" "$PGDATABASE"
  bash "$ROOT/scripts/check-database-health.sh" --installed-runtime "$PGDATABASE"
}

phase_chess_lab() {
  local uci="${LAPLACE_UCI:-$LAPLACE_APP_DIR/uci/laplace-uci}"
  [[ -x "$uci" ]] || fail "installed UCI command is missing: $uci"
  say "update declared chess tools for $LAPLACE_APP_DIR"
  LAPLACE_APP_DIR="$LAPLACE_APP_DIR" bash "$ROOT/scripts/bootstrap-chess-lab.sh"
  phase_restart
  LAPLACE_APP_DIR="$LAPLACE_APP_DIR" python3 "$ROOT/scripts/chess-runtime-env.py" --prefix "$LAPLACE_INSTALL_PREFIX" -- "$uci" check
}

# ------------------------------------------------------------------------------------------------ seed, serve
# The foundation through the monorepo's own seed path (ensure-foundation.sh: the CLI's layer-checked ingest).
phase_seed() {
  say "seed $LAPLACE_DBNAME: the foundation"
  local cli="$SITE_WORK/cli"
  dotnet_app publish "$ROOT/app/Laplace.Cli/Laplace.Cli.csproj" -c Release --no-self-contained -o "$cli" -v minimal --nologo
  # the CLI runs on the installed native closure (ingest-source.sh compares the two byte for byte)
  cp -fL "$LAPLACE_INSTALL_PREFIX"/lib/{liblaplace.so,liblaplace_engine_abi.so} "$cli/"
  mkdir -p "$SITE_WORK/scratch" "$SITE_WORK/ingest-logs/ops"
  # shellcheck disable=SC2086
  INGEST="$LAPLACE_DATA" \
    LAPLACE_INGEST_RUNTIME="$cli" LAPLACE_SCRATCH_ROOT="$SITE_WORK/scratch" INGEST_LOGDIR="$SITE_WORK/ingest-logs" \
    bash "$ROOT/scripts/ensure-foundation.sh" ${LAPLACE_SEED_ARGS:-}
}

# The API by hand, in the foreground, from the staged copy (no unit, no app directory): a proof before root has run.
phase_serve() {
  say "serve the staged API on $LAPLACE_API_URL"
  local app="$SITE_WORK/stage/app" t0
  t0="$LAPLACE_INSTALL_PREFIX/share/laplace/tier0.bin"
  [[ -s "$t0" ]] || fail "installed canonical Tier-0 cache is missing: $t0"
  cd "$app"
  exec 8>&- # The foreground runtime is not a deployment transaction.
  LD_LIBRARY_PATH="$app:$LAPLACE_INSTALL_PREFIX/lib" ASPNETCORE_URLS="$LAPLACE_API_URL" ASPNETCORE_ENVIRONMENT=Production \
    LAPLACE_TIER0="$t0" LAPLACE_FLAGS="$LAPLACE_INSTALL_PREFIX/share/laplace/tier0.flags" \
    LAPLACE_HIGHWAY="$LAPLACE_INSTALL_PREFIX/share/laplace/highway.bin" LAPLACE_CHESS="$LAPLACE_INSTALL_PREFIX/share/laplace/tier0.chess" \
    LAPLACE_RECIPES="$LAPLACE_INSTALL_PREFIX/share/laplace/recipes" LAPLACE_GRAMMARS="$app/cli/grammars" \
    LAPLACE_MANIFEST="$LAPLACE_INSTALL_PREFIX/share/laplace/manifest" LAPLACE_FIRMWARE="$LAPLACE_INSTALL_PREFIX/share/laplace/firmware/program.firmware" \
    LAPLACE_AUTH_MODE=header LAPLACE_BILLING_BYPASS=true \
    exec dotnet "$app/Laplace.Endpoints.OpenAICompat.dll"
}

# Database checks of the deployed installation, run against what delivery just installed and migrated, never a
# database of their own: the platform authority tests touch only the users and owners they create and remove, and the
# band-health contract runs inside a transaction it rolls back.
phase_checks() {
  say "checks against the deployed $LAPLACE_DBNAME${LAPLACE_APP_DBNAME:+ and $LAPLACE_APP_DBNAME}"
  # The substrate's regression suite, against the extensions this delivery installed, in a scratch database that
  # takes $LAPLACE_DBNAME's extension settings.
  PG_CONFIG="$LAPLACE_PG_PREFIX/bin/pg_config" \
    LAPLACE_POSTGRES_TESTS="${LAPLACE_POSTGRES_SOURCE:-$(dirname "$ROOT")/Laplace-postgres}/tests" \
    LAPLACE_REGRESS_DB="laplace_regress_substrate_${GITHUB_RUN_ID:-$$}" \
    bash "$ROOT/tests/substrate-regress.sh" "$LAPLACE_DBNAME" || fail "laplace_substrate regression suite failed"
  local results="${RUNNER_TEMP:-$SITE_WORK}/authority-results"
  LAPLACE_TEST_APP_DB="${LAPLACE_APP_DB:-$LAPLACE_DB}" dotnet_app test     "$ROOT/app/Laplace.Endpoints.OpenAICompat.Tests/Laplace.Endpoints.OpenAICompat.Tests.csproj" -c Release --nologo     -p:LAPLACE_BUILD_ROOT="$SITE_BUILD/authority" -p:OpenApiGenerateDocuments=false     --filter 'FullyQualifiedName~PlatformInitialRoleDatabaseTests|FullyQualifiedName~PlatformOwner|FullyQualifiedName~BrowserDataProtectionTests'     --logger 'trx;LogFileName=authority.trx' --results-directory "$results" || fail "platform authority checks failed"
  python3 - "$results/authority.trx" <<'PY2'
import sys, xml.etree.ElementTree as ET
c = ET.parse(sys.argv[1]).getroot().find('.//{*}Counters').attrib
if c.get('total') != c.get('passed') or int(c.get('total', '0')) == 0:
    raise SystemExit('Every platform authority check must run and pass without skips: %s' % c)
PY2
  bash "$ROOT/tests/relation-band-health.sh"
}
phase_migrate_app() {
  [[ -n "${LAPLACE_APP_DB:-}" ]] || fail "migrate_app requires the declared application database"
  local app="$SITE_WORK/stage/app"
  revision "$app" >/dev/null
  [[ -d "$app/migrations/db/schema" ]] || fail "staged migration scripts are missing"
  python3 "$ROOT/deploy/linux/platform-owner-policy.py" -- dotnet "$app/migrations/Laplace.Migrations.dll" app-up
  python3 "$ROOT/deploy/linux/platform-owner-policy.py" -- dotnet "$app/migrations/Laplace.Migrations.dll" app-check
}

source "$ROOT/deploy/linux/qualification.sh"

# Check the active catalog in a new backend. Equal SQL versions alone do
# not imply that the selected binary generation or database settings match.
verify_substrate_selection() {
  local module g path settings="" count
  module=$(<"$SITE_BUILD/postgres/extension/laplace_module.txt") || return 1
  [[ "$module" =~ ^laplace_[a-f0-9]{20}$ ]] || return 1
  cmp -s "$SITE_BUILD/postgres/$module.so" "$EXT_LIBDIR/$module.so" || return 1
  cmp -s "$SITE_BUILD/postgres/extension/laplace.control" "$EXT_SHARE/extension/laplace.control" || return 1
  for g in "${database_caches[@]}"; do
    path="$LAPLACE_INSTALL_PREFIX/share/laplace/${g#*:}"
    settings+=" AND current_setting('laplace.${g%%:*}',true) = '$path'"
  done
  count=$(sql -c "SELECT count(*) FROM pg_extension e
    JOIN pg_depend d ON d.refclassid='pg_extension'::regclass AND d.refobjid=e.oid AND d.deptype='e'
    JOIN pg_proc p ON d.classid='pg_proc'::regclass AND p.oid=d.objid
    WHERE e.extname='laplace' AND p.prolang=(SELECT oid FROM pg_language WHERE lanname='c')
    HAVING count(*)>0 AND bool_and(p.probin='$module') $settings") || return 1
  [[ "$count" =~ ^[1-9][0-9]*$ ]] || return 1
  local fingerprint
  fingerprint=$(sql -c 'SELECT public.laplace_routes_fingerprint()') || return 1
  [[ "$fingerprint" =~ ^[a-f0-9]{64}$ ]] || return 1
  echo "Verified $count C bindings to $module and five database cache paths. Route fingerprint $fingerprint"
}

substrate_install_matches() {
  [[ -z "${LAPLACE_FORCE_SUBSTRATE_INSTALL:-}" && -n "$PG_MAJOR" ]] || return 1
  [[ -r "$SITE_BUILD/.native-package" && -r "$SITE_BUILD/.engine-package" ]] || return 1
  [[ -s "$SITE_BUILD/.native-runtime.sha256" && -s "$SITE_BUILD/.mcp-package" ]] || return 1
  (cd "$LAPLACE_INSTALL_PREFIX/lib" && sha256sum --strict --quiet --check "$SITE_BUILD/.native-runtime.sha256") || return 1
  cmp -s "$(<"$SITE_BUILD/.mcp-package")/lib/liblpm.so" "$LAPLACE_INSTALL_PREFIX/lib/liblpm.so" || return 1
  local native_pkg engine_pkg recipes_src avail installed
  native_pkg=$(<"$SITE_BUILD/.native-package")
  engine_pkg=$(<"$SITE_BUILD/.engine-package")
  cmp -s "$native_pkg/lib/liblaplace.so" "$LAPLACE_INSTALL_PREFIX/lib/liblaplace.so" || return 1
  cmp -s "$engine_pkg/lib/liblaplace_engine_abi.so" "$LAPLACE_INSTALL_PREFIX/lib/liblaplace_engine_abi.so" || return 1
  cmp -s "$engine_pkg/bin/laplace" "$LAPLACE_INSTALL_PREFIX/bin/laplace" || return 1
  [[ -s "$LAPLACE_INSTALL_PREFIX/lib/grammars/pdfium.so" && -s "$LAPLACE_INSTALL_PREFIX/lib/grammars/pdfium-LICENSES.txt" ]] || return 1
  recipes_src="$engine_pkg/share/laplace/recipes"
  [[ -f "$recipes_src/order" ]] || recipes_src="${LAPLACE_RECIPE_ENGINE_SOURCE:-$LAPLACE_DEPSRC/Laplace-Engine}/recipes"
  cmp -s "$recipes_src/order" "$LAPLACE_INSTALL_PREFIX/share/laplace/recipes/order" || return 1
  local cache
  for cache in "${site_caches[@]}"; do
    cmp -s "$SITE_BUILD/share/laplace/$cache" "$LAPLACE_INSTALL_PREFIX/share/laplace/$cache" || return 1
  done
  diff -qr "$recipes_src" "$LAPLACE_INSTALL_PREFIX/share/laplace/recipes" >/dev/null || return 1
  local firmware_src="$engine_pkg/share/laplace/firmware"
  [[ -d "$firmware_src" ]] || firmware_src="${LAPLACE_RECIPE_ENGINE_SOURCE:-$LAPLACE_DEPSRC/Laplace-Engine}/firmware"
  diff -qr "$firmware_src" "$LAPLACE_INSTALL_PREFIX/share/laplace/firmware" >/dev/null || return 1
  verify_substrate_selection || return 1
  local schema_ref="$LAPLACE_APP_DIR/migrations/db/schema"
  cmp -s "$ROOT/db/schema/10_substrate.sql" "$schema_ref/10_substrate.sql" || return 1
  cmp -s "$ROOT/db/schema/20_substrate_grants.sql" "$schema_ref/20_substrate_grants.sql" || return 1
  avail="$(sql -c "SELECT default_version FROM pg_available_extensions WHERE name = 'laplace'" 2>/dev/null || true)"
  installed="$(sql -c "SELECT extversion FROM pg_extension WHERE extname = 'laplace'" 2>/dev/null || true)"
  [[ -n "$avail" && "$avail" == "$installed" ]] || return 1
  [[ "$(sql -c "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'p' AND ((n.nspname = 'public' AND c.relname = 'entity') OR (n.nspname = 'laplace' AND c.relname = 'entities'))" 2>/dev/null || echo 0)" -ge 1 ]] || return 1
  return 0
}

phases=("$@"); [[ ${#phases[@]} -gt 0 ]] || phases=(externals build install database extensions migrate app publish restart smoke)
if [[ "${phases[*]}" == "install database extensions migrate" ]] && substrate_install_matches; then
  say "substrate installation, extensions, and schema already match built closure; skipping exclusive host lock"
  if [[ -n "${LAPLACE_APP_DB:-}" ]]; then
    host_lock app
    say "migrate application database only (app-up)"
    migrations app-up
    migrations app-check
  fi
  migrations substrate-status
  exit 0
fi
lock_mode=$(site_lock_mode "${phases[@]}")
[[ "$lock_mode" == none ]] || host_lock "$lock_mode"
for p in "${phases[@]}"; do
  case "$p" in
    chess-lab) phase_chess_lab ;;
    externals|build|install|database|reset|migrate|migrate_app|extensions|app|bundle|seal_caches|receive|publish|configure|restart|smoke|checks|readback|status|reconcile|seed|serve|qualification|competitive) "phase_$p" ;;
    *) sed -n '2,20p' "$0" | sed 's/^# \{0,1\}//'; exit 2 ;;
  esac
done
