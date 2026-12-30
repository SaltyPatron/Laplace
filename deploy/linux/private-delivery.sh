#!/usr/bin/env bash
# Only immutable source revisions and digests cross the CI control plane.
set -euo pipefail
umask 077
id=${BUNDLE_ID:?}
digest=${LAPLACE_BUNDLE_SHA256:?}
[[ ${GITHUB_RUN_ID:?} =~ ^[0-9]+$ && "$id" =~ ^laplace-site-${GITHUB_RUN_ID}-[0-9]+$ && "$digest" =~ ^[0-9a-f]{64}$ ]]
cloud=10.142.0.2
prod=10.142.0.3
name=laplace-site.tar.gz
share=/var/cache/laplace-delivery
verify() {
    [[ -s "$1" && -f "$1" && ! -L "$1" ]]
    printf '%s  %s\n' "$digest" "$1" | sha256sum --check --status -
}
require_vm() {
    [[ "$(hostname -s)" == "$1" ]]
    local endpoint=http://metadata.google.internal/computeMetadata/v1/instance
    local -a get=(curl -q --noproxy '*' --fail --silent --show-error --max-time 5 -H 'Metadata-Flavor: Google')
    [[ "$("${get[@]}" "$endpoint/zone")" == */zones/us-east1-b ]]
    [[ "$("${get[@]}" "$endpoint/network-interfaces/0/ip")" == "$2" ]]
}
case "${1:?publish, fetch or retire}" in
    publish)
        require_vm hart-cloud "$cloud"
        verify "${ARCHIVE:?}"
        [[ -d "$share" && ! -L "$share" && ! -e "$share/$id" ]]
        tmp=$(mktemp -d "$share/.publishing.XXXXXXXX")
        trap 'rm -rf -- "$tmp"' EXIT
        mkdir -p "$tmp/$id/$digest"
        cp --reflink=auto -- "$ARCHIVE" "$tmp/$id/$digest/$name"
        verify "$tmp/$id/$digest/$name"
        chmod 0640 "$tmp/$id/$digest/$name"
        chmod 2750 "$tmp/$id" "$tmp/$id/$digest"
        mv -T -- "$tmp/$id" "$share/$id"
        ;;
    fetch)
        require_vm hart-prod "$prod"
        [[ "${LAPLACE_DELIVERY_ENVIRONMENT:?}" == production && -d "${BUNDLE_DIR:?}" ]]
        tmp=$(mktemp "$BUNDLE_DIR/.delivery.XXXXXXXX")
        trap 'rm -f -- "$tmp"' EXIT
        # Pin both ends of the VPC route. Refuse redirects, proxies and partial bytes.
        status=$(curl -q --noproxy '*' --interface "$prod" --silent --show-error --fail \
            --retry 3 --connect-timeout 10 --max-time 1200 -H 'Host: laplace-delivery.internal' \
            --output "$tmp" --write-out '%{http_code}' "http://$cloud:8080/$id/$digest/$name")
        [[ "$status" == 200 ]]
        verify "$tmp"
        mv -T -- "$tmp" "$BUNDLE_DIR/$name"
        ;;
    retire)
        require_vm hart-cloud "$cloud"
        [[ -d "$share" && ! -L "$share" && ! -L "$share/$id" && ! -L "$share/$id/$digest" ]]
        if [[ -e "$share/$id" ]]; then
            rm -f -- "$share/$id/$digest/$name"
            rmdir "$share/$id/$digest" "$share/$id"
        fi
        ;;
    *) exit 2 ;;
esac
