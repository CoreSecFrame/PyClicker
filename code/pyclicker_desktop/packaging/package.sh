#!/usr/bin/env bash
set -euo pipefail

rid=${1:?Specify a Linux or macOS .NET runtime identifier}
artifacts=${2:?Specify an output directory}
version=${3:-}
project_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
case "$rid" in
  linux-x64|linux-arm64|osx-x64|osx-arm64) ;;
  *) printf 'Unsupported runtime identifier: %s\n' "$rid" >&2; exit 1 ;;
esac
mkdir -p "$artifacts"
artifacts=$(cd -- "$artifacts" && pwd)
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
publish=(dotnet publish "$project_dir/PyClicker.Desktop.csproj" -c Release -r "$rid"
  --self-contained true -o "$work/PyClicker")
if [[ -n "$version" ]]; then publish+=("-p:Version=$version"); fi
if [[ "$rid" == osx-* ]]; then
  # Put managed assemblies inside the executable so codesign sees only native code in Contents/MacOS.
  publish+=("-p:PublishSingleFile=true" "-p:CopyOutputSymbolsToPublishDirectory=false")
fi
"${publish[@]}"
if [[ "$rid" == linux-* ]]; then
  tar -czf "$artifacts/PyClicker-$rid.tar.gz" -C "$work" PyClicker
  exit
fi

bundle="$work/PyClicker.app"
mkdir -p "$bundle/Contents/Resources"
mv "$work/PyClicker" "$bundle/Contents/MacOS"
if [[ -z "$version" ]]; then
  version=$(dotnet msbuild "$project_dir/PyClicker.Desktop.csproj" -nologo -getProperty:Version)
fi
bundle_version=${version%%[-+]*}
cp "$project_dir/packaging/Info.plist" "$bundle/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $bundle_version" "$bundle/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $bundle_version" "$bundle/Contents/Info.plist"
plutil -lint "$bundle/Contents/Info.plist"

iconset="$work/PyClicker.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" "$project_dir/../python_ver/icon.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
  retina=$((size * 2))
  sips -z "$retina" "$retina" "$project_dir/../python_ver/icon.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$bundle/Contents/Resources/PyClicker.icns"

while IFS= read -r -d '' library; do
  codesign --force --sign - "$library"
done < <(find "$bundle/Contents/MacOS" -type f -name '*.dylib' -print0)
codesign --force --sign - "$bundle"
codesign --verify --deep --strict "$bundle"
arch=${rid#osx-}
if [[ "$arch" == x64 ]]; then arch=x86_64; fi
lipo "$bundle/Contents/MacOS/PyClicker" -verify_arch "$arch"
if [[ "$(uname -m)" == "$arch" ]]; then "$bundle/Contents/MacOS/PyClicker" --version; fi
ditto -c -k --keepParent "$bundle" "$artifacts/PyClicker-macos-${rid#osx-}.zip"
