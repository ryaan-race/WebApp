#!/usr/bin/env bash
#
# Upgrade an already-deployed MDM server to the latest build, safely.
#
# What it does, in order:
#   1. Snapshots the current app binaries AND the database into
#      /opt/mdm/releases/<timestamp>/ (a rollback point).
#   2. Downloads the latest pre-built app tarball from GitHub.
#   3. Installs the .NET runtime the new build needs, if it is missing. Older
#      runtimes are kept so a rollback can still start the previous version.
#   4. Swaps it into place (your data in /opt/mdm/data is left untouched;
#      database migrations run automatically on startup).
#   5. Restarts the service and health-checks it.
#   6. If the new build fails to come up, AUTOMATICALLY ROLLS BACK to the
#      snapshot (binaries + database) and restarts the previous version.
#
# Your settings (appsettings.json) are carried over to the new build. The uploaded
# agent APK, logo, certificates and database live outside the app folder.
#
# Usage (as root / sudo):
#   sudo bash upgrade.sh
# Upgrade from a specific branch (default is the main project branch):
#   sudo bash upgrade.sh <branch>
#
# One-liner to fetch and run the latest upgrade script:
#   curl -fsSL https://raw.githubusercontent.com/ryaan-race/WebApp/claude/project-thread-5dggm7/deploy/upgrade.sh | sudo bash
#
set -euo pipefail

BRANCH="${1:-claude/project-thread-5dggm7}"
[[ "$BRANCH" == "--rollback" ]] && BRANCH="claude/project-thread-5dggm7"
RAW="https://raw.githubusercontent.com/ryaan-race/WebApp/$BRANCH"
APP=/opt/mdm/app
DATA=/opt/mdm/data
DOTNET=/opt/dotnet
RELEASES=/opt/mdm/releases
KEEP=5                              # how many rollback snapshots to retain
HEALTH="http://127.0.0.1:5000/api/health"
STAMP="$(date +%Y%m%d-%H%M%S)"
SNAP="$RELEASES/$STAMP"

if [[ $EUID -ne 0 ]]; then echo "Please run with sudo."; exit 1; fi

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

if [[ ! -d "$APP" ]]; then echo "No existing install at $APP. Use deploy/oracle-setup.sh for a first install."; exit 1; fi

# ---- Manual rollback mode:  sudo bash upgrade.sh --rollback  ----
if [[ "${1:-}" == "--rollback" ]]; then
  LATEST="$(ls -1dt "$RELEASES"/*/ 2>/dev/null | head -1 || true)"
  [[ -n "$LATEST" && -d "${LATEST}app" ]] || { echo "No rollback snapshot found in $RELEASES."; exit 1; }
  echo "==> Rolling back to snapshot: $LATEST"
  systemctl stop mdm || true
  rm -rf "$APP"; mkdir -p "$APP"
  cp -a "${LATEST}app/." "$APP/"
  if [[ -f "${LATEST}mdm.db" ]]; then rm -f "$DATA"/mdm.db "$DATA"/mdm.db-{wal,shm,journal}; cp "${LATEST}mdm.db" "$DATA/mdm.db"; fi
  own_files
  systemctl start mdm
  echo "   Done. Verify at your site, or check:  journalctl -u mdm -n 50 --no-pager"
  exit 0
fi

echo "==> [1/7] Snapshot current build + database -> $SNAP"
mkdir -p "$SNAP/app"; chmod 700 "$RELEASES"
cp -a "$APP/." "$SNAP/app/"
if [[ -f "$DATA/mdm.db" ]]; then
  # VACUUM INTO gives a consistent copy even while the service is running; fall back to cp.
  sqlite3 "$DATA/mdm.db" "VACUUM INTO '$SNAP/mdm.db'" 2>/dev/null || cp -a "$DATA/mdm.db" "$SNAP/mdm.db"
fi
echo "    snapshot saved."

echo "==> [2/7] Download latest app ($BRANCH)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
curl -fsSL "$RAW/deploy/mdm-app.tar.gz" -o "$TMP/mdm-app.tar.gz"
mkdir -p "$TMP/app"
tar xzf "$TMP/mdm-app.tar.gz" -C "$TMP/app"
[[ -f "$TMP/app/MdmServer.dll" ]] || { echo "Downloaded package looks wrong (no MdmServer.dll). Aborting, nothing changed."; exit 1; }

# Keep the nightly off-site copy script (if this server uses it) in step with the app.
if [[ -f /opt/mdm/offsite-backup.sh ]]; then
  curl -fsSL "$RAW/deploy/offsite-backup.sh" -o "$TMP/offsite-backup.sh" && bash -n "$TMP/offsite-backup.sh" \
    || { echo "Could not download the off-site backup script. Aborting, nothing changed."; exit 1; }
fi

