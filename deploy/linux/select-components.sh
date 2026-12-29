#!/usr/bin/env bash
# Explicit requests start from a component set. An automatic component
# delivery already carries the Operations commit that completed these checks.
set -euo pipefail
repository="${GITHUB_REPOSITORY_OWNER:?}/Laplace-Operations"
if [[ "${GITHUB_REF:?}" == refs/heads/main ]]; then
  latest=$(gh api "repos/${GITHUB_REPOSITORY:?}/commits/main" --jq .sha)
  [[ "$latest" == "${GITHUB_SHA:?}" ]] || { echo "::error::Superseded application before component deployment"; exit 1; }
fi
revision=${OPERATIONS_REVISION:-}
if [[ -z "$revision" ]]; then
  watcher=".ci-dependencies/Laplace-Operations/audit/watch-run.mjs"
  [[ -r "$watcher" ]] && command -v node >/dev/null || { echo "::error::Missing Operations run watcher or Node.js"; exit 1; }
  output=$(gh workflow run laplace.yml --repo "$repository" --ref main \
    -f advance=true -f components_only=true -f drop=false -f reseed=false -f rebuild_runtime=false)
  echo "$output"
  [[ "$output" =~ /actions/runs/([0-9]+) ]] || { echo "::error::No component run ID returned"; exit 1; }
  run=${BASH_REMATCH[1]}
  echo "Component verification [run $run](https://github.com/$repository/actions/runs/$run)" >> "$GITHUB_STEP_SUMMARY"
  node "$watcher" "$repository" "$run"
  [[ "$(gh api "repos/$repository/actions/runs/$run/jobs" --jq '.jobs[] | select(.name=="lock") | .conclusion')" == success ]] ||
    { echo "::error::Component selection did not complete verification and lock publication"; exit 1; }
  revision=$(gh api "repos/$repository/commits/main" --jq .sha)
  lock=$(gh api -H 'Accept: application/vnd.github.raw' "repos/$repository/contents/components.lock.tsv?ref=$revision")
  while IFS=$'\t' read -r key repo commit; do
    [[ "$key" == \#* || -z "$key" ]] && continue
    [[ "$commit" =~ ^[0-9a-f]{40}$ && "$repo" =~ ^[A-Za-z0-9_-]+$ ]]
    main=$(gh api "repos/$GITHUB_REPOSITORY_OWNER/$repo/commits/main" --jq .sha)
    [[ "$main" == "$commit" ]] || { echo "::error::$repo advanced during verification ($commit -> $main)"; exit 1; }
  done <<< "$lock"
fi
[[ "$revision" =~ ^[0-9a-f]{40}$ ]]
echo "operations=$revision" >> "$GITHUB_OUTPUT"
