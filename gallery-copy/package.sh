#!/bin/sh
set -eu
cd "$(dirname "$0")"
rm -rf artifacts
dotnet publish GalleryCopy.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/GalleryCopy.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json GalleryCopy.dll GalleryCopy.deps.json assets
)
printf '%s\n' "$archive"
