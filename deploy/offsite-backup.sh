#!/usr/bin/env bash
#
# Copy the newest MDM disaster-recovery package OFF the VM to cloud storage, so a
# lost or broken VM never takes the backups with it.
#
# It does NOT create a backup — the app's own scheduler (Disaster recovery page ->
# Automatic backups) writes packages to /opt/mdm/data/backups/. This script ships
# the newest one off-box and keeps the last N remote copies.
#
# Supports three destinations (auto-detected from the prefix):
#   gs://bucket/path      Google Cloud Storage   (uses gsutil)
#   s3://bucket/path      Amazon S3 / compatible (uses aws cli)
#   remote:path           rclone remote          (uses rclone — Drive, B2, Azure, etc.)
#
# One-time setup examples:
#   GCS : gsutil mb gs://primefixel-mdm-backups   (GCP VMs already have gsutil + a
#         service account; grant it "Storage Object Admin" on the bucket in IAM)
#   S3  : aws configure   (or an instance role); bucket must already exist
#   rclone: rclone config  (set up a remote named e.g. "gdrive")
#
# Usage (as root / sudo):
#   sudo bash offsite-backup.sh gs://primefixel-mdm-backups
#   sudo bash offsite-backup.sh s3://primefixel-mdm-backups 30
#   sudo bash offsite-backup.sh gdrive:mdm-backups 14
#
# To run it automatically every day, use deploy/offsite-enable.sh (installs a cron job).
#
set -euo pipefail

DEST="${1:-}"
KEEP="${2:-14}"
BACKUPS="${MDM_BACKUP_DIR:-/opt/mdm/data/backups}"

if [[ -z "$DEST" ]]; then
  echo "Usage: sudo bash offsite-backup.sh <gs://bucket | s3://bucket | rclone-remote:path> [keep]"; exit 1
fi
[[ -d "$BACKUPS" ]] || { echo "No backups directory at $BACKUPS yet. Turn on Automatic backups in the console first, or create one."; exit 1; }

NEWEST="$(ls -1t "$BACKUPS"/*.zip 2>/dev/null | head -1 || true)"
[[ -n "$NEWEST" ]] || { echo "No .zip backups found in $BACKUPS. Create one from the Disaster recovery page first."; exit 1; }

# Pick a backend from the destination prefix.
case "$DEST" in
  gs://*)  BACKEND=gcs ;;
  s3://*)  BACKEND=s3 ;;
  *:*)     BACKEND=rclone ;;
  *) echo "Unrecognised destination '$DEST'. Use gs://..., s3://..., or an rclone remote like name:path."; exit 1 ;;
esac

need() { command -v "$1" >/dev/null 2>&1 || { echo "'$1' not found — needed for $BACKEND backups. Install it or choose another destination."; exit 1; }; }

DEST="${DEST%/}"
BASE="$(basename "$NEWEST")"
echo "==> Uploading $BASE -> $DEST/  (backend: $BACKEND)"

case "$BACKEND" in
  gcs)
    need gsutil
    gsutil cp "$NEWEST" "$DEST/"
    mapfile -t REMOTE < <(gsutil ls "$DEST/mdm-backup-*.zip" 2>/dev/null | sort)
    COUNT=${#REMOTE[@]}
    if (( COUNT > KEEP )); then for ((i=0;i<COUNT-KEEP;i++)); do echo "    removing old ${REMOTE[$i]}"; gsutil rm "${REMOTE[$i]}" || true; done; fi
    ;;
  s3)
    need aws
    aws s3 cp "$NEWEST" "$DEST/"
    mapfile -t REMOTE < <(aws s3 ls "$DEST/" | awk '/mdm-backup-.*\.zip/ {print $4}' | sort)
    COUNT=${#REMOTE[@]}
    if (( COUNT > KEEP )); then for ((i=0;i<COUNT-KEEP;i++)); do echo "    removing old ${REMOTE[$i]}"; aws s3 rm "$DEST/${REMOTE[$i]}" || true; done; fi
    ;;
  rclone)
    need rclone
    rclone copy "$NEWEST" "$DEST/"
    mapfile -t REMOTE < <(rclone lsf "$DEST/" 2>/dev/null | grep -E '^mdm-backup-.*\.zip$' | sort)
    COUNT=${#REMOTE[@]}
    if (( COUNT > KEEP )); then for ((i=0;i<COUNT-KEEP;i++)); do echo "    removing old ${REMOTE[$i]}"; rclone deletefile "$DEST/${REMOTE[$i]}" || true; done; fi
    ;;
esac

echo "Done. Off-site copy complete ($BASE, keeping newest $KEEP)."