echo "==> [3/7] Check the .NET runtime"
# The build says which ASP.NET Core version it targets, e.g. "10.0".
NEED="$(grep -A1 '"Microsoft.AspNetCore.App"' "$TMP/app/MdmServer.runtimeconfig.json" | sed -n 's/.*"version": *"\([0-9]*\.[0-9]*\).*/\1/p' || true)"
[[ -n "$NEED" ]] || { echo "Can't tell which .NET runtime this build needs. Aborting, nothing changed."; exit 1; }
have_runtime() { /usr/local/bin/dotnet --list-runtimes 2>/dev/null | grep "^Microsoft.AspNetCore.App ${NEED//./\\.}\." >/dev/null; }
if have_runtime; then
  echo "    ASP.NET Core $NEED is already installed. Checking for its latest security fixes..."
  # Never a reason to stop the upgrade: the installed version works.
  [[ -f "$DOTNET/dotnet" ]] && cp -p "$DOTNET/dotnet" "$TMP/dotnet.good" && cp -p "$DOTNET/dotnet" "$DOTNET/dotnet.new" && mv -f "$DOTNET/dotnet.new" "$DOTNET/dotnet" || true
  if curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$TMP/dotnet-install.sh" \
    && bash "$TMP/dotnet-install.sh" --channel "$NEED" --runtime aspnetcore --install-dir "$DOTNET" </dev/null >"$TMP/dotnet.log" 2>&1 \
    && have_runtime; then
    echo "    now using $(/usr/local/bin/dotnet --list-runtimes | grep "^Microsoft.AspNetCore.App ${NEED//./\\.}\." | tail -1 | cut -d' ' -f1,2)."
  else
    if [[ -f "$TMP/dotnet.good" ]]; then cp -p "$TMP/dotnet.good" "$DOTNET/dotnet.new" && mv -f "$DOTNET/dotnet.new" "$DOTNET/dotnet" || true; fi
    echo "    could not check for a newer runtime. Going on with the installed one."
  fi
else
  echo "    installing ASP.NET Core $NEED next to the current runtime..."
  # The running service holds $DOTNET/dotnet open, and Linux refuses to overwrite a running
  # program ("Text file busy"). Swap in an identical copy first so the installer can replace it.
  if [[ -f "$DOTNET/dotnet" ]]; then
    cp -p "$DOTNET/dotnet" "$DOTNET/dotnet.new" && mv -f "$DOTNET/dotnet.new" "$DOTNET/dotnet"
  fi
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$TMP/dotnet-install.sh" \
    && bash "$TMP/dotnet-install.sh" --channel "$NEED" --runtime aspnetcore --install-dir "$DOTNET" </dev/null \
    && ln -sf "$DOTNET/dotnet" /usr/local/bin/dotnet \
    && have_runtime \
    || { echo "Could not install the ASP.NET Core $NEED runtime. Aborting, the running version was not touched."; exit 1; }
fi

rollback() {
  echo
  echo "!! Upgrade failed — rolling back to the snapshot taken at $STAMP"
  systemctl stop mdm || true
  rm -rf "$APP"; mkdir -p "$APP"
  cp -a "$SNAP/app/." "$APP/"
  if [[ -f "$SNAP/mdm.db" ]]; then rm -f "$DATA"/mdm.db "$DATA"/mdm.db-{wal,shm,journal}; cp "$SNAP/mdm.db" "$DATA/mdm.db"; fi
  own_files
  systemctl start mdm || true
  echo "   Rolled back to the previous version. Snapshot kept at $SNAP"
  echo "   Check logs with:  journalctl -u mdm -n 50 --no-pager"
  exit 1
}

echo "==> [4/7] Swap in the new build"
systemctl stop mdm || true
rm -rf "$APP"; mkdir -p "$APP"
cp -a "$TMP/app/." "$APP/"
# Keep this server's own settings; the package only carries empty defaults.
if [[ -f "$SNAP/app/appsettings.json" ]]; then cp -a "$SNAP/app/appsettings.json" "$APP/appsettings.json"; fi
if [[ -f "$TMP/offsite-backup.sh" ]]; then install -m 0755 "$TMP/offsite-backup.sh" /opt/mdm/offsite-backup.sh; fi
own_files

echo "==> [5/7] Start the service"
systemctl start mdm

echo "==> [6/7] Health check"
ok=0
for i in $(seq 1 15); do
  sleep 2
  if curl -fsS "$HEALTH" >/dev/null 2>&1; then ok=1; break; fi
done
if [[ "$ok" -ne 1 ]]; then rollback; fi
systemctl is-active --quiet mdm || rollback
echo "    healthy."

# Let the app check the size of an upload before the web server stores it.
SITE=/etc/nginx/sites-available/mdm
if [[ -f "$SITE" ]] && ! grep -q proxy_request_buffering "$SITE" && grep -q client_max_body_size "$SITE"; then
  cp -p "$SITE" "$SITE.before-upgrade"
  sed -i '0,/client_max_body_size[^;]*;/s//&\n    proxy_request_buffering off;/' "$SITE"
  if nginx -t >/dev/null 2>&1 && systemctl reload nginx; then
    echo "    web server setting updated (uploads are checked before they are saved)."
  else
    cp -p "$SITE.before-upgrade" "$SITE"; echo "    web server setting not changed (its check failed)."
  fi
fi

echo "==> [7/7] Prune old snapshots (keep newest $KEEP)"
ls -1dt "$RELEASES"/*/ 2>/dev/null | tail -n +$((KEEP + 1)) | xargs -r rm -rf

echo
echo "============================================================"
echo " UPGRADE COMPLETE.  The new build is live and healthy."
echo " Rollback point kept at: $SNAP"
echo " To roll back manually:"
echo "   curl -fsSL $RAW/deploy/upgrade.sh | sudo bash -s -- --rollback"
echo "============================================================"
