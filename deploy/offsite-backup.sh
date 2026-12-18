#!/usr/bin/env bash
#
# Copy the newest MDM disaster-recovery package OFF the VM to Google Cloud
# Storage, so a lost/broken VM never takes the backups with it.
#
# It does NOT create a backup — the app's own scheduler (Disaster recovery
# page -> Automatic backups) writes packages to /opt/mdm/data/backups/.
# This script just ships the newest one off-box and keeps the last N remote.
#
# One-time setup:
#   1. Create a bucket (any region):   gsutil mb gs://primefixel-mdm-backups
#   2. Let the VM write to it: give the VM's service account the
#      "Storage Object Admin" role on that bucket (IAM), OR run `gcloud auth login`.
#      (GCP VMs already have gsutil + a service account; usually nothing to install.)
#
# Usage (as root / sudo):
#   sudo bash offsite-backup.sh gs://primefixel-mdm-backups
# Keep a different number of remote copies (default 14):
#   sudo bash offsite-backup.sh gs://primefixel-mdm-backups 30
#
# Run it on a schedule — e.g. daily at 02:30 — via cron (see the bottom of this file).
#
set -euo pipefail

BUCKET="${1:-}"
KEEP="${2:-14}"
BACKUPS=/opt/mdm/data/backups

if [[ -z "$BUCKET" ]]; then echo "Usage: sudo bash offsite-backup.sh gs://your-bucket [keep]"; exit 1; fi
command -v gsutil >/dev/null 2>&1 || { echo "gsutil not found. Install the Google Cloud SDK, or use rclone/aws s3 instead."; exit 1; }
[[ -d "$BACKUPS" ]] || { echo "No backups directory at $BACKUPS yet. Turn on Automatic backups in the console first, or create one."; exit 1; }

NEWEST="$(ls -1t "$BACKUPS"/*.zip 2>/dev/null | head -1 || true)"
[[ -n "$NEWEST" ]] || { echo "No .zip backups found in $BACKUPS. Create one from the Disaster recovery page first."; exit 1; }

echo "==> Uploading $(basename "$NEWEST") -> $BUCKET/"
gsutil cp "$NEWEST" "$BUCKET/"

echo "==> Keeping the newest $KEEP remote copies"
# List remote backups oldest-first, delete everything past the newest $KEEP.
mapfile -t REMOTE < <(gsutil ls "$BUCKET/mdm-backup-*.zip" 2>/dev/null | sort)
COUNT=${#REMOTE[@]}
if (( COUNT > KEEP )); then
  for ((i=0; i<COUNT-KEEP; i++)); do
    echo "    removing old ${REMOTE[$i]}"
    gsutil rm "${REMOTE[$i]}" || true
  done
fi

echo "Done. Off-site copy complete."

# ---------------------------------------------------------------------------
# To run this automatically every day at 02:30, add a root cron entry:
#
#   sudo crontab -e
#
# then add (one line), pointing at your bucket:
#
#   30 2 * * * /bin/bash /opt/mdm/offsite-backup.sh gs://primefixel-mdm-backups >> /var/log/mdm-offsite.log 2>&1
#
# (Copy this script to the VM first, e.g.:
#   sudo curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/offsite-backup.sh -o /opt/mdm/offsite-backup.sh )
# ---------------------------------------------------------------------------
