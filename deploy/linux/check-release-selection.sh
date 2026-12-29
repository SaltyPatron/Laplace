#!/usr/bin/env bash
# Run immediately before changing either host. A queued job can still be
# internally consistent after a newer verified lock has superseded it.
set -euo pipefail
ops=.ci-dependencies/Laplace-Operations
[[ "$(git rev-parse HEAD)" == "${GITHUB_SHA:?}" ]]
[[ "$(git -C "$ops" rev-parse HEAD)" == "${LAPLACE_OPERATIONS_REVISION:?}" ]]
lock=$(git -C "$ops" rev-parse HEAD:components.lock.tsv)
[[ "$(git hash-object "$ops/components.lock.tsv")" == "$lock" ]]
published=$(gh api "repos/${GITHUB_REPOSITORY_OWNER:?}/Laplace-Operations/contents/components.lock.tsv?ref=main" --jq .sha)
if [[ "$lock" != "$published" ]]; then
  echo "::error::Superseded component lock $lock, current verified lock $published"
  exit 1
fi
if [[ "$GITHUB_REF" == refs/heads/main ]]; then
  latest=$(gh api "repos/${GITHUB_REPOSITORY:?}/commits/main" --jq .sha)
  if [[ "$latest" != "$GITHUB_SHA" ]]; then
    echo "::error::Superseded application $GITHUB_SHA, current main $latest"
    exit 1
  fi
fi
printf 'Application %s, Operations %s, verified lock blob %s\n' "$GITHUB_SHA" "$LAPLACE_OPERATIONS_REVISION" "$lock"
