#!/bin/sh
set -eu
cd "$(dirname "$0")"
rm -rf artifacts
dotnet publish CadenceSend.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/CadenceSend.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json CadenceSend.dll CadenceSend.deps.json assets
)
printf '%s\n' "$archive"
