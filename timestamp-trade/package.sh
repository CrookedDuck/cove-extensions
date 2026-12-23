#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish TimestampTrade.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/TimestampTrade.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json TimestampTrade.dll TimestampTrade.deps.json dist
)
printf '%s\n' "$archive"
