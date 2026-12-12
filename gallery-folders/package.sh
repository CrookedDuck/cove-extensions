#!/bin/sh
set -eu
cd "$(dirname "$0")"
rm -rf artifacts
dotnet publish GalleryFolders.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/GalleryFolders.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json GalleryFolders.dll GalleryFolders.deps.json assets
)
printf '%s\n' "$archive"
