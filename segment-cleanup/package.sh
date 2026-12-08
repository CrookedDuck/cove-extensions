#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
dotnet build SegmentCleanup.csproj -c Release "$@"
mkdir -p artifacts
archive="$PWD/artifacts/SegmentCleanup.zip"
temp=$(mktemp -d)
trap 'rm -rf "$temp"' EXIT
(
  cd bin/Release/net10.0
  zip -q -r "$temp/SegmentCleanup.zip" extension.json Cove.SegmentCleanup.dll dist
)
mv "$temp/SegmentCleanup.zip" "$archive"
printf '%s\n' "$archive"
