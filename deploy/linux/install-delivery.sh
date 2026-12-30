#!/usr/bin/env bash
# Run from site-host.sh on the cloud builder. No additional listener or login.
set -euo pipefail
[[ "$(hostname -s)" == hart-cloud ]] || exit 0
config=$(dirname "$0")/nginx-laplace-delivery.conf
target=/etc/nginx/sites-enabled/zz-laplace-delivery
[[ ! -L "$target" ]]
install -d -m 2750 -o laplace-runner -g www-data /var/cache/laplace-delivery
# Clean abandoned deliveries even if the Actions job was cancelled.
printf '%s\n' 'd /var/cache/laplace-delivery 2750 laplace-runner www-data 1d' > /etc/tmpfiles.d/laplace-delivery.conf
install -m 0644 "$config" "$target"
nginx -t -q
