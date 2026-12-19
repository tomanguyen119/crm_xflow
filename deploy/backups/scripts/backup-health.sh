#!/usr/bin/env bash
# Container health check of the backup service: unhealthy when the last successful full backup is older than
# BACKUP_MAX_FULL_AGE_HOURS (26) or - with log backups enabled and not skipped - the last log backup is older than
# 3 x BACKUP_LOG_EVERY_MINUTES, or when the last run of any kind failed.
set -euo pipefail
source "$(dirname "$0")/backup-common.sh"
: "${BACKUP_MAX_FULL_AGE_HOURS:=26}"
: "${BACKUP_LOG_EVERY_MINUTES:=15}"
now=$(date -u +%s)
full=$(last_ok_epoch full)
[[ -n "$full" ]] || { echo "no successful full backup yet"; exit 1; }
(( now - full <= BACKUP_MAX_FULL_AGE_HOURS * 3600 )) || { echo "last full backup is older than ${BACKUP_MAX_FULL_AGE_HOURS}h"; exit 1; }
for k in full diff log checkdb storage restoretest; do
  [[ -f "$STATUS_DIR/$k" ]] && [[ "$(awk '{print $2}' "$STATUS_DIR/$k")" == error ]] && { echo "last $k run failed: $(cat "$STATUS_DIR/$k")"; exit 1; }
done
if (( BACKUP_LOG_EVERY_MINUTES > 0 )) && [[ -f "$STATUS_DIR/log" ]] && [[ "$(awk '{print $2}' "$STATUS_DIR/log")" == ok ]]; then
  (( now - $(last_ok_epoch log) <= BACKUP_LOG_EVERY_MINUTES * 180 )) || { echo "last log backup is too old"; exit 1; }
fi
echo "ok"
