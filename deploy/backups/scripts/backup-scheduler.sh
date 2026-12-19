#!/usr/bin/env bash
# Long-running backup scheduler (the "backup" service in docker-compose.yml). Wakes up every minute and runs, in the
# time zone TZ (default Asia/Ho_Chi_Minh):
#   full     daily at BACKUP_FULL_AT (01:00)                    + storage folder archive
#   diff     every BACKUP_DIFF_EVERY_HOURS (6) hours, aligned to midnight (skipped in the slot of the full backup)
#   log      every BACKUP_LOG_EVERY_MINUTES (15) minutes
#   checkdb  weekly on BACKUP_CHECKDB_WEEKDAY (7 = Sunday) at BACKUP_CHECKDB_AT (03:00)
#   restore test (restore-test.sh) weekly on BACKUP_RESTORE_TEST_WEEKDAY (empty = never) at BACKUP_RESTORE_TEST_AT (04:00)
# A missed slot (container down, long-running job) is caught up once on the next wake-up. A full backup is taken at
# start when none exists yet (differential and log backups need one).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/backup-common.sh"
export TZ="${TZ:-Asia/Ho_Chi_Minh}"

: "${BACKUP_FULL_AT:=01:00}"
: "${BACKUP_DIFF_EVERY_HOURS:=6}"
: "${BACKUP_LOG_EVERY_MINUTES:=15}"
: "${BACKUP_CHECKDB_WEEKDAY:=7}"
: "${BACKUP_CHECKDB_AT:=03:00}"
: "${BACKUP_RESTORE_TEST_WEEKDAY:=}"
: "${BACKUP_RESTORE_TEST_AT:=04:00}"
[[ "$BACKUP_DIFF_EVERY_HOURS" =~ ^[0-9]+$ && "$BACKUP_LOG_EVERY_MINUTES" =~ ^[0-9]+$ ]] || die "intervals must be whole numbers"
(( BACKUP_DIFF_EVERY_HOURS == 0 || 24 % BACKUP_DIFF_EVERY_HOURS == 0 )) || die "BACKUP_DIFF_EVERY_HOURS must divide 24 (0 = no differential backups)"
(( BACKUP_LOG_EVERY_MINUTES == 0 || BACKUP_LOG_EVERY_MINUTES >= 5 )) || die "BACKUP_LOG_EVERY_MINUTES must be >= 5 (0 = no log backups)"

mkdir -p "$STATUS_DIR"
state() { cat "$STATUS_DIR/slot_$1" 2>/dev/null || true; }
set_state() { printf '%s\n' "$2" > "$STATUS_DIR/slot_$1"; }
minutes_of() { local h="${1%%:*}" m="${1##*:}"; echo $((10#$h * 60 + 10#$m)); }
run() { "$here/backup.sh" "$@" || log "WARNING: backup.sh $* failed (see above); will retry in the next slot"; }

log "scheduler started: db=$BACKUP_DB dir=$BACKUP_DIR tz=$TZ full=$BACKUP_FULL_AT diff=${BACKUP_DIFF_EVERY_HOURS}h log=${BACKUP_LOG_EVERY_MINUTES}m"
for i in $(seq 1 60); do sql -Q "SELECT 1" >/dev/null 2>&1 && break; log "waiting for SQL Server ($i)"; sleep 10; done
until [[ "$(sql_scalar "SELECT COUNT(*) FROM sys.databases WHERE name = N'$BACKUP_DB' AND state_desc = 'ONLINE'")" == 1 ]]; do
  log "waiting for database $BACKUP_DB to exist (created by the API on first start)"; sleep 30
done
[[ -n "$(latest_file full bak)" ]] || { run full; set_state full "$(date +%F)"; }

while true; do
  today="$(date +%F)"; now_min=$(( 10#$(date +%H) * 60 + 10#$(date +%M) )); dow="$(date +%u)"
  ran_full=false
  if (( now_min >= $(minutes_of "$BACKUP_FULL_AT") )) && [[ "$(state full)" != "$today" ]]; then
    run full; set_state full "$today"; ran_full=true
  fi
  if (( BACKUP_DIFF_EVERY_HOURS > 0 )); then
    slot="$today/$(( now_min / (BACKUP_DIFF_EVERY_HOURS * 60) ))"
    if [[ "$(state diff)" != "$slot" ]]; then
      if [[ "$ran_full" == true || "$(state diff)" == "" ]]; then set_state diff "$slot"; else run diff; set_state diff "$slot"; fi
    fi
  fi
  if (( BACKUP_LOG_EVERY_MINUTES > 0 )); then
    slot="$today/$(( now_min / BACKUP_LOG_EVERY_MINUTES ))"
    [[ "$(state log)" != "$slot" ]] && { run log; set_state log "$slot"; }
  fi
  if [[ "$dow" == "$BACKUP_CHECKDB_WEEKDAY" ]] && (( now_min >= $(minutes_of "$BACKUP_CHECKDB_AT") )) && [[ "$(state checkdb)" != "$today" ]]; then
    run checkdb; set_state checkdb "$today"
  fi
  if [[ -n "$BACKUP_RESTORE_TEST_WEEKDAY" && "$dow" == "$BACKUP_RESTORE_TEST_WEEKDAY" ]] && (( now_min >= $(minutes_of "$BACKUP_RESTORE_TEST_AT") )) \
     && [[ "$(state restoretest)" != "$today" ]]; then
    "$here/restore-test.sh" && mark restoretest ok || { mark restoretest error; log "WARNING: restore test failed"; }
    set_state restoretest "$today"
  fi
  sleep $(( 60 - 10#$(date +%S) ))
done
