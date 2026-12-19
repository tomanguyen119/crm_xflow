#!/usr/bin/env bash
# Builds the ready-to-copy IIS package for Windows Server 2016+ / SQL Server 2014+:
#   dist/xflow-crm-iis-<yyyymmdd>-<commit>.zip, holding one folder of the same name with
#     cai-dat.ps1, DOC-TRUOC.txt   start here: guided install / update (Vietnamese steps)
#     install.ps1, backup.ps1, restore.ps1, README.md
#     api/   framework-dependent ASP.NET Core 8 publish (needs the Hosting Bundle on the server)
#     web/   production build of the React app
#     version.txt
# Runs on Linux, macOS or CI; the server itself needs no Node.js, .NET SDK or Git.
# Usage: tools/build-windows-package.sh [version]   (default: <yyyymmdd in Vietnam>-<short commit>)
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION="${1:-$(TZ=Asia/Ho_Chi_Minh date +%Y%m%d)-$(git rev-parse --short HEAD)}"
NAME="xflow-crm-iis-$VERSION"
OUT="dist/$NAME"
rm -rf "$OUT" "dist/$NAME.zip"
mkdir -p "$OUT"

dotnet publish backend/src/XFlow.Crm.Api/XFlow.Crm.Api.csproj -c Release -o "$OUT/api" -r win-x64 --self-contained false -p:UseAppHost=false --nologo -v quiet
rm -f "$OUT/api/appsettings.Development.json" "$OUT/api/web.config"   # install.ps1 writes web.config
if [ -e "$OUT/api/appsettings.Production.json" ]; then echo "refusing to package appsettings.Production.json (secrets)" >&2; exit 1; fi
test -f "$OUT/api/XFlow.Crm.Api.dll"

( cd frontend && { [ -d node_modules ] || npm ci --no-audit --no-fund; } && npm run build )
cp -r frontend/dist "$OUT/web"
test -f "$OUT/web/index.html"

cp deploy/windows/package/cai-dat.ps1 deploy/windows/package/DOC-TRUOC.txt "$OUT/"
cp deploy/windows/install.ps1 deploy/windows/backup.ps1 deploy/windows/restore.ps1 deploy/windows/README.md "$OUT/"
printf '%s\r\n' "$VERSION" > "$OUT/version.txt"

# Windows PowerShell 5.1 reads BOM-less scripts as ANSI: the scripts must stay ASCII
if LC_ALL=C grep -nP '[^\x00-\x7F]' "$OUT"/*.ps1; then echo "non-ASCII characters in a .ps1 file" >&2; exit 1; fi
# No secrets in the package
if grep -rIl -E 'Password=[^;"<]{3,}|"(SigningKey|DataEncryptionKey|AdminPassword)"\s*:\s*"[^"]{8,}' "$OUT" --include='*.json' --include='*.config' --include='*.js'; then
  echo "possible secret in the package" >&2; exit 1
fi
( cd dist && zip -qr "$NAME.zip" "$NAME" )
echo "dist/$NAME.zip ($(du -h "dist/$NAME.zip" | cut -f1))"
