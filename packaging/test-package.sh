#!/usr/bin/env bash
# Installs, upgrades, removes and purges the package. Run as root on a throwaway machine with systemd.
set -euo pipefail

if [[ ${CI:-} != true ]]; then
  echo "This purges walliserver with all its devices and boards. It only runs with CI=true." >&2
  exit 2
fi
if [[ $# -ne 2 ]]; then
  echo "Usage: $0 <old.deb> <new.deb>" >&2
  exit 2
fi
old=$(realpath "$1") new=$(realpath "$2")
env=/etc/walliserver/walliserver.env
data=/var/lib/walliserver
export DEBIAN_FRONTEND=noninteractive

step() { echo "== $*"; }
fail() { echo "FAILED: $*" >&2; journalctl -u walliserver -n 30 --no-pager >&2 || true; exit 1; }
status() { curl -s -o /dev/null -w '%{http_code}' "$@" || true; }
wait_for() { # <base url>
  for _ in $(seq 60); do
    [[ $(status "$1/setup/") == 200 ]] && return
    sleep 0.5
  done
  fail "$1 doesn't answer"
}
set_line() { sed -i "s|^$1=.*|$1=$2|" "$env"; }

step "Install"
apt-get install -y "$old" > /tmp/install.log 2>&1 || { cat /tmp/install.log; fail "installation"; }
base=http://127.0.0.1:5080
wait_for $base
systemctl is-active --quiet walliserver || fail "not active"
systemctl is-enabled --quiet walliserver || fail "not enabled"
[[ $(systemctl show -p User --value walliserver) == walliserver ]] || fail "wrong user"
[[ $(ps -o user= -p "$(systemctl show -p MainPID --value walliserver)") == walli* ]] || fail "runs as another user"
[[ $(ss -ltnH 'sport = :5080' | awk '{print $4}') == 127.0.0.1:5080 ]] || fail "listens on more than 127.0.0.1"
[[ $(curl -fs $base/firmware/manifest.json) == *'"version"'* ]] || fail "no firmware"
[[ $(curl -fs $base/api/server-info) == *'"localOnly":true'* ]] || fail "localOnly"

step "Admin password"
password=$(sed -n 's/^WallIServer__AdminApiKey=//p' "$env")
[[ $password =~ ^[0-9a-f]{48}$ ]] || fail "no generated password"
[[ $(stat -c '%a %U:%G' "$env") == "640 root:walliserver" ]] || fail "settings file mode"
grep -q "$password" /tmp/install.log && fail "the installer shows the password"
grep -q WALLISERVER_ADDRESS /tmp/install.log || fail "no closing message"
[[ $(status -H 'X-Api-Key: dev-admin-key-change-me' $base/api/devices) == 401 ]] || fail "accepts the public key"
[[ $(status -H "X-Api-Key: $password" $base/api/devices) == 200 ]] || fail "refuses its own password"

step "A new device shows the default board"
curl -fs -o /dev/null -H "X-Api-Key: $password" -H 'Content-Type: application/json' -d '{"id":"hall","timeZone":"Europe/Berlin"}' $base/api/devices \
  || fail "can't add a device"
[[ $(curl -fs -H "X-Api-Key: $password" $base/api/devices/hall/board.png | head -c 4 | tail -c 3) == PNG ]] || fail "no board picture"

step "Address, port and password from the settings file"
# shellcheck disable=SC2016 # meant literally
special='a b$c#d"e'
set_line WALLISERVER_ADDRESS 0.0.0.0
set_line WALLISERVER_PORT 80
set_line WallIServer__AdminApiKey "'$special'"
systemctl restart walliserver
wait_for "http://$(hostname -I | cut -d ' ' -f 1)"
[[ $(status -H "X-Api-Key: $special" http://127.0.0.1/api/devices) == 200 ]] || fail "special characters in the password"

step "A deleted line means the default"
sed -i '/^WALLISERVER_PORT=/d' "$env"
systemctl restart walliserver
wait_for $base

step "A wrong address or port stops the service, instead of opening it to all networks"
expect_failed() {
  systemctl reset-failed walliserver
  systemctl restart walliserver || true
  sleep 7 # longer than RestartSec
  systemctl is-failed --quiet walliserver || fail "keeps restarting"
  [[ $(systemctl show -p ExecMainStatus --value walliserver) == 78 ]] || fail "wrong exit code"
  [[ $(journalctl -u walliserver --no-pager) == *"Can't listen on 'http://$1'"* ]] || fail "no reason in the log"
}
set_line WALLISERVER_ADDRESS 127.0.0.l
expect_failed 127.0.0.l:5080
set_line WALLISERVER_ADDRESS 127.0.0.1
echo WALLISERVER_PORT=abc >> "$env"
expect_failed 127.0.0.1:abc
set_line WALLISERVER_PORT 5080
sed -i 's/^WallIServer__AdminApiKey=/#&/' "$env"
systemctl reset-failed walliserver
systemctl restart walliserver || true
sleep 7
[[ $(systemctl show -p ExecMainStatus --value walliserver) == 78 ]] || fail "starts without a password"
sed -i 's/^#\(WallIServer__AdminApiKey=\)/\1/' "$env"

step "An address that appears late, as after a power cut"
set_line WALLISERVER_ADDRESS 10.99.99.99
systemctl restart walliserver || true
for _ in $(seq 60); do
  [[ $(systemctl show -p NRestarts --value walliserver) -ge 6 ]] && break
  sleep 1
done
ip address add 10.99.99.99/32 dev lo
wait_for http://10.99.99.99:5080
[[ $(curl -fs http://10.99.99.99:5080/api/server-info) == *'"addresses":["10.99.99.99"]'* ]] || fail "suggests another address"
ip address del 10.99.99.99/32 dev lo
set_line WALLISERVER_ADDRESS 127.0.0.1
systemctl restart walliserver
wait_for $base

step "Upgrade"
before=$(sha256sum "$env")
apt-get install -y "$new" > /tmp/upgrade.log 2>&1 || { cat /tmp/upgrade.log; fail "upgrade"; }
wait_for $base
[[ $(dpkg-query -W -f '${Version}' walliserver) == "$(dpkg-deb -f "$new" Version)" ]] || fail "old version still installed"
[[ $(sha256sum "$env") == "$before" ]] || fail "the upgrade changed the settings"
[[ $(curl -fs -H "X-Api-Key: $special" $base/api/devices) == *'"hall"'* ]] || fail "the upgrade lost the device"

step "Remove keeps settings and data, and installing again brings them back"
apt-get remove -y walliserver > /dev/null 2>&1
[[ $(status $base/setup/) == 000 ]] || fail "still running after removal"
[[ -f $env && -f $data/devices/hall/device.json ]] || fail "removal deleted settings or data"
apt-get install -y "$new" > /dev/null 2>&1
wait_for $base
systemctl is-enabled --quiet walliserver || fail "not enabled after installing again"
[[ $(curl -fs -H "X-Api-Key: $special" $base/api/devices) == *'"hall"'* ]] || fail "installing again lost the device"

step "Purge deletes everything"
apt-get purge -y walliserver > /dev/null 2>&1
[[ ! -e /etc/walliserver && ! -e $data ]] || fail "purge left files"
! getent passwd walliserver > /dev/null || fail "purge left the user"

echo "All package checks passed"
