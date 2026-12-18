#!/usr/bin/env bash
# Builds an unsigned TayroSmartTV-<version>.tpk in dist/ from the current sources. Sign it with your own Samsung
# certificate when installing it (Apps2Samsung or Tizen Studio).
set -euo pipefail
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
export PATH="$HOME/.dotnet6:$PATH"
dotnet build "$ROOT_DIR/app/TayroSmartTV.csproj" -c Release -o "$ROOT_DIR/app/out" 2>&1 | grep -E " error|Errores" | sort -u
VERSION="$(sed -n 's/.*<manifest[^>]* version="\([^"]*\)".*/\1/p' "$ROOT_DIR/app/tizen-manifest.xml")"
STAGE="$(mktemp -d)"
mkdir -p "$STAGE/bin" "$STAGE/shared/res" "$ROOT_DIR/dist"
cp "$ROOT_DIR"/app/out/TayroSmartTV.{dll,deps.json,runtimeconfig.json} "$STAGE/bin/"
cp -R "$ROOT_DIR/app/res" "$STAGE/res"
cp "$ROOT_DIR/app/res/TayroSmartTV.png" "$STAGE/shared/res/"
cp "$ROOT_DIR/app/tizen-manifest.xml" "$STAGE/"
OUT="$ROOT_DIR/dist/TayroSmartTV-$VERSION.tpk"
rm -f "$OUT"
(cd "$STAGE" && COPYFILE_DISABLE=1 zip -q -r -X "$OUT" tizen-manifest.xml bin shared res -x '*.DS_Store')
rm -rf "$STAGE"
echo "$OUT"
unzip -l "$OUT" | tail -1
