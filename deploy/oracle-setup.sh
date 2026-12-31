#!/usr/bin/env bash
#
# One-shot deploy of the MDM server on a fresh Ubuntu 22.04 VM
# (works on Google Cloud, Oracle Cloud, or any Ubuntu 22.04 host).
#
# It installs the .NET 10 ASP.NET Core *runtime* (small), downloads a
# pre-built copy of the app (no building on the VM, so it works on tiny
# free-tier disks), runs it as a systemd service behind nginx, opens the
# firewall, and gets a free auto-renewing Let's Encrypt HTTPS certificate.
#
# Usage (as root / sudo):
#   sudo bash oracle-setup.sh <domain> <email-for-ssl>
# Example:
#   sudo bash oracle-setup.sh mdm.primefixel.com you@example.com
#
# PREREQUISITES before running:
#   1. Ports 80 and 443 reachable (on Google Cloud: tick "Allow HTTP/HTTPS"
#      on the VM; on Oracle: add ingress rules to the Security List).
#   2. <domain> already points at this VM's public IP (A record in cPanel),
#      otherwise the SSL step will fail — re-run `certbot` after DNS propagates.
#
set -euo pipefail

DOMAIN="${1:-mdm.primefixel.com}"
EMAIL="${2:-}"
BRANCH="claude/project-thread-5dggm7"
RAW="https://raw.githubusercontent.com/ryaan-race/WebApp/$BRANCH"
APP=/opt/mdm/app
DATA=/opt/mdm/data
DOTNET=/opt/dotnet

if [[ $EUID -ne 0 ]]; then echo "Please run with sudo."; exit 1; fi
if [[ -z "$EMAIL" ]]; then echo "Usage: sudo bash oracle-setup.sh <domain> <email-for-ssl>"; exit 1; fi

echo "==> [1/8] System packages"
export DEBIAN_FRONTEND=noninteractive
rm -rf /opt/dotnet/sdk /tmp/dotnet-install.sh   # clear any leftovers from a failed SDK attempt
apt-get update -y
apt-get install -y curl ca-certificates nginx iptables-persistent certbot python3-certbot-nginx
apt-get clean

echo "==> [2/8] Swap (safety on 1 GB VMs)"
if [[ ! -f /swapfile ]]; then
  fallocate -l 1G /swapfile || dd if=/dev/zero of=/swapfile bs=1M count=1024
  chmod 600 /swapfile; mkswap /swapfile; swapon /swapfile
  grep -q '/swapfile' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab
fi

echo "==> [3/8] .NET 10 ASP.NET Core runtime (small, no SDK)"
rm -rf "$DOTNET"
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --channel 10.0 --runtime aspnetcore --install-dir "$DOTNET"
ln -sf "$DOTNET/dotnet" /usr/local/bin/dotnet
export DOTNET_CLI_TELEMETRY_OPTOUT=1

echo "==> [4/8] Download the pre-built app"
# Re-running on an existing server keeps its settings file.
KEEP_SETTINGS=""
if [[ -f "$APP/appsettings.json" ]]; then KEEP_SETTINGS="$(mktemp)"; cp "$APP/appsettings.json" "$KEEP_SETTINGS"; fi
rm -rf "$APP"; mkdir -p "$APP" "$DATA"
curl -fsSL "$RAW/deploy/mdm-app.tar.gz" -o /tmp/mdm-app.tar.gz
tar xzf /tmp/mdm-app.tar.gz -C "$APP"
rm -f /tmp/mdm-app.tar.gz
if [[ -n "$KEEP_SETTINGS" ]]; then cp "$KEEP_SETTINGS" "$APP/appsettings.json"; rm -f "$KEEP_SETTINGS"; fi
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

echo "==> [5/8] systemd service (Kestrel on 127.0.0.1:5000)"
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
# restart (not just enable --now) so an already-running service picks up the new binary
systemctl restart mdm
sleep 4
systemctl is-active --quiet mdm && echo "    service running (restarted)" || { journalctl -u mdm -n 30 --no-pager; exit 1; }

echo "==> [6/8] nginx reverse proxy"
cat >/etc/nginx/sites-available/mdm <<EOF
server {
    listen 80;
    server_name $DOMAIN;
    client_max_body_size 512m;
    proxy_request_buffering off;   # the app refuses big uploads itself, before they reach the disk

    location /api/live {           # Server-Sent Events: no buffering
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

echo "==> [7/8] Firewall (open 80 + 443 at the OS level)"
iptables -C INPUT -p tcp --dport 80  -j ACCEPT 2>/dev/null || iptables -I INPUT -p tcp --dport 80  -j ACCEPT
iptables -C INPUT -p tcp --dport 443 -j ACCEPT 2>/dev/null || iptables -I INPUT -p tcp --dport 443 -j ACCEPT
netfilter-persistent save || true

echo "==> [8/8] HTTPS certificate (Let's Encrypt)"
if certbot --nginx -d "$DOMAIN" --non-interactive --agree-tos -m "$EMAIL" --redirect; then
  echo
  echo "============================================================"
  echo " DONE.  Open:  https://$DOMAIN"
  echo " Next: sign in / first-time setup, then Settings ->"
  echo "       Public base URL = https://$DOMAIN"
  echo "============================================================"
else
  echo
  echo "!! HTTPS step failed — almost always because DNS for $DOMAIN"
  echo "   isn't pointing at this VM yet, or ports 80/443 aren't open."
  echo "   The site already works on http. Once DNS + ports are set, finish with:"
  echo "       sudo certbot --nginx -d $DOMAIN --agree-tos -m $EMAIL --redirect"
fi
