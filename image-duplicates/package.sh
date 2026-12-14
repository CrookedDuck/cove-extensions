#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish ImageDuplicates.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/ImageDuplicates.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json ImageDuplicates.dll ImageDuplicates.deps.json dist
)
printf '%s\n' "$archive"
