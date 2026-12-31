#!/bin/bash
# Builds the C# code as FinanceCore.framework: apple/build-core.sh ios-arm64|iossimulator-arm64|osx-arm64 <work folder> <folder for the framework>
set -euo pipefail
# The real path: where a folder has two names, NuGet writes one and looks for the other.
rid=$1; lib=$2; fw=$3/FinanceCore.framework; here=$(cd "$(dirname "$0")" && pwd -P)
case $rid in ios-arm64) platform=iPhoneOS;; iossimulator-arm64) platform=iPhoneSimulator;; osx-arm64) platform=MacOSX;; esac
command -v dotnet > /dev/null || PATH=$PATH:/usr/local/share/dotnet
dotnet publish "$here/Bridge" -c Release -r "$rid" -p:PublishAot=true -p:PublishAotUsingRuntimePack=true -p:TreatWarningsAsErrors=false -o "$lib" -v q
rm -rf "$fw"; mkdir -p "$fw"
cp "$lib/FinanceTracker.Apple.dylib" "$fw/FinanceCore"
install_name_tool -id @rpath/FinanceCore.framework/FinanceCore "$fw/FinanceCore"
# On a Mac, SQLite is a library of its own next to ours.
for sqlite in "$lib"/libsqlite3mc*.dylib; do
  [ -e "$sqlite" ] || continue
  cp "$sqlite" "$fw/"; copy=$fw/$(basename "$sqlite")
  install_name_tool -change "$(otool -D "$sqlite" | tail -1)" "@loader_path/$(basename "$sqlite")" "$fw/FinanceCore"
  codesign --force --sign - "$copy"
done
otool -L "$fw/FinanceCore"
[ $rid = osx-arm64 ] && least='<key>LSMinimumSystemVersion</key>' || least='<key>MinimumOSVersion</key>'
cat > "$fw/Info.plist" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>FinanceCore</string><key>CFBundleIdentifier</key><string>com.example.offworldbudget.core</string><key>CFBundleName</key><string>FinanceCore</string>
<key>CFBundlePackageType</key><string>FMWK</string><key>CFBundleShortVersionString</key><string>0.1</string><key>CFBundleVersion</key><string>1</string>
<key>CFBundleSupportedPlatforms</key><array><string>$platform</string></array>
$least<string>26.0</string>
</dict></plist>
P
codesign --force --sign - "$fw"
