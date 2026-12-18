#!/usr/bin/env bash
# WebApp MDM — restore a disaster-recovery package onto this server.
#
# Usage:
#   sudo bash restore.sh <path-to-mdm-backup-XXXXXXXX-XXXXXX.zip>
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
trap 'rm -rf "$WORK"' EXIT
echo "==> Unpacking $ZIP"
unzip -q "$ZIP" -d "$WORK"
[ -d "$WORK/data" ] || { echo "This does not look like an MDM backup (no data/ folder)."; exit 1; }

echo "==> Stopping mdm service"
systemctl stop mdm 2>/dev/null || true

if [ -d "$DATA" ]; then
  SAVE="${DATA}.before-restore.$(date +%Y%m%d-%H%M%S)"
  echo "==> Moving current data aside to $SAVE"
  mv "$DATA" "$SAVE"
fi
mkdir -p "$DATA"

echo "==> Restoring data directory"
cp -a "$WORK/data/." "$DATA/"

if [ -f "$WORK/config/appsettings.json" ]; then
  echo "==> Saving backed-up config to $APP/appsettings.restored.json (review, do not blindly overwrite)"
  cp -a "$WORK/config/appsettings.json" "$APP/appsettings.restored.json"
fi

echo "==> Fixing ownership"
chown -R www-data:www-data /opt/mdm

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
