#!/usr/bin/env bash
set -euo pipefail

output="${RUNNER_TEMP:?}/packages"
mkdir -p "$output"
work=$(mktemp -d)
version=$(dotnet msbuild src/Desktop/DotFileExplorer.csproj -getProperty:VersionPrefix)
if [[ ${GITHUB_REF_NAME:-} =~ ^v?([0-9]+\.[0-9]+\.[0-9]+)([-+].*)?$ ]]; then
    version=${BASH_REMATCH[1]}
fi

publish() {
    dotnet publish src/Desktop/DotFileExplorer.csproj -c Release -r "$1" \
        --self-contained true -p:DebugType=None -p:VersionPrefix="$version" -o "$2" "${@:3}"
}

publish win-x64 "$work/win-x64" -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
mv "$work/win-x64/DotFileExplorer.exe" "$output/DotFileExplorer-win-x64.exe"

for rid in osx-arm64 osx-x64; do
    app="$work/$rid/DotFileExplorer.app"
    publish "$rid" "$app/Contents/MacOS"
    chmod +x "$app/Contents/MacOS/DotFileExplorer"
    mkdir -p "$app/Contents/Resources"
    cp LICENSE "$app/Contents/Resources/"
    plist="$app/Contents/Info.plist"
    plutil -create xml1 "$plist"
    plutil -insert CFBundleName -string DotFileExplorer "$plist"
    plutil -insert CFBundleExecutable -string DotFileExplorer "$plist"
    plutil -insert CFBundleIdentifier -string com.github.ugurozturk.DotFileExplorer "$plist"
    plutil -insert CFBundlePackageType -string APPL "$plist"
    plutil -insert CFBundleShortVersionString -string "$version" "$plist"
    plutil -insert CFBundleVersion -string "${GITHUB_RUN_NUMBER:-1}" "$plist"
    plutil -insert NSHighResolutionCapable -bool YES "$plist"
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
    # Preserve executable permissions and signing metadata across downloads.
    ln -s /Applications "$work/$rid/Applications"
    image="$output/DotFileExplorer-$rid.dmg"
    hdiutil create -ov -fs HFS+ -format UDZO -volname DotFileExplorer \
        -srcfolder "$work/$rid" "$image"
    (
        mount=$(mktemp -d)
        hdiutil attach -readonly -nobrowse -mountpoint "$mount" "$image"
        trap 'hdiutil detach "$mount"' EXIT
        test -x "$mount/DotFileExplorer.app/Contents/MacOS/DotFileExplorer"
        codesign --verify --deep --strict "$mount/DotFileExplorer.app"
    )
done

name=DotFileExplorer-linux-x64
publish linux-x64 "$work/$name"
chmod +x "$work/$name/DotFileExplorer"
cp LICENSE "$work/$name/"
tar -czf "$output/$name.tar.gz" -C "$work" "$name"
