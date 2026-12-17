#!/usr/bin/env bash
# Exercise host-local identity helper repair/rollback with fixture files and a simulated service manager.
set -euo pipefail
ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
# shellcheck source=../deploy/linux/repair-credentials.sh
source "$ROOT/deploy/linux/repair-credentials.sh"
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT

stat() { if [[ $1 == -c && $2 == '%u:%a' ]]; then echo 0:700; else command stat "$@"; fi; }
python3() {
  printf 'python3 %s\n' "$*" >> "$case_root/commands"
  [[ $scenario != verify_failure ]]
}
systemctl() {
  printf 'systemctl %s\n' "$*" >> "$case_root/commands"
  case "$1" in
    show)
      case "$4" in
        LoadState) echo loaded ;;
        Result) echo success ;;
        *) return 1 ;;
      esac ;;
    start)
      [[ $scenario != dependent_failure ]] ;;
    *) return 1 ;;
  esac
}

for scenario in fresh verify_failure dependent_failure symlink; do
  case_root=$fixture/$scenario
  export LAPLACE_IDENTITY_DIRECTORY=$case_root/identity
  mkdir -p "$LAPLACE_IDENTITY_DIRECTORY"
  : > "$case_root/commands"
  printf 'old helper\n' > "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py"
  cp "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py" "$case_root/old"
  printf 'new helper\n' > "$case_root/new"
  jq -n --arg host "$(hostname -s)" '{host:($host|ascii_downcase)}' > "$LAPLACE_IDENTITY_DIRECTORY/config.json"
  printf 'LAPLACE_AUTH_GOOGLE_CLIENT_ID="g"\n' > "$LAPLACE_IDENTITY_DIRECTORY/identity.env"
  command sha256sum "$LAPLACE_IDENTITY_DIRECTORY/config.json" "$LAPLACE_IDENTITY_DIRECTORY/identity.env" > "$case_root/before.sha256"
  if [[ $scenario == symlink ]]; then
    rm "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py"
    ln -s "$case_root/old" "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py"
  fi
  export case_root scenario
  export -f repair_credentials stat python3 systemctl
  if bash -c 'repair_credentials "$1"' bash "$case_root/new" > "$case_root/output" 2>&1; then result=0; else result=$?; fi
  command sha256sum --check --status "$case_root/before.sha256"
  case "$scenario" in
    fresh)
      [[ $result == 0 ]]
      cmp "$case_root/new" "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py"
      grep -Fq 'laplace-database-refresh.service: passed' "$case_root/output" ;;
    dependent_failure)
      [[ $result != 0 ]]
      cmp "$case_root/new" "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py"
      grep -Fq 'identity repair retained' "$case_root/output" ;;
    verify_failure)
      [[ $result != 0 ]]
      cmp "$case_root/old" "$LAPLACE_IDENTITY_DIRECTORY/identity-runtime.py"
      grep -Fq 'restoring the preceding helper' "$case_root/output" ;;
    symlink)
      [[ $result != 0 && ! -s $case_root/commands ]]
      [[ $(cat "$case_root/old") == 'old helper' ]] ;;
  esac
  echo "$scenario: passed"
done
