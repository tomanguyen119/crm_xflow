#!/usr/bin/env bash
# Shared settings and helpers of the backup scripts (sourced, not executed).
# All BACKUP/RESTORE statements run on the SQL Server itself, so BACKUP_DIR must be the SAME path inside the SQL Server
# container and inside the container/host running these scripts (docker-compose mounts ./deploy/backups at /var/opt/mssql/backup in both).
set -euo pipefail

: "${SQL_HOST:=sqlserver}"                       # SQL Server host[,port]
: "${SQL_USER:=sa}"                              # login with BACKUP DATABASE / BACKUP LOG (db_backupoperator) and, for restore tests, dbcreator
: "${SQL_PASSWORD:=${MSSQL_SA_PASSWORD:-}}"
: "${BACKUP_DB:=XFlowCrm}"
: "${BACKUP_DIR:=/var/opt/mssql/backup}"
: "${BACKUP_COMPRESSION:=true}"                  # false on SQL Server Express (no backup compression)
: "${BACKUP_ENCRYPT_CERT:=}"                     # optional server certificate name -> ENCRYPTION (AES_256); back the certificate up separately!
: "${BACKUP_RETENTION_FULL_DAYS:=14}"
: "${BACKUP_RETENTION_DIFF_DAYS:=7}"
: "${BACKUP_RETENTION_LOG_DAYS:=7}"
: "${BACKUP_RETENTION_STORAGE_DAYS:=14}"
: "${BACKUP_STORAGE_DIR:=}"                      # file storage folder (API Storage__RootPath volume) archived with every full backup; empty = skip
: "${SQLCMD:=/opt/mssql-tools18/bin/sqlcmd}"

STATUS_DIR="$BACKUP_DIR/.status"
DB_DIR="$BACKUP_DIR/$BACKUP_DB"

log() { printf '%s [backup] %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() { log "ERROR: $*"; exit 1; }

[[ -n "$SQL_PASSWORD" ]] || die "SQL_PASSWORD (or MSSQL_SA_PASSWORD) is not set"
[[ "$BACKUP_DB" =~ ^[A-Za-z0-9_]+$ ]] || die "BACKUP_DB must be a plain database name"
[[ -z "$BACKUP_ENCRYPT_CERT" || "$BACKUP_ENCRYPT_CERT" =~ ^[A-Za-z0-9_]+$ ]] || die "BACKUP_ENCRYPT_CERT must be a plain certificate name"

# sqlcmd with -b (non-zero exit on error) and -C (trust the server certificate on the internal network)
sql() { SQLCMDPASSWORD="$SQL_PASSWORD" "$SQLCMD" -C -b -S "$SQL_HOST" -U "$SQL_USER" -d master -h -1 -W "$@"; }
sql_scalar() { sql -Q "SET NOCOUNT ON; $1" | head -n1 | tr -d '\r[:space:]'; }

ts_now() { date -u +%Y%m%dT%H%M%SZ; }
# "<dir>/<db>_<kind>_<timestamp>.<ext>" that does not exist yet (never overwrite a backup taken in the same second)
new_file() { local f; while f="$1/${BACKUP_DB}_$2_$(ts_now).$3"; [[ -e "$f" ]]; do sleep 1; done; printf '%s' "$f"; }

# writes .status/<kind> = "<epoch> <ok|error> <file or message>"
mark() { mkdir -p "$STATUS_DIR"; printf '%s %s %s\n' "$(date -u +%s)" "$2" "${3:-}" > "$STATUS_DIR/$1"; }
last_ok_epoch() { [[ -f "$STATUS_DIR/$1" ]] && awk '$2=="ok"{print $1}' "$STATUS_DIR/$1" || true; }

with_options() {
  local o="CHECKSUM"
  [[ "$BACKUP_COMPRESSION" == "true" ]] && o="$o, COMPRESSION"
  [[ -n "$BACKUP_ENCRYPT_CERT" ]] && o="$o, ENCRYPTION (ALGORITHM = AES_256, SERVER CERTIFICATE = [$BACKUP_ENCRYPT_CERT])"
  printf '%s' "$o"
}

# newest file of a kind (names carry a sortable UTC timestamp)
latest_file() { ls -1 "$DB_DIR/$1"/*."$2" 2>/dev/null | sort | tail -n1 || true; }
# timestamp part of a backup file name: XFlowCrm_full_20261201T010000Z.bak -> 20261201T010000Z
file_ts() { basename "$1" | sed -E 's/.*_([0-9]{8}T[0-9]{6}Z)\.[a-z]+$/\1/'; }
