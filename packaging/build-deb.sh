#!/usr/bin/env bash
# Builds dist/walliserver_<version>_<arch>.deb. Needs the .NET SDK and dpkg-deb.
# The firmware folder comes from stage-firmware.sh.
set -euo pipefail

if [[ $# -ne 3 || ! $1 =~ ^(amd64|arm64)$ ]]; then
  echo "Usage: $0 <amd64|arm64> <version> <firmware folder>" >&2
  exit 2
fi
arch=$1 version=$2 firmware=$3
[[ $arch == amd64 ]] && rid=linux-x64 || rid=linux-arm64
here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
repo=$(dirname "$here")

for file in manifest.json walli-nodemcuv2.bin; do
  [[ -f $firmware/$file ]] || { echo "No $file in $firmware: run packaging/stage-firmware.sh first" >&2; exit 1; }
done

root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
app=$root/usr/lib/walliserver

# From WallIServer/, where global.json picks the SDK version. MSBuild would take a VERSION in the environment,
# as in CI, for the version of the project, and fail on one like 0.0.0~ci1 without saying why.
(cd "$repo/WallIServer" && env -u VERSION dotnet publish src/WallIServer -c Release -r "$rid" --self-contained -o "$app" \
  --artifacts-path "$repo/dist/obj-$arch" -p:DebugType=none)
rm -rf "$app/appsettings.Development.json" "$app/wwwroot/firmware"
if [[ -e $app/data ]]; then
  echo "The publish output contains local data" >&2
  exit 1
fi
mkdir -p "$app/wwwroot/firmware"
cp "$firmware/manifest.json" "$firmware/walli-nodemcuv2.bin" "$app/wwwroot/firmware/"

mkdir -p "$root/DEBIAN" "$root/usr/lib/systemd/system" "$root/usr/share/walliserver" "$root/usr/share/doc/walliserver"
cp "$here/debian/walliserver.service" "$root/usr/lib/systemd/system/"
cp "$here/debian/walliserver.env" "$root/usr/share/walliserver/"
cp "$repo/LICENSE" "$root/usr/share/doc/walliserver/copyright"
cp "$here"/debian/{postinst,prerm,postrm} "$root/DEBIAN/"

find "$root" -type d -exec chmod 0755 {} +
find "$root" -type f -exec chmod 0644 {} +
chmod 0755 "$root"/DEBIAN/{postinst,prerm,postrm} "$app/WallIServer"

size=$(du -sk "$root/usr" | cut -f 1)
sed -e "s/@VERSION@/$version/" -e "s/@ARCH@/$arch/" -e "s/@INSTALLED_SIZE@/$size/" "$here/debian/control.in" > "$root/DEBIAN/control"

mkdir -p "$repo/dist"
dpkg-deb --root-owner-group --build "$root" "$repo/dist/walliserver_${version}_${arch}.deb"
