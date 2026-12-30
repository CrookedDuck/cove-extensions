#!/bin/sh
set -eu
cd "$(dirname "$0")"
rm -rf artifacts
dotnet publish PmvHavenScraper.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/PmvHavenScraper.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json PmvHavenScraper.dll PmvHavenScraper.deps.json
)
printf '%s\n' "$archive"
