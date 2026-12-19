#!/usr/bin/env bash
# One backup run:  backup.sh full|diff|log|checkdb|storage|prune
#   full    : BACKUP DATABASE ... WITH CHECKSUM[, COMPRESSION]  + RESTORE VERIFYONLY + storage folder archive + prune
#   diff    : BACKUP DATABASE ... WITH DIFFERENTIAL             + RESTORE VERIFYONLY + prune
#   log     : BACKUP LOG (skipped with a warning when the database uses the SIMPLE recovery model) + prune
#   checkdb : DBCC CHECKDB WITH NO_INFOMSGS
#   storage : tar.gz of BACKUP_STORAGE_DIR
#   prune   : delete files older than the retention settings (the newest full backup is never deleted)
# Configuration: environment variables, see backup-common.sh and docs/DEPLOYMENT_GUIDE.md section 4.
set -euo pipefail
source "$(dirname "$0")/backup-common.sh"

kind="${1:-}"
exec 9>"$BACKUP_DIR/.backup.lock"
flock -w 3600 9 || die "another backup is still running"

backup_db() { # $1 = full|diff
  local k="$1" dir="$DB_DIR/$1" file stmt
  mkdir -p "$dir"
  file="$(new_file "$dir" "$k" bak)"
  stmt="BACKUP DATABASE [$BACKUP_DB] TO DISK = N'$file' WITH $(with_options), INIT, NAME = N'$BACKUP_DB $k'"
  [[ "$k" == diff ]] && stmt="$stmt, DIFFERENTIAL"
  if [[ "$k" == diff && -z "$(latest_file full bak)" ]]; then
    log "no full backup yet - taking a full backup instead of a differential"; backup_db full; return
  fi
  log "$k backup -> $file"
  if ! sql -Q "$stmt" >/dev/null; then mark "$k" error "$file"; rm -f "$file"; die "$k backup failed"; fi
  sql -Q "RESTORE VERIFYONLY FROM DISK = N'$file' WITH CHECKSUM" >/dev/null || { mark "$k" error "verify $file"; die "verification of $file failed"; }
  sha256sum "$file" > "$file.sha256"
  mark "$k" ok "$file"
  log "$k backup done ($(du -h "$file" | cut -f1))"
}

backup_log() {
  local model dir file
  model="$(sql_scalar "SELECT recovery_model_desc FROM sys.databases WHERE name = N'$BACKUP_DB'")"
  [[ -n "$model" ]] || die "database $BACKUP_DB not found"
  if [[ "$model" == SIMPLE ]]; then
    log "WARNING: $BACKUP_DB uses the SIMPLE recovery model - no log backups (point-in-time restore impossible). Run: ALTER DATABASE [$BACKUP_DB] SET RECOVERY FULL"
    mark log skipped "SIMPLE recovery"; return
  fi
  [[ -n "$(latest_file full bak)" ]] || { log "no full backup yet - taking a full backup first"; backup_db full; }
  dir="$DB_DIR/log"; mkdir -p "$dir"
  file="$(new_file "$dir" log trn)"
  if ! sql -Q "BACKUP LOG [$BACKUP_DB] TO DISK = N'$file' WITH $(with_options), INIT" >/dev/null; then mark log error "$file"; rm -f "$file"; die "log backup failed"; fi
  sha256sum "$file" > "$file.sha256"
  mark log ok "$file"
  log "log backup -> $file"
}

backup_storage() {
  [[ -n "$BACKUP_STORAGE_DIR" ]] || return 0
  [[ -d "$BACKUP_STORAGE_DIR" ]] || { log "WARNING: BACKUP_STORAGE_DIR $BACKUP_STORAGE_DIR does not exist - storage not archived"; mark storage error missing; return 0; }
  mkdir -p "$BACKUP_DIR/storage"
  local file; while file="$BACKUP_DIR/storage/storage_$(ts_now).tar.gz"; [[ -e "$file" ]]; do sleep 1; done
  log "storage archive -> $file"
  tar -czf "$file" -C "$BACKUP_STORAGE_DIR" . || { mark storage error "$file"; rm -f "$file"; die "storage archive failed"; }
  sha256sum "$file" > "$file.sha256"
  mark storage ok "$file"
}

checkdb() {
  log "DBCC CHECKDB [$BACKUP_DB]"
  if sql -Q "DBCC CHECKDB ([$BACKUP_DB]) WITH NO_INFOMSGS, ALL_ERRORMSGS" ; then mark checkdb ok; else mark checkdb error; die "DBCC CHECKDB reported errors"; fi
}

prune_dir() { # $1 dir, $2 days, $3 glob, $4 keep-newest (true|false)
  local dir="$1" days="$2" glob="$3" keep="${4:-false}" newest=""
  [[ -d "$dir" ]] || return 0
  [[ "$keep" == true ]] && newest="$(ls -1 "$dir"/$glob 2>/dev/null | sort | tail -n1 || true)"
  find "$dir" -maxdepth 1 -type f -name "$glob" -mmin "+$((days * 1440))" -print | while read -r f; do
    [[ "$f" == "$newest" ]] && continue
    log "retention: delete $f"; rm -f "$f" "$f.sha256"
  done
}

prune() {
  prune_dir "$DB_DIR/full" "$BACKUP_RETENTION_FULL_DAYS" '*.bak' true
  prune_dir "$DB_DIR/diff" "$BACKUP_RETENTION_DIFF_DAYS" '*.bak'
  prune_dir "$DB_DIR/log" "$BACKUP_RETENTION_LOG_DAYS" '*.trn'
  prune_dir "$BACKUP_DIR/storage" "$BACKUP_RETENTION_STORAGE_DAYS" '*.tar.gz' true
}

# file names carry second-resolution timestamps that restore.sh uses to order the chain: keep the lock one more second
trap 'sleep 1' EXIT

case "$kind" in
  full) backup_db full; backup_storage; prune ;;
  diff) backup_db diff; prune ;;
  log) backup_log; prune ;;
  checkdb) checkdb ;;
  storage) backup_storage ;;
  prune) prune ;;
  *) echo "usage: $0 full|diff|log|checkdb|storage|prune" >&2; exit 2 ;;
esac
