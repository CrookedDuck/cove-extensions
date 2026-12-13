#!/bin/sh
set -eu
cd "$(dirname "$0")"
rm -rf artifacts
dotnet publish GalleryOrganizer.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/GalleryOrganizer.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json GalleryOrganizer.dll GalleryOrganizer.deps.json assets
)
printf '%s\n' "$archive"
