#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish PathParser.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/PathParser.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json PathParser.dll PathParser.deps.json dist
)
printf '%s\n' "$archive"
