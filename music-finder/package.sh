#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish MusicFinder.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/MusicFinder.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json MusicFinder.dll MusicFinder.deps.json dist THIRD-PARTY-NOTICES.md
)
printf '%s\n' "$archive"
