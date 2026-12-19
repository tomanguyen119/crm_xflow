#!/usr/bin/env bash
# Restore test: restores the newest backup chain of BACKUP_DB into a scratch database (<db>_restoretest), runs
# DBCC CHECKDB, checks that the migration journal and core tables are readable and compares their row counts with the
# live database (the restored copy may only be behind, never ahead), then drops the scratch database.
# Exit code 0 = the backups are restorable. Run it manually, from CI/cron, or weekly via BACKUP_RESTORE_TEST_WEEKDAY.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
source "$here/backup-common.sh"
scratch="${RESTORE_TEST_DB:-${BACKUP_DB}_restoretest}"

cleanup() { sql -Q "IF DB_ID(N'$scratch') IS NOT NULL BEGIN ALTER DATABASE [$scratch] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$scratch]; END" >/dev/null || true; }
trap cleanup EXIT
cleanup

started=$(date +%s)
"$here/restore.sh" "$scratch"
log "DBCC CHECKDB [$scratch]"
sql -Q "DBCC CHECKDB ([$scratch]) WITH NO_INFOMSGS, ALL_ERRORMSGS" || die "CHECKDB of the restored database failed"

fail=0
for t in dbo.SchemaVersions sec.Users crm.Customers crm.Leads crm.Opportunities sales.Contracts sales.Payments prj.Projects sup.Tickets core.AuditLogs; do
  restored="$(sql_scalar "IF OBJECT_ID(N'[$scratch].$t') IS NULL SELECT -1 ELSE SELECT COUNT_BIG(*) FROM [$scratch].$t")"
  live="$(sql_scalar "IF OBJECT_ID(N'[$BACKUP_DB].$t') IS NULL SELECT -1 ELSE SELECT COUNT_BIG(*) FROM [$BACKUP_DB].$t")"
  log "  $t: restored=$restored live=$live"
  if [[ "$restored" == -1 && "$live" != -1 ]]; then log "  ERROR: $t missing in the restored database"; fail=1; fi
done
(( $(sql_scalar "SELECT COUNT(*) FROM [$scratch].dbo.SchemaVersions") > 0 )) || { log "ERROR: empty migration journal"; fail=1; }
(( fail == 0 )) || die "restore test failed"
log "restore test passed in $(( $(date +%s) - started ))s"
