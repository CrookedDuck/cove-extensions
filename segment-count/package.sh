#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish SegmentCount.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/SegmentCount.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json SegmentCount.dll SegmentCount.deps.json dist
)
printf '%s\n' "$archive"
