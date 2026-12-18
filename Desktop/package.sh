#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
case "$(uname -m)" in
  x86_64) arch=x64 ;;
  arm64|aarch64) arch=arm64 ;;
  *) exit 2 ;;
esac
stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
case "$(uname -s)" in
  Linux) rid=linux-$arch; node=$rid; app="$stage/LaunchFlow" ;;
  Darwin) rid=osx-$arch; node=darwin-$arch; app="$stage/LaunchFlow.app/Contents/MacOS" ;;
  *) echo "Use BUILD-INSTALLER for Windows"; exit 2 ;;
esac
version=$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' Desktop/LaunchFlow.csproj)
mkdir -p dist
out="$PWD/dist/LaunchFlow-v$version-$rid"
dotnet publish Desktop -c Release -r "$rid" --self-contained true -p:TreatWarningsAsErrors=true -o "$app"
if [[ "$rid" == linux-* ]]; then
  cc -Wall -Wextra -O2 Desktop/native/place.c -o "$app/LaunchFlowNative" -lX11
else
  swiftc -O Desktop/native/desktop.swift -o "$app/LaunchFlowNative"
fi
export PLAYWRIGHT_BROWSERS_PATH="$app/browsers"
driver="$app/.playwright/node/$node/node"
chmod +x "$app/LaunchFlow" "$driver"
"$driver" "$app/.playwright/package/cli.js" install --no-shell chromium firefox
rm -rf "$app/browsers/.links"
dotnet run --project tests/desktop -c Release -p:TreatWarningsAsErrors=true
if [[ "$rid" == linux-* ]]; then
  tar czf "$out.tar.gz" -C "$stage" LaunchFlow
  (cd dist && sha256sum "$(basename "$out").tar.gz" > "$(basename "$out").sha256")
else
  cat > "$app/../Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
<key>CFBundleName</key><string>LaunchFlow</string>
<key>CFBundleIdentifier</key><string>com.kamibuilds.launchflow</string>
<key>CFBundleExecutable</key><string>LaunchFlow</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>CFBundleVersion</key><string>$version</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
  plutil -lint "$app/../Info.plist"
  ln -s /Applications "$stage/Applications"
  hdiutil create -quiet -ov -format UDZO -volname LaunchFlow -srcfolder "$stage" "$out.dmg"
  (cd dist && shasum -a 256 "$(basename "$out").dmg" > "$(basename "$out").sha256")
fi
if [[ -n "${GITHUB_ENV:-}" ]]; then
  # The workflow needs the same pinned browsers for the integration test.
  mv "$app/browsers" tests/desktop/bin/Release/net8.0/browsers
  cp "$app/LaunchFlowNative" tests/desktop/bin/Release/net8.0/
  RUNNER_BROWSERS="$PWD/tests/desktop/bin/Release/net8.0/browsers"
  echo "PLAYWRIGHT_BROWSERS_PATH=$RUNNER_BROWSERS" >> "$GITHUB_ENV"
fi
