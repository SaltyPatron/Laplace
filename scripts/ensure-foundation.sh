#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SCRIPTS="$ROOT/scripts"

PGHOST="${PGHOST:-/var/run/postgresql}"
PGUSER="${PGUSER:-laplace_admin}"
DB="${LAPLACE_DBNAME:-${PGDATABASE:-laplace}}"
FORCE=0
CHECK_ONLY=0
REQUIRED_LEXICAL=0
CATEGORY=""

usage() {
  echo "Usage: $0 [--force|--check-only] [--required-lexical] [--category <slug>]" >&2
  echo "  --force       always re-ingest selected sources" >&2
  echo "  --check-only  report incomplete layers without ingest" >&2
  echo "  --required-lexical  admit Unicode, ISO639, CILI and WordNet" >&2
  echo "  --category <slug>   run all non-opt-in sources in one canonical category (or 'foundation')" >&2
  exit 2
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --force) FORCE=1; shift ;;
    --check-only) CHECK_ONLY=1; shift ;;
    --required-lexical) REQUIRED_LEXICAL=1; shift ;;
    --category) [[ $# -ge 2 ]] || usage; CATEGORY="$2"; shift 2 ;;
    -h|--help) usage ;;
    *) echo "unknown argument: $1" >&2; usage ;;
  esac
done

PSQL=(psql -h "$PGHOST" -U "$PGUSER" -v ON_ERROR_STOP=1)

db_exists() {
  "${PSQL[@]}" -d postgres -tAc \
    "SELECT 1 FROM pg_database WHERE datname='${DB}'" 2>/dev/null | grep -q 1
}

# Layer completion is operational state keyed by the source witness and layer. A
# recipe source generation completes under its witness [authority, release]; a legacy
# decomposer under its named source. decomposer-gates.json resolves both.
layer_predicate() {
  python3 "$SCRIPTS/source-layer-complete.py" "$@"
}

layer_ok() {
  local cli="$1" predicate
  db_exists || return 1
  predicate="$(layer_predicate "$cli" | cut -f1)" || return 1
  "${PSQL[@]}" -d "$DB" -tAc "SELECT ${predicate};" \
    | grep -qiE '^(t|true)$'
}

layer_label() {
  layer_predicate "$@" | cut -f2
}

# The foundation batch (or selected category) and its dedup-maximizing order come
# canonically from Laplace-Engine/recipes via scripts/ingest_catalog.py.
LABEL="foundation"
if [[ -n "$CATEGORY" && "$CATEGORY" != "foundation" ]]; then
  LABEL="category:${CATEGORY}"
  mapfile -t FOUNDATION < <(python3 "$SCRIPTS/ingest_catalog.py" --category "$CATEGORY" | tr -d '\r')
else
  mapfile -t FOUNDATION < <(python3 "$SCRIPTS/ingest_catalog.py" --foundation | tr -d '\r')
fi
[[ ${#FOUNDATION[@]} -gt 0 ]] || { echo "no sources declared for ${LABEL}" >&2; exit 2; }

if [[ "$REQUIRED_LEXICAL" -eq 1 ]]; then
  required=()
  for cli in "${FOUNDATION[@]}"; do
    case "$cli" in unicode|iso-639|iso639|cili|princeton-wordnet|wordnet) required+=("$cli") ;; esac
  done
  FOUNDATION=("${required[@]}")
  export LAPLACE_INGEST_FORCE=0 LAPLACE_INGEST_MAX_UNITS=0
  unset LAPLACE_INGEST_LANGS
fi

export LAPLACE_DBNAME="$DB"
export LAPLACE_DB="Host=${PGHOST};Username=${PGUSER};Database=${DB}"

needs_work=0
if [[ "$FORCE" -eq 1 || ( "$REQUIRED_LEXICAL" -eq 1 && "$CHECK_ONLY" -eq 0 ) ]]; then
  needs_work=1
else
  for cli in "${FOUNDATION[@]}"; do
    if ! layer_ok "$cli"; then
      needs_work=1
      break
    fi
  done
fi

if [[ "$needs_work" -eq 0 ]]; then
  echo "${LABEL} layers OK on $DB"
  exit 0
fi

if [[ "$CHECK_ONLY" -eq 1 ]]; then
  echo "${LABEL} incomplete on $DB" >&2
  for cli in "${FOUNDATION[@]}"; do
    layer_ok "$cli" \
      || echo "  missing: ${cli} ($(layer_label "$cli"))" >&2
  done
  exit 1
fi

if [[ -n "${GITHUB_ACTIONS:-}${CI:-}" && -z "${LAPLACE_INGEST_CONSOLE:-}" ]]; then
  export LAPLACE_INGEST_CONSOLE=ci
fi

CHAIN=()
for cli in "${FOUNDATION[@]}"; do
  if [[ "$FORCE" -eq 1 || "$REQUIRED_LEXICAL" -eq 1 ]] || ! layer_ok "$cli"; then
    CHAIN+=("$cli")
  else
    echo "skip $cli (layer complete)"
  fi
done

if [[ ${#CHAIN[@]} -gt 0 ]]; then
  echo "ingest ${LABEL} chain (${#CHAIN[@]} source(s)): ${CHAIN[*]}"
  "$SCRIPTS/ingest-source.sh" chain "${CHAIN[@]}"
fi

echo "foundation journal (latest per source)"
if [[ "$(psql -h "$PGHOST" -U "$PGUSER" -d "$DB" -v ON_ERROR_STOP=1 -tAc "SELECT to_regclass('laplace.ingest_run_journal') IS NOT NULL;")" == t ]]; then
  psql -h "$PGHOST" -U "$PGUSER" -d "$DB" -v ON_ERROR_STOP=1 -c \
    "SELECT DISTINCT ON (source_name) source_name, status, files_done, files_total,
            entities, attestations, ended_at
     FROM laplace.ingest_run_journal
     ORDER BY source_name, started_at DESC;"
else
  psql -h "$PGHOST" -U "$PGUSER" -d "$DB" -v ON_ERROR_STOP=1 -c \
    "SELECT name, readings, parts FROM public.laplace_witnesses_named() ORDER BY readings DESC NULLS LAST LIMIT 25;"
fi

remaining=0
for cli in "${FOUNDATION[@]}"; do
  if ! layer_ok "$cli"; then
    if [[ "$remaining" -eq 0 ]]; then
      echo "${LABEL} incomplete after ingest on $DB" >&2
    fi
    echo "  missing: ${cli} ($(layer_label "$cli"))" >&2
    remaining=1
  fi
done
[[ "$remaining" -eq 0 ]] || exit 1

echo "${LABEL} complete: $DB"
