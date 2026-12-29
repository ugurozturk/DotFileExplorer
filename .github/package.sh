#!/usr/bin/env bash
set -euo pipefail

output="${RUNNER_TEMP:?}/packages"
mkdir -p "$output"
work=$(mktemp -d)
version=$(dotnet msbuild src/Desktop/DotFileExplorer.csproj -t:ResolveAppVersion -getProperty:Version)
bundle_version=${version%%[-+]*}

publish() {
    dotnet publish src/Desktop/DotFileExplorer.csproj -c Release -r "$1" \
        --self-contained true -p:DebugType=None -p:Version="$version" -o "$2" "${@:3}"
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
    cp src/Desktop/Assets/DotFileExplorer.icns "$app/Contents/Resources/"
    plist="$app/Contents/Info.plist"
    plutil -create xml1 "$plist"
    plutil -insert CFBundleName -string DotFileExplorer "$plist"
    plutil -insert CFBundleIconFile -string DotFileExplorer.icns "$plist"
    plutil -insert CFBundleExecutable -string DotFileExplorer "$plist"
    plutil -insert CFBundleIdentifier -string com.github.ugurozturk.DotFileExplorer "$plist"
    plutil -insert CFBundlePackageType -string APPL "$plist"
    plutil -insert CFBundleDevelopmentRegion -string en "$plist"
    plutil -insert CFBundleLocalizations -json '["en","tr"]' "$plist"
    plutil -insert CFBundleShortVersionString -string "$bundle_version" "$plist"
    plutil -insert CFBundleVersion -string "${GITHUB_RUN_NUMBER:-1}" "$plist"
    plutil -insert NSHighResolutionCapable -bool YES "$plist"
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
    image="$output/DotFileExplorer-$rid.dmg"
    dmgbuild -s .github/dmg-settings.py -Dapp="$app" DotFileExplorer "$image"
    (
        mount=$(mktemp -d)
        hdiutil attach -readonly -nobrowse -mountpoint "$mount" "$image"
        trap 'hdiutil detach "$mount"' EXIT
        test -x "$mount/DotFileExplorer.app/Contents/MacOS/DotFileExplorer"
        test -s "$mount/DotFileExplorer.app/Contents/Resources/DotFileExplorer.icns"
        test "$(readlink "$mount/Applications")" = /Applications
        test -s "$mount/.DS_Store"
        codesign --verify --deep --strict "$mount/DotFileExplorer.app"
    )
done

name=DotFileExplorer-linux-x64
publish linux-x64 "$work/$name"
chmod +x "$work/$name/DotFileExplorer"
cp LICENSE "$work/$name/"
(
    cd "$work/$name"
    { find . -type f; echo ./.dotfileexplorer-install; } | LC_ALL=C sort > "$work/linux-manifest"
    mv "$work/linux-manifest" .dotfileexplorer-install
)
COPYFILE_DISABLE=1 tar -czf "$output/$name.tar.gz" -C "$work" "$name"

(
    cd "$output"
    shasum -a 256 DotFileExplorer-win-x64.exe DotFileExplorer-osx-{arm64,x64}.dmg \
        "$name.tar.gz" > SHA256SUMS.txt
    shasum -a 256 -c SHA256SUMS.txt
)
