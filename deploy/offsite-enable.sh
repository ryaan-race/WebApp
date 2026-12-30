#!/usr/bin/env bash
#
# Turn ON automatic OFF-SITE backups in one command.
#
# It installs deploy/offsite-backup.sh to /opt/mdm/offsite-backup.sh and adds a
# daily root cron job that ships the newest DR package to your cloud destination.
# Re-running it updates the schedule (the cron line is replaced, never duplicated).
#
# Prereq: the app's own Automatic backups must be ON (Disaster recovery page) so a
# package exists to ship. The destination must already be reachable — see the setup
# notes in offsite-backup.sh for GCS / S3 / rclone.
#
# Usage (as root / sudo):
#   sudo bash offsite-enable.sh <gs://bucket | s3://bucket | rclone-remote:path> [keep] [hour]
#   sudo bash offsite-enable.sh gs://primefixel-mdm-backups           # keep 14, 02:30 daily
#   sudo bash offsite-enable.sh s3://primefixel-mdm-backups 30 3      # keep 30, 03:30 daily
#
# Turn it off again:
#   sudo bash offsite-enable.sh --disable
#
set -euo pipefail

BRANCH="${MDM_BRANCH:-claude/project-thread-5dggm7}"
RAW="https://raw.githubusercontent.com/ryaan-race/WebApp/${BRANCH}/deploy/offsite-backup.sh"
SCRIPT=/opt/mdm/offsite-backup.sh
LOG=/var/log/mdm-offsite.log
TAG="# mdm-offsite"

if [[ "${1:-}" == "--disable" ]]; then
  ( crontab -l 2>/dev/null | grep -v "$TAG" || true ) | crontab -
  echo "Off-site backups disabled (cron job removed)."
  exit 0
fi

DEST="${1:-}"; KEEP="${2:-14}"; HOUR="${3:-2}"
if [[ -z "$DEST" ]]; then
  echo "Usage: sudo bash offsite-enable.sh <gs://bucket | s3://bucket | rclone-remote:path> [keep] [hour]"
  echo "       sudo bash offsite-enable.sh --disable"
  exit 1
fi

echo "==> Installing off-site backup script to $SCRIPT"
if [[ -f "$(dirname "$0")/offsite-backup.sh" ]]; then
  install -m 0755 "$(dirname "$0")/offsite-backup.sh" "$SCRIPT"
else
  curl -fsSL "$RAW" -o "$SCRIPT" && chmod 0755 "$SCRIPT"
fi

# Quick sanity check that the backend tool is available before scheduling.
case "$DEST" in
  gs://*) command -v gsutil >/dev/null || echo "WARNING: gsutil not found — install the Google Cloud SDK before the job runs." ;;
  s3://*) command -v aws    >/dev/null || echo "WARNING: aws cli not found — install it before the job runs." ;;
  *:*)    command -v rclone >/dev/null || echo "WARNING: rclone not found — install/configure it before the job runs." ;;
esac

LINE="30 ${HOUR} * * * /bin/bash ${SCRIPT} '${DEST}' ${KEEP} >> ${LOG} 2>&1 ${TAG}"
echo "==> Scheduling daily at ${HOUR}:30 -> $DEST (keep $KEEP)"
( crontab -l 2>/dev/null | grep -v "$TAG" || true; echo "$LINE" ) | crontab -

echo "==> Running one off-site copy now to verify..."
if /bin/bash "$SCRIPT" "$DEST" "$KEEP"; then
  echo "Off-site backups are ON. Daily at ${HOUR}:30, log: $LOG"
  [[ -s /etc/mdm-backup-password ]] || echo "The copies are not encrypted yet. To encrypt them: sudo bash $SCRIPT --set-password"
else
  echo "Scheduled, but the first copy failed — check the destination/credentials above, then it will retry on schedule."
fi
