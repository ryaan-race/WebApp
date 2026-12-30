#!/usr/bin/env bash
#
# Copy the newest MDM disaster-recovery package OFF the VM to cloud storage, so a
# lost or broken VM never takes the backups with it.
#
# It does NOT create a backup — the app's own scheduler (Disaster recovery page ->
# Automatic backups) writes packages to /opt/mdm/data/backups/. This script ships
# the newest ones off-box and keeps the last N remote copies:
#   - the newest regular package  -> <dest>/
#   - the newest FULL package     -> <dest>/full/   (self-contained, incl. app binary)
#
# Supports three destinations (auto-detected from the prefix):
#   gs://bucket/path      Google Cloud Storage   (uses gsutil)
#   s3://bucket/path      Amazon S3 / compatible (uses aws cli)
#   remote:path           rclone remote          (uses rclone — Drive, B2, Azure, etc.)
#
# Usage (as root / sudo):
#   sudo bash offsite-backup.sh drive:mdm-backups
#   sudo bash offsite-backup.sh gs://primefixel-mdm-backups 30
#
# Encrypt the copies (recommended: a package holds the database and the key to its secrets):
#   sudo bash /opt/mdm/offsite-backup.sh --set-password
# Every copy after that is encrypted and named .zip.enc. KEEP THE PASSWORD SOMEWHERE ELSE TOO: if the
# server is lost, nobody can open the copies without it. To open one by hand:
#   openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -in FILE.zip.enc -out FILE.zip
#
# The result of each run is written to /opt/mdm/offsite-status.json, which the console's health
# report reads. A newest package older than MDM_MAX_AGE_HOURS (default 48) counts as a failure.
#
# To run it automatically every day, use deploy/offsite-enable.sh (installs a cron job).
#
set -euo pipefail

PASSFILE="${MDM_BACKUP_PASSWORD_FILE:-/etc/mdm-backup-password}"
if [[ "${1:-}" == "--set-password" ]]; then
  [[ $EUID -eq 0 ]] || { echo "Please run with sudo."; exit 1; }
  read -rsp "New backup password (12 characters or more): " A </dev/tty; echo
  read -rsp "Type it again: " B </dev/tty; echo
  [[ "$A" == "$B" ]] || { echo "The two passwords differ. Nothing was changed."; exit 1; }
  (( ${#A} >= 12 )) || { echo "Too short. Nothing was changed."; exit 1; }
  ( umask 077; printf '%s\n' "$A" > "$PASSFILE" ); chmod 600 "$PASSFILE"
  echo "Off-site copies are encrypted from the next run."
  echo "Save this password outside this server NOW. Without it the copies cannot be opened."
  exit 0
fi

DEST="${1:-}"
KEEP="${2:-14}"
FULLKEEP="${3:-${MDM_FULL_KEEP:-8}}"
BACKUPS="${MDM_BACKUP_DIR:-/opt/mdm/data/backups}"
STATUS="${MDM_OFFSITE_STATUS:-/opt/mdm/offsite-status.json}"
MAXAGE="${MDM_MAX_AGE_HOURS:-48}"
WORK="$(mktemp -d)"
PROBLEM="The copy failed. See /var/log/mdm-offsite.log on the server."
ENCRYPT=false; [[ -s "$PASSFILE" ]] && ENCRYPT=true
finish() {
  local code=$? ok=true msg="Copied"
  rm -rf "$WORK"
  if (( code != 0 )); then ok=false; msg="$PROBLEM"; fi
  if [[ -d "$(dirname "$STATUS")" ]]; then
    printf '{"at":"%s","ok":%s,"encrypted":%s,"message":"%s"}\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$ok" "$ENCRYPT" "$msg" > "$STATUS" || true
    chmod 644 "$STATUS" 2>/dev/null || true
  fi
}

if [[ -z "$DEST" ]]; then
  echo "Usage: sudo bash offsite-backup.sh <gs://bucket | s3://bucket | rclone-remote:path> [keep] [fullkeep]"; exit 1
fi
trap finish EXIT
[[ -d "$BACKUPS" ]] || { echo "No backups directory at $BACKUPS yet. Turn on Automatic backups in the console first, or create one."; exit 1; }

# Pick a backend from the destination prefix.
case "$DEST" in
  gs://*)  BACKEND=gcs ;;
  s3://*)  BACKEND=s3 ;;
  *:*)     BACKEND=rclone ;;
  *) echo "Unrecognised destination '$DEST'. Use gs://..., s3://..., or an rclone remote like name:path."; exit 1 ;;
esac

need() { command -v "$1" >/dev/null 2>&1 || { echo "'$1' not found — needed for $BACKEND backups. Install it or choose another destination."; exit 1; }; }
case "$BACKEND" in gcs) need gsutil ;; s3) need aws ;; rclone) need rclone ;; esac

