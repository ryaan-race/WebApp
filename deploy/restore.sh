#!/usr/bin/env bash
# WebApp MDM — restore a disaster-recovery package onto this server.
#
# Usage:
#   sudo bash restore.sh <path-to-mdm-backup-XXXXXXXX-XXXXXX.zip>
#   sudo bash restore.sh <...>.zip.enc     (encrypted off-site copy: asks for the backup password)
#
# Run deploy/oracle-setup.sh FIRST so the app, service and nginx exist, then run this.
# It stops the service, replaces /opt/mdm/data with the backup's data, saves the
# backed-up config to /opt/mdm/app/appsettings.restored.json for you to review, and restarts.
set -euo pipefail

APP=/opt/mdm/app
DATA=/opt/mdm/data
ZIP="${1:-}"

[ -n "$ZIP" ] || { echo "Usage: sudo bash restore.sh <backup.zip>"; exit 1; }
[ -f "$ZIP" ] || { echo "Backup file not found: $ZIP"; exit 1; }
[ "$(id -u)" = "0" ] || { echo "Please run with sudo."; exit 1; }
command -v unzip >/dev/null || { echo "Installing unzip..."; apt-get update -qq && apt-get install -y -qq unzip; }

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK" "$WORK.zip"' EXIT
if [[ "$ZIP" == *.enc ]]; then
  read -rsp "Backup password: " PASS </dev/tty; echo
  umask 077
  openssl enc -d -aes-256-cbc -pbkdf2 -iter 600000 -in "$ZIP" -out "$WORK.zip" -pass fd:3 3<<<"$PASS" 2>/dev/null \
    && unzip -tq "$WORK.zip" >/dev/null 2>&1 \
    || { echo "Could not open $ZIP. Wrong password, or a damaged file. Nothing was changed."; exit 1; }
  ZIP="$WORK.zip"; umask 022
fi
echo "==> Unpacking $ZIP"
unzip -q "$ZIP" -d "$WORK"
[ -d "$WORK/data" ] || { echo "This does not look like an MDM backup (no data/ folder)."; exit 1; }

echo "==> Stopping mdm service"
systemctl stop mdm 2>/dev/null || true

if [ -d "$DATA" ]; then
  SAVE="${DATA}.before-restore.$(date +%Y%m%d-%H%M%S)"
  echo "==> Moving current data aside to $SAVE"
  mv "$DATA" "$SAVE"; chown root:root "$SAVE"; chmod 700 "$SAVE"
fi
mkdir -p "$DATA"

echo "==> Restoring data directory"
cp -a "$WORK/data/." "$DATA/"

if [ -f "$WORK/config/appsettings.json" ]; then
  echo "==> Saving backed-up config to $APP/appsettings.restored.json (review, do not blindly overwrite)"
  cp -a "$WORK/config/appsettings.json" "$APP/appsettings.restored.json"
fi

echo "==> Fixing ownership"
# The service account may write to the data folder only. Programs and scripts belong to root, because
# root runs some of them (the nightly off-site copy) and a break-in to the site must not reach those.
own_files() {
  chown root:root /opt/mdm && chmod 755 /opt/mdm
  find /opt/mdm -mindepth 1 -maxdepth 1 ! -path "$DATA" -exec chown -R root:root {} +
  chmod -R u+rwX,go+rX,go-w "$APP"
  if [[ -f "$APP/appsettings.json" ]]; then chown root:www-data "$APP/appsettings.json"; chmod 640 "$APP/appsettings.json"; fi
  if [[ -d /opt/mdm/releases ]]; then chmod 700 /opt/mdm/releases; fi
  if [[ -f /opt/mdm/offsite-backup.sh ]]; then chmod 755 /opt/mdm/offsite-backup.sh; fi
  chown -R www-data:www-data "$DATA" && chmod 750 "$DATA"
}
own_files
if [[ -f "$APP/appsettings.restored.json" ]]; then chmod 600 "$APP/appsettings.restored.json"; fi

echo "==> Starting mdm service"
systemctl start mdm
sleep 2
if systemctl is-active --quiet mdm; then
  echo "    service running"
else
  echo "    service did NOT start — recent logs:"; journalctl -u mdm -n 30 --no-pager; exit 1
fi

echo
echo "Restore complete. Next:"
echo "  1. Point your domain's DNS A record at this server's IP."
echo "  2. Re-issue HTTPS (DNS must resolve here first):"
echo "       sudo certbot --nginx -d <your-domain> --agree-tos -m <your-email> --redirect"
echo "  3. Sign in and confirm devices, policies and settings are present."
echo "  If you changed the DB provider or SSO/SMTP config, merge $APP/appsettings.restored.json"
echo "  into $APP/appsettings.json and run: sudo systemctl restart mdm"
