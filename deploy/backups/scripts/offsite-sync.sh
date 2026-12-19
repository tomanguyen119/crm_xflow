#!/bin/sh
# Off-site copy (the optional "backup-offsite" service, image rclone/rclone): every BACKUP_OFFSITE_EVERY_MINUTES copies new
# backup files to BACKUP_RCLONE_REMOTE (e.g. "offsite:xflow-crm-backups/prod") and deletes remote files older than
# BACKUP_OFFSITE_RETENTION_DAYS. The remote is configured with rclone environment variables, e.g. for S3:
#   RCLONE_CONFIG_OFFSITE_TYPE=s3  RCLONE_CONFIG_OFFSITE_PROVIDER=AWS  RCLONE_CONFIG_OFFSITE_REGION=ap-southeast-1
#   RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID=...  RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY=...  (RCLONE_CONFIG_OFFSITE_ENDPOINT for S3-compatible storage)
# Use a bucket with object lock / versioning and credentials that cannot delete before the retention ends where possible.
set -eu
: "${BACKUP_DIR:=/var/opt/mssql/backup}"
: "${BACKUP_RCLONE_REMOTE:?set BACKUP_RCLONE_REMOTE (e.g. offsite:bucket/path)}"
: "${BACKUP_OFFSITE_EVERY_MINUTES:=15}"
: "${BACKUP_OFFSITE_RETENTION_DAYS:=90}"
while true; do
  echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) [offsite] copy $BACKUP_DIR -> $BACKUP_RCLONE_REMOTE"
  # --min-age: never upload a backup file SQL Server may still be writing
  if rclone copy "$BACKUP_DIR" "$BACKUP_RCLONE_REMOTE" --exclude ".status/**" --exclude ".backup.lock" --exclude "README" --exclude ".gitignore" \
       --exclude "scripts/**" --exclude "rclone/**" --min-age 2m --checksum --immutable --transfers 2 --stats-one-line --stats 0; then
    rclone delete "$BACKUP_RCLONE_REMOTE" --min-age "${BACKUP_OFFSITE_RETENTION_DAYS}d" || echo "[offsite] WARNING: remote retention cleanup failed"
    date -u +%s > /tmp/offsite_last_ok
  else
    echo "[offsite] ERROR: copy failed, retrying in the next cycle"
  fi
  sleep $((BACKUP_OFFSITE_EVERY_MINUTES * 60))
done