DEST="${DEST%/}"

# ship <file> <dest-dir>   — upload one file to a destination folder
ship() {
  local file="$1" dir="$2"
  if $ENCRYPT; then
    ( umask 077; openssl enc -aes-256-cbc -pbkdf2 -iter 600000 -salt -in "$1" -out "$WORK/$(basename "$1").enc" -pass "file:$PASSFILE" )
    file="$WORK/$(basename "$1").enc"
  fi
  case "$BACKEND" in
    gcs)    gsutil cp "$file" "$dir/" ;;
    s3)     aws s3 cp "$file" "$dir/" ;;
    rclone) rclone copy "$file" "$dir/" ;;
  esac
}

# prune <dest-dir> <keep> <glob>  — keep only the newest N matching files remotely
prune() {
  local dir="$1" keep="$2" glob="$3" names count i
  case "$BACKEND" in
    gcs)    mapfile -t names < <(gsutil ls "$dir/$glob" 2>/dev/null | sort) ;;
    s3)     mapfile -t names < <(aws s3 ls "$dir/" | awk -v g="$glob" '$4 ~ /^mdm-backup-.*\.zip(\.enc)?$/ {print $4}' | sort) ;;
    rclone) mapfile -t names < <(rclone lsf "$dir/" 2>/dev/null | grep -E '^mdm-backup-.*\.zip(\.enc)?$' | sort) ;;
  esac
  count=${#names[@]}
  (( count > keep )) || return 0
  for ((i=0; i<count-keep; i++)); do
    echo "    removing old ${names[$i]}"
    case "$BACKEND" in
      gcs)    gsutil rm "${names[$i]}" || true ;;
      s3)     aws s3 rm "$dir/${names[$i]}" || true ;;
      rclone) rclone deletefile "$dir/${names[$i]}" || true ;;
    esac
  done
}

# S3/rclone prune filter full vs regular by the glob in the name; gcs/s3 list returns full paths/names.
NEWEST_REGULAR="$(ls -1t "$BACKUPS"/mdm-backup-*.zip 2>/dev/null | grep -v 'mdm-backup-full-' | head -1 || true)"
NEWEST_FULL="$(ls -1t "$BACKUPS"/mdm-backup-full-*.zip 2>/dev/null | head -1 || true)"

if [[ -z "$NEWEST_REGULAR" && -z "$NEWEST_FULL" ]]; then
  echo "No .zip backups found in $BACKUPS. Create one from the Disaster recovery page first."; exit 1
fi

if [[ -n "$NEWEST_REGULAR" ]]; then
  echo "==> Regular: $(basename "$NEWEST_REGULAR") -> $DEST/  (backend: $BACKEND)"
  ship "$NEWEST_REGULAR" "$DEST"
  prune "$DEST" "$KEEP" 'mdm-backup-2*.zip*'
fi

if [[ -n "$NEWEST_FULL" ]]; then
  echo "==> Full package: $(basename "$NEWEST_FULL") -> $DEST/full/"
  ship "$NEWEST_FULL" "$DEST/full"
  prune "$DEST/full" "$FULLKEEP" 'mdm-backup-full-*.zip*'
fi

# Shipping the same old file every night looks like success, so say when no new one is being made.
NEWEST="$(ls -1t "$BACKUPS"/mdm-backup-*.zip | head -1)"
AGE=$(( ($(date +%s) - $(stat -c %Y "$NEWEST")) / 3600 ))
if (( AGE > MAXAGE )); then
  PROBLEM="The newest backup is $AGE hours old. Check Automatic backups on the Disaster recovery page."
  echo "!! $PROBLEM"; exit 1
fi

$ENCRYPT || echo "NOTE: these copies are NOT encrypted. To encrypt them: sudo bash /opt/mdm/offsite-backup.sh --set-password"
echo "Done. Off-site copy complete (regular keep $KEEP, full keep $FULLKEEP)."
