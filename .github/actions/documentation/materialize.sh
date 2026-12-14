#!/usr/bin/env bash
set -euo pipefail
# Read only the pinned commit. Never use files, refs, hooks or config from a shared checkout.
objects="${LAPLACE_DEPSRC:-/repos/src}/Laplace-Wiki/.git/objects"
[[ ${RUNNER_OS:-} == Linux && -d $objects ]] || exit 0
[[ $REVISION =~ ^[0-9a-f]{40}$ ]] || exit 1
job=$(mktemp -d "$RUNNER_TEMP/wiki.XXXXXXXX")
git init -q --bare "$job/git"
export GIT_DIR="$job/git" GIT_ALTERNATE_OBJECT_DIRECTORIES="$objects"
export GIT_NO_LAZY_FETCH=1 GIT_NO_REPLACE_OBJECTS=1
mapfile -t paths < <(sed -e '/^$/d' -e 's|^/||' <<< "$DOCUMENTS")
if ! git archive --format=tar "$REVISION" -- "${paths[@]}" > "$job/docs.tar"; then
  echo "Pinned Wiki objects unavailable locally. Using sparse checkout."
  exit 0
fi
tar --no-same-owner -xf "$job/docs.tar" -C "$job"
for path in "${paths[@]}"; do
  [[ -e "$job/$path" ]] || exit 1
done
[[ -z $(find "$job/Repositories" -type l -print -quit) ]] || exit 1
echo "LAPLACE_DOCUMENTATION_ROOT=$job/Repositories/Laplace" >> "$GITHUB_ENV"
echo 'ready=true' >> "$GITHUB_OUTPUT"
echo "Extracted packaging inputs at $REVISION from local Git objects."
