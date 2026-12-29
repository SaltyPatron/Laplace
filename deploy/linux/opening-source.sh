#!/usr/bin/env bash
# Opening TSVs in the installed recipe estate, separate from the mutable
# archive in LichessOpenings. Fetch only this revision on the build runner.
set -euo pipefail
root=${1:?build directory}
repo=$(awk -F'|' '$2=="lichess-openings" {print $5}' "${2:?source directory}/scripts/dataset-estate-refresh.sources.psv")
[[ "$repo" == https://github.com/lichess-org/chess-openings.git ]]
pin=51a55d956b7ed0b9cd7853893744b1ca39cd2a05
dest="$root/chess-openings/$pin"
if [[ ! -e "$dest" ]]; then
  mkdir -p "$root/chess-openings"
  work=$(mktemp -d "$root/chess-openings/.fetch.XXXXXXXX")
  git -C "$work" init -q
  git -C "$work" fetch -q --no-tags --depth=1 "$repo" "$pin"
  git -C "$work" checkout -q --detach "$pin"
  mv -T "$work" "$dest"
fi
[[ "$(git -C "$dest" rev-parse HEAD)" == "$pin" ]]
for name in a b c d e; do
  [[ "$(git -C "$dest" hash-object --no-filters "$name.tsv")" == "$(git -C "$dest" rev-parse "$pin:$name.tsv")" ]]
done
printf '%s\n' "$dest"
