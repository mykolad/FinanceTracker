#!/bin/bash
# Builds the app with its self-check without an Xcode project: apple/build-app.sh ios-arm64|iossimulator-arm64|osx-arm64 <output folder>
set -euo pipefail
rid=$1; out=$2; here=$(cd "$(dirname "$0")" && pwd)
case $rid in
  ios-arm64) sdk=iphoneos; target=arm64-apple-ios26.0; platform=iPhoneOS;;
  iossimulator-arm64) sdk=iphonesimulator; target=arm64-apple-ios26.0-simulator; platform=iPhoneSimulator;;
  osx-arm64) sdk=macosx; target=arm64-apple-macos26.0; platform=MacOSX;;
esac
app=$out/OffworldBudget.app
mkdir -p "$out"
# First, as it takes seconds and the C# code minutes.
xcrun -sdk $sdk swiftc -typecheck -D TRIAL -swift-version 6 -target $target -parse-as-library -import-objc-header "$here/App/Bridge.h" "$here"/App/*.swift
if [ $rid = osx-arm64 ]; then
  root=$app/Contents; bin=$root/MacOS; res=$root/Resources; frameworks=$root/Frameworks; run=@executable_path/../Frameworks
else
  root=$app; bin=$app; res=$app; frameworks=$app/Frameworks; run=@executable_path/Frameworks
fi
fw=$frameworks/FinanceCore.framework
mkdir -p "$bin" "$res/Check/Fixtures" "$res/Check/Import" "$frameworks"
"$here/build-core.sh" "$rid" "$out/lib" "$frameworks"

info() { # <file> <executable> <identifier> <kind> <more keys>
  cat > "$1" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>$2</string><key>CFBundleIdentifier</key><string>$3</string><key>CFBundleName</key><string>Offworld Budget</string>
<key>CFBundlePackageType</key><string>$4</string><key>CFBundleShortVersionString</key><string>0.1</string><key>CFBundleVersion</key><string>1</string>
<key>CFBundleSupportedPlatforms</key><array><string>$platform</string></array>
$([ $rid = osx-arm64 ] && echo '<key>LSMinimumSystemVersion</key><string>26.0</string>' || echo '<key>MinimumOSVersion</key><string>26.0</string><key>UIDeviceFamily</key><array><integer>2</integer></array><key>UILaunchScreen</key><dict/><key>UISupportedInterfaceOrientations</key><array><string>UIInterfaceOrientationLandscapeLeft</string><string>UIInterfaceOrientationLandscapeRight</string><string>UIInterfaceOrientationPortrait</string><string>UIInterfaceOrientationPortraitUpsideDown</string></array>')
${5:-}
</dict></plist>
P
}
# So that Files, Mail and the Finder can open a statement with the app. A copy is enough, and it never comes first for these files.
documents='<key>CFBundleDocumentTypes</key><array><dict><key>CFBundleTypeName</key><string>Bank statement</string><key>CFBundleTypeRole</key><string>Viewer</string><key>LSHandlerRank</key><string>Alternate</string><key>LSItemContentTypes</key><array><string>public.comma-separated-values-text</string><string>public.tab-separated-values-text</string><string>public.xml</string><string>public.plain-text</string></array></dict></array><key>LSSupportsOpeningDocumentsInPlace</key><false/>'
face='<key>NSFaceIDUsageDescription</key><string>To open your budget, which nobody else should see.</string>'
# For a made-up OneDrive on this computer, which only this version asks.
local='<key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/></dict>'
info "$root/Info.plist" OffworldBudget com.example.offworldbudget APPL "$documents$face$local"

xcrun actool "$here/App/AppIcon.icon" --compile "$res" --platform $sdk --minimum-deployment-target 26.0 --app-icon AppIcon --output-partial-info-plist "$out/icon.plist" \
  $([ $rid = osx-arm64 ] || echo --target-device ipad) --errors --warnings --output-format human-readable-text
/usr/libexec/PlistBuddy -c "Merge $out/icon.plist" "$root/Info.plist"

cp "$here/questions.jsonl" "$res/Check/"
cp "$here"/Check/Import/* "$res/Check/Import/"
cp "$here"/../tests/FinanceTracker.Tests/Fixtures/* "$res/Check/Fixtures/"
# Without a name of its own, an app in the simulator gets no keychain.
extra=()
if [ $rid = iossimulator-arm64 ]; then
  cat > "$out/simulator.plist" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>application-identifier</key><string>com.example.offworldbudget</string><key>keychain-access-groups</key><array><string>com.example.offworldbudget</string></array></dict></plist>
P
  extra=(-Xlinker -sectcreate -Xlinker __TEXT -Xlinker __entitlements -Xlinker "$out/simulator.plist")
fi
xcrun -sdk $sdk swiftc -D TRIAL -swift-version 6 -O -target $target -parse-as-library -import-objc-header "$here/App/Bridge.h" \
  "$here"/App/*.swift -F "$frameworks" -framework FinanceCore -Xlinker -rpath -Xlinker $run ${extra[@]+"${extra[@]}"} -o "$bin/OffworldBudget"
codesign --force --sign - "$app"
du -sh "$app" "$fw/FinanceCore" "$bin/OffworldBudget"
