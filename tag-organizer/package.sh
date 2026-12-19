#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish TagOrganizer.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/TagOrganizer.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json TagOrganizer.dll TagOrganizer.deps.json dist
)
printf '%s\n' "$archive"
