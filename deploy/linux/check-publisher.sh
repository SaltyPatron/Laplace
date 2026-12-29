#!/usr/bin/env bash
# This check runs as the delivery account, before building or migrating.
set -euo pipefail
parent=/opt/laplace-uci/releases
if [[ ! -L "$parent/current" || ! -x "$parent/current/laplace-uci-connect" ]]; then
  echo "::error::UCI connector installation missing on $(hostname -s). Host setup requires the Laplace-UCI installation for this host."
  exit 1
fi
if [[ ! -w "$parent" || ( -e "$parent/.restart" && ! -w "$parent/.restart" ) ]] ||
    ! systemctl is-active --quiet laplace-mono-uci-restart.path; then
  echo "::error::$(hostname -s) cannot activate UCI releases as $(id -un). Reconcile host permissions with Laplace-Operations/setup.sh site."
  exit 1
fi
echo "UCI publisher $(id -un) ready on $(hostname -s)"
