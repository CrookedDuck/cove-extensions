#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish VideoCheck.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/VideoCheck.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json VideoCheck.dll VideoCheck.deps.json dist
)
printf '%s\n' "$archive"
