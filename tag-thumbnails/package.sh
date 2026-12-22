#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish TagThumbnails.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/TagThumbnails.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json TagThumbnails.dll TagThumbnails.deps.json dist
)
printf '%s\n' "$archive"
