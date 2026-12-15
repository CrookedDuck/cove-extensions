#!/bin/sh
set -eu
cd "$(dirname "$0")"
npm ci --prefix frontend
npm run build --prefix frontend
rm -rf artifacts
dotnet publish AiServerSetup.csproj -c Release -o artifacts/extension "$@"
archive="$PWD/artifacts/AiServerSetup.zip"
(
  cd artifacts/extension
  zip -q -r "$archive" extension.json AiServerSetup.dll AiServerSetup.deps.json Renci.SshNet.dll BouncyCastle.Cryptography.dll dist
)
printf '%s\n' "$archive"
