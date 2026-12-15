#!/usr/bin/env bash
set -euo pipefail

output="${RUNNER_TEMP:?}/packages"
mkdir -p "$output"
work=$(mktemp -d)

for rid in win-x64 osx-arm64 osx-x64 linux-x64; do
    name="DotFileExplorer-$rid"
    dotnet publish src/Desktop/DotFileExplorer.csproj -c Release -r "$rid" \
        --self-contained true -p:DebugType=None -o "$work/$name"
    cp LICENSE "$work/$name/"

    if [[ "$rid" == win-* ]]; then
        test -f "$work/$name/DotFileExplorer.exe"
        (cd "$work" && zip -qr "$output/$name.zip" "$name")
    else
        chmod +x "$work/$name/DotFileExplorer"
        tar -czf "$output/$name.tar.gz" -C "$work" "$name"
    fi
done
