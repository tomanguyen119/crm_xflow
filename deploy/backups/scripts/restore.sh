#!/usr/bin/env bash
# Restores BACKUP_DB's newest backup chain (full -> newest differential after it -> every log backup after that) into a
# database:   restore.sh <target-db> [--stopat 2026-12-01T09:12:00] [--replace]
#   --stopat   point-in-time (SQL Server time zone, UTC in docker-compose); only backups taken before it are used
#   --replace  overwrite an existing <target-db> (required when restoring over the production database - stop the API first!)
# Data/log files of a target other than BACKUP_DB are moved to <default data path>/<target>_<logical name>.{mdf,ldf}.
set -euo pipefail
source "$(dirname "$0")/backup-common.sh"

target="${1:-}"; shift || true
stopat=""; replace=false
while [[ $# -gt 0 ]]; do
  case "$1" in
    --stopat) stopat="$2"; shift 2 ;;
    --replace) replace=true; shift ;;
    *) die "unknown option $1" ;;
  esac
done
[[ "$target" =~ ^[A-Za-z0-9_]+$ ]] || die "usage: restore.sh <target-db> [--stopat yyyy-mm-ddThh:mm:ss] [--replace]"
[[ -z "$stopat" || "$stopat" =~ ^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2})?$ ]] || die "--stopat must look like 2026-12-01T09:12:00"
limit="99999999T999999Z"
[[ -n "$stopat" ]] && limit="$(date -u -d "${stopat/T/ }" +%Y%m%dT%H%M%SZ)"

pick_before() { ls -1 "$DB_DIR/$1"/*."$2" 2>/dev/null | sort | while read -r f; do [[ "$(file_ts "$f")" < "$limit" ]] && echo "$f"; done | tail -n1; }
verify_sum() { [[ ! -f "$1.sha256" ]] || sha256sum -c --status "$1.sha256" || die "checksum mismatch: $1"; }

full="$(pick_before full bak)"
[[ -n "$full" ]] || die "no full backup of $BACKUP_DB in $DB_DIR/full before $limit"
diff=""; base_ts="$(file_ts "$full")"
while read -r f; do [[ -n "$f" && "$(file_ts "$f")" > "$base_ts" ]] && diff="$f"; done < <(ls -1 "$DB_DIR/diff"/*.bak 2>/dev/null | sort | while read -r f; do [[ "$(file_ts "$f")" < "$limit" ]] && echo "$f"; done)
[[ -n "$diff" ]] && base_ts="$(file_ts "$diff")"
logs=()
while read -r f; do [[ -n "$f" && "$(file_ts "$f")" > "$base_ts" ]] && logs+=("$f"); done < <(ls -1 "$DB_DIR/log"/*.trn 2>/dev/null | sort)
# with --stopat keep the log backups up to and including the first one taken after the stop time
if [[ -n "$stopat" ]]; then
  kept=(); for f in "${logs[@]}"; do kept+=("$f"); [[ "$(file_ts "$f")" > "$limit" ]] && break; done; logs=("${kept[@]}")
fi

exists="$(sql_scalar "SELECT COUNT(*) FROM sys.databases WHERE name = N'$target'")"
[[ "$exists" == 0 || "$replace" == true ]] || die "database $target exists - pass --replace to overwrite it"

move=""
if [[ "$target" != "$BACKUP_DB" ]]; then
  datapath="$(sql_scalar "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(260))")"
  logpath="$(sql_scalar "SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(260))")"
  while IFS=$'\t' read -r lname ftype; do
    [[ -z "$lname" ]] && continue
    if [[ "$ftype" == L ]]; then move="$move, MOVE N'$lname' TO N'${logpath%/}/${target}_${lname}.ldf'"
    else move="$move, MOVE N'$lname' TO N'${datapath%/}/${target}_${lname}.mdf'"; fi
  done < <(SQLCMDPASSWORD="$SQL_PASSWORD" "$SQLCMD" -C -b -S "$SQL_HOST" -U "$SQL_USER" -d master -h -1 -W -s $'\t' \
             -Q "SET NOCOUNT ON; RESTORE FILELISTONLY FROM DISK = N'$full'" | awk -F'\t' 'NF>3{print $1"\t"$3}')
fi
rep=""; [[ "$replace" == true ]] && rep=", REPLACE"
stop=""; [[ -n "$stopat" ]] && stop=", STOPAT = N'${stopat/T/ }'"

for f in "$full" $diff "${logs[@]}"; do verify_sum "$f"; done
log "restore $target <- full $(basename "$full")${diff:+, diff $(basename "$diff")}, ${#logs[@]} log backup(s)${stopat:+, stop at $stopat}"
sql -Q "RESTORE DATABASE [$target] FROM DISK = N'$full' WITH NORECOVERY, CHECKSUM$move$rep" >/dev/null
[[ -n "$diff" ]] && sql -Q "RESTORE DATABASE [$target] FROM DISK = N'$diff' WITH NORECOVERY, CHECKSUM" >/dev/null
for f in "${logs[@]}"; do sql -Q "RESTORE LOG [$target] FROM DISK = N'$f' WITH NORECOVERY, CHECKSUM$stop" >/dev/null; done
sql -Q "RESTORE DATABASE [$target] WITH RECOVERY" >/dev/null
log "restore of $target completed"
