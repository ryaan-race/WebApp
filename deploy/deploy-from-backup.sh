#!/usr/bin/env bash
#
# WebApp MDM — stand up the ENTIRE console on a fresh Ubuntu server from a
# disaster-recovery package, using only what is inside the package.
#
# This is the turnkey "move to another server" path. Unzip a package, then run
# this script from the unzipped folder. It installs the .NET runtime, lays down
# the app (from the bundled app/ folder if present, otherwise downloads it),
# creates the systemd service + nginx reverse proxy + firewall rules, restores
# your data and config, and gets a free HTTPS certificate.
#
# Usage (as root / sudo), from the unzipped backup folder:
#   sudo bash deploy/deploy-from-backup.sh <domain> <email-for-ssl>
# Example:
#   sudo bash deploy/deploy-from-backup.sh mdm.primefixel.com you@example.com
#
# PREREQUISITES:
#   1. Ports 80 and 443 reachable from the internet.
#   2. <domain> already points at this server's public IP (A record), or the
#      SSL step is skipped and you finish it later with certbot.
#
set -euo pipefail

DOMAIN="${1:-}"
EMAIL="${2:-}"
APP=/opt/mdm/app
DATA=/opt/mdm/data
DOTNET=/opt/dotnet
BRANCH="claude/project-thread-5dggm7"
RAW="https://raw.githubusercontent.com/ryaan-race/WebApp/$BRANCH"

if [[ $EUID -ne 0 ]]; then echo "Please run with sudo."; exit 1; fi
if [[ -z "$DOMAIN" || -z "$EMAIL" ]]; then
  echo "Usage: sudo bash deploy/deploy-from-backup.sh <domain> <email-for-ssl>"; exit 1
fi

# Find the package root (the folder that holds data/ and config/), relative to this script.
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PKG="$(cd "$HERE/.." && pwd)"
[ -d "$PKG/data" ] || { echo "Can't find the package's data/ folder next to deploy/. Run this from the unzipped backup."; exit 1; }

echo "==> [1/9] System packages"
export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y curl ca-certificates nginx iptables-persistent certbot python3-certbot-nginx unzip tar
apt-get clean

echo "==> [2/9] Swap (safety on 1 GB servers)"
if [[ ! -f /swapfile ]]; then
  fallocate -l 1G /swapfile || dd if=/dev/zero of=/swapfile bs=1M count=1024
  chmod 600 /swapfile; mkswap /swapfile; swapon /swapfile
  grep -q '/swapfile' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab
fi

echo "==> [3/9] .NET 10 ASP.NET Core runtime"
if ! "$DOTNET/dotnet" --list-runtimes 2>/dev/null | grep '^Microsoft.AspNetCore.App 10\.' >/dev/null; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 10.0 --runtime aspnetcore --install-dir "$DOTNET"
  rm -f /tmp/dotnet-install.sh
fi
ln -sf "$DOTNET/dotnet" /usr/local/bin/dotnet
export DOTNET_CLI_TELEMETRY_OPTOUT=1

echo "==> [4/9] Install the app"
rm -rf "$APP"; mkdir -p "$APP" "$DATA"
if [[ -d "$PKG/app" ]]; then
  echo "    using the app bundled in this package"
  cp -a "$PKG/app/." "$APP/"
elif [[ -f "$PKG/app/mdm-app.tar.gz" ]]; then
  tar xzf "$PKG/app/mdm-app.tar.gz" -C "$APP"
else
  echo "    no app bundled — downloading the pre-built app from GitHub"
  curl -fsSL "$RAW/deploy/mdm-app.tar.gz" -o /tmp/mdm-app.tar.gz
  tar xzf /tmp/mdm-app.tar.gz -C "$APP"; rm -f /tmp/mdm-app.tar.gz
fi

echo "==> [5/9] Restore data + config"
cp -a "$PKG/data/." "$DATA/"
if [[ -f "$PKG/config/appsettings.json" ]]; then
  cp -a "$PKG/config/appsettings.json" "$APP/appsettings.json"
fi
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

echo "==> [6/9] systemd service"
cat >/etc/systemd/system/mdm.service <<EOF
[Unit]
Description=MDM Server
After=network.target
[Service]
WorkingDirectory=$APP
ExecStart=/usr/local/bin/dotnet $APP/MdmServer.dll
Restart=always
RestartSec=5
User=www-data
Environment=ASPNETCORE_URLS=http://127.0.0.1:5000
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=DOTNET_CLI_HOME=/tmp
Environment=Mdm__DataDirectory=$DATA
[Install]
WantedBy=multi-user.target
EOF
systemctl daemon-reload
systemctl enable mdm
systemctl restart mdm
sleep 4
systemctl is-active --quiet mdm && echo "    service running" || { journalctl -u mdm -n 30 --no-pager; exit 1; }

echo "==> [7/9] nginx reverse proxy"
cat >/etc/nginx/sites-available/mdm <<EOF
server {
    listen 80;
    server_name $DOMAIN;
    client_max_body_size 512m;
    proxy_request_buffering off;   # the app refuses big uploads itself, before they reach the disk
    location /api/live {
        proxy_pass http://127.0.0.1:5000;
        proxy_http_version 1.1;
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_buffering off;
        proxy_cache off;
        proxy_read_timeout 3600s;
    }
    location / {
        proxy_pass http://127.0.0.1:5000;
        proxy_http_version 1.1;
        proxy_set_header Host \$host;
        proxy_set_header X-Real-IP \$remote_addr;
        proxy_set_header X-Forwarded-For \$proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto \$scheme;
        proxy_read_timeout 3600s;
    }
}
EOF
ln -sf /etc/nginx/sites-available/mdm /etc/nginx/sites-enabled/mdm
rm -f /etc/nginx/sites-enabled/default
nginx -t && systemctl reload nginx

echo "==> [8/9] Firewall (open 80 + 443)"
iptables -C INPUT -p tcp --dport 80  -j ACCEPT 2>/dev/null || iptables -I INPUT -p tcp --dport 80  -j ACCEPT
iptables -C INPUT -p tcp --dport 443 -j ACCEPT 2>/dev/null || iptables -I INPUT -p tcp --dport 443 -j ACCEPT
netfilter-persistent save || true

echo "==> [9/9] HTTPS certificate (Let's Encrypt)"
if certbot --nginx -d "$DOMAIN" --non-interactive --agree-tos -m "$EMAIL" --redirect; then
  echo
  echo "============================================================"
  echo " DONE.  Open:  https://$DOMAIN"
  echo " Everything was restored from the package: devices, policies,"
  echo " users, settings and uploads. Enrolled phones keep working as"
  echo " soon as $DOMAIN points at this server — no re-enrollment."
  echo " If you use a NEW domain, set Settings -> Public base URL to it."
  echo "============================================================"
else
  echo
  echo "!! HTTPS step skipped/failed — usually DNS for $DOMAIN isn't"
  echo "   pointing here yet, or ports 80/443 aren't open."
  echo "   The site already works on http. Finish later with:"
  echo "     sudo certbot --nginx -d $DOMAIN --agree-tos -m $EMAIL --redirect"
fi
