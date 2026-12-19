#!/usr/bin/env bash
# Builds the Windows Server / IIS release package: dist/xflow-crm-windows-<version>.zip
#   api/  framework-dependent ASP.NET Core 8 publish (needs the Hosting Bundle on the server)
#   web/  production build of the React app
#   install.ps1, backup.ps1, restore.ps1, README.md, VERSION.txt
# Usage: tools/build-windows-package.sh [version]   (default: date + short git sha)
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION="${1:-$(date -u +%Y%m%d)-$(git rev-parse --short HEAD)}"
OUT="dist/xflow-crm-windows"
rm -rf "$OUT" "dist/xflow-crm-windows-$VERSION.zip"
mkdir -p "$OUT"

dotnet publish backend/src/XFlow.Crm.Api/XFlow.Crm.Api.csproj -c Release -o "$OUT/api" -r win-x64 --self-contained false -p:UseAppHost=false --nologo
rm -f "$OUT/api/appsettings.Development.json" "$OUT/api/web.config"   # install.ps1 writes web.config

( cd frontend && { [ -d node_modules ] || npm ci --no-audit --no-fund; } && npm run build )
cp -r frontend/dist "$OUT/web"

cp deploy/windows/install.ps1 deploy/windows/backup.ps1 deploy/windows/restore.ps1 deploy/windows/README.md "$OUT/"
echo "$VERSION" > "$OUT/VERSION.txt"
( cd dist && zip -qr "xflow-crm-windows-$VERSION.zip" xflow-crm-windows )
echo "dist/xflow-crm-windows-$VERSION.zip"
