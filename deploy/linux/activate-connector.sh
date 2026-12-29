#!/usr/bin/env bash
# Both sites activate the connector carried by the installed, verified package.
set -euo pipefail
site=${1:?missing installation}
shift
[[ "$#" == 0 || ( "$#" == 1 && "$1" == --prepare-only ) ]]
[[ "$site" == hart-server || "$site" == hart-prod ]]
[[ "$(hostname -s)" == "$site" ]]
cd "${LAPLACE_APP_DIR:-${LAPLACE_INSTALL_PREFIX:-/opt/laplace}/app}"
[[ "$(<.laplace-source-revision)" == "${GITHUB_SHA:?}" ]]
[[ "$(<.laplace-operations-revision)" == "${OPERATIONS:?}" ]]
sha256sum --quiet --check .laplace-runtime.sha256
revision=$(awk -F'\t' '$1=="uci"{print $3}' .laplace-components.tsv)
[[ "$revision" =~ ^[a-f0-9]{40}$ && "$revision" == "$(<uci-connector/revision.txt)" ]]
c="$PWD/uci-connector"
[[ -x "$c/laplace-uci-connect" ]]
python3 "$c/setup.py" --publish "$c/installations/$site.json" --source "$c" --revision "$revision" "$@"
