#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish TitleFixer.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/TitleFixer.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json TitleFixer.dll TitleFixer.deps.json dist
)
printf '%s\n' "$archive"
