#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish DvdShelf.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/DvdShelf.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json DvdShelf.dll DvdShelf.deps.json dist
)
printf '%s\n' "$archive"
