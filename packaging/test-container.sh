#!/usr/bin/env bash
# Checks on one distribution that the package installs and the server draws a board, without systemd:
#   docker run --rm -v "$PWD:/repo:ro" debian:12 /repo/packaging/test-container.sh /repo/dist/<file>.deb
set -euo pipefail

export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq curl "$(realpath "$1")" > /tmp/install.log 2>&1 || { cat /tmp/install.log; exit 1; }

env=/etc/walliserver/walliserver.env
password=$(sed -n 's/^WallIServer__AdminApiKey=//p' "$env")
cd /usr/lib/walliserver
su -s /bin/bash walliserver -c "WallIServer__AdminApiKey=$password WallIServer__DataDirectory=/var/lib/walliserver \
  ./WallIServer --Kestrel:Endpoints:Http:Url=http://127.0.0.1:5080" > /tmp/server.log 2>&1 &

base=http://127.0.0.1:5080
for _ in $(seq 60); do
  curl -fs -o /dev/null $base/setup/ && break
  sleep 0.5
done
curl -fs -o /dev/null $base/setup/ || { cat /tmp/server.log; exit 1; }
curl -fs -o /dev/null -H "X-Api-Key: $password" -H 'Content-Type: application/json' -d '{"id":"hall","timeZone":"Europe/Berlin"}' $base/api/devices
[[ $(curl -fs -H "X-Api-Key: $password" $base/api/devices/hall/board.png | head -c 4 | tail -c 3) == PNG ]]
# Weather, calendars: .NET must find OpenSSL and the certificates.
code=$(curl -s -o /dev/null -w '%{http_code}' -H "X-Api-Key: $password" "$base/api/places?query=Berlin")
# shellcheck source=/dev/null
. /etc/os-release
echo "$PRETTY_NAME: installs, runs and draws a board (place search: $code)"
