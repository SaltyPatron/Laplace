#!/usr/bin/env bash
# Verify host-local identity configuration and run the installed database credential verification job.
# Invoked by site-host.sh --repair-credentials.
set -euo pipefail

repair_credentials() (
  set -euo pipefail
  local directory=${LAPLACE_IDENTITY_DIRECTORY:-/etc/laplace-mono/identity}
  local source=$1 backup staged='' changed=false host failed=false
  for command in jq stat install mktemp cp mv systemctl date sha256sum python3; do
    command -v "$command" >/dev/null || { echo "Missing prerequisite: $command" >&2; exit 1; }
  done
  [[ $directory == /* && $directory != *'/../'* && ! -L $directory && -d $directory ]] || {
    echo 'Existing real identity directory required.' >&2; exit 1;
  }
  [[ $(stat -c '%u:%a' "$directory") == 0:700 ]] || {
    echo 'Identity directory must remain root-owned mode 0700.' >&2; exit 1;
  }
  for file in config.json identity.env identity-runtime.py; do
    [[ -f $directory/$file && ! -L $directory/$file ]] || {
      echo "Missing or symlinked installed identity file: $file" >&2; exit 1;
    }
  done
  [[ -f $source && ! -L $source ]] || { echo 'Owner identity helper missing.' >&2; exit 1; }
  host=$(hostname -s)
  jq -e --arg host "${host,,}" '.host == $host' "$directory/config.json" >/dev/null || {
    echo 'Identity configuration belongs to another host.' >&2; exit 1;
  }
  backup=$(mktemp -d "$directory/repair-XXXXXXXX")
  cp -p "$directory/identity-runtime.py" "$backup/identity-runtime.py"
  sha256sum "$directory/config.json" "$directory/identity.env" > "$backup/identity.sha256"
  finish() {
    local result=$?
    trap - EXIT
    if [[ -n $staged ]]; then rm -f -- "$staged"; fi
    if (( result != 0 )) && "$changed"; then
      echo 'Identity verification failed; restoring the preceding helper.' >&2
      install -m 0700 "$backup/identity-runtime.py" "$directory/identity-runtime.py"
    fi
    echo "Repair evidence and preceding helper: $backup"
    exit "$result"
  }
  trap finish EXIT
  changed=true
  staged=$(mktemp "$directory/.identity-runtime-XXXXXXXX")
  install -m 0700 "$source" "$staged"
  mv -f -- "$staged" "$directory/identity-runtime.py"
  staged=''
  python3 "$directory/identity-runtime.py" verify --directory "$directory"
  sha256sum --check --status "$backup/identity.sha256" || {
    echo 'Identity files changed unexpectedly during repair; verification failed.' >&2; exit 1;
  }
  sha256sum "$directory/identity-runtime.py" > "$backup/installed-helper.sha256"
  date -u '+identity verified %Y-%m-%dT%H:%M:%SZ' > "$backup/result"
  changed=false
  echo 'Host-local identity helper installed and verified.'
  if [[ $(systemctl show laplace-database-refresh.service -p LoadState --value) == loaded ]]; then
    if systemctl start laplace-database-refresh.service && [[ $(systemctl show laplace-database-refresh.service -p Result --value) == success ]]; then
      echo "laplace-database-refresh.service: passed" | tee -a "$backup/result"
    else
      echo "laplace-database-refresh.service: failed; identity repair retained" | tee -a "$backup/result" >&2
      failed=true
    fi
  fi
  ! "$failed"
)

if [[ ${BASH_SOURCE[0]} == "$0" ]]; then
  [[ $(id -u) == 0 ]] || { echo 'Run through sudo bash deploy/linux/site-host.sh --repair-credentials' >&2; exit 1; }
  repair_credentials "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/identity-runtime.py"
fi
