#!/usr/bin/env bash
#
# One-shot deploy of the MDM server on a fresh Ubuntu 22.04 VM
# (built for Oracle Cloud "Always Free", works on any Ubuntu 22.04 host).
#
# It installs .NET 8, builds the app from the public repo, runs it as a
# systemd service behind nginx, opens the firewall, and gets a free
# auto-renewing Let's Encrypt HTTPS certificate.
#
# Usage (as root / sudo):
#   sudo bash oracle-setup.sh <domain> <email-for-ssl>
# Example:
#   sudo bash oracle-setup.sh mdm.primefixel.com you@example.com
#
# PREREQUISITES before running:
#   1. The VM's public IP is reachable on ports 80 and 443
#      (open them in the Oracle VCN Security List / ingress rules).
#   2. <domain> already points at this VM's public IP (A record in cPanel),
#      otherwise the SSL step will fail — re-run `certbot` after DNS propagates.
#
set -euo pipefail

DOMAIN="${1:-mdm.primefixel.com}"
EMAIL="${2:-}"
BRANCH="claude/project-thread-5dggm7"
REPO="https://github.com/ryaan-race/WebApp.git"
SRC=/opt/mdm/src
APP=/opt/mdm/app
DATA=/opt/mdm/data
DOTNET=/opt/dotnet

if [[ $EUID -ne 0 ]]; then echo "Please run with sudo."; exit 1; fi
if [[ -z "$EMAIL" ]]; then echo "Usage: sudo bash oracle-setup.sh <domain> <email-for-ssl>"; exit 1; fi

echo "==> [1/9] System packages"
export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y git nginx curl ca-certificates iptables-persistent certbot python3-certbot-nginx

echo "==> [2/9] Swap (safety on 1 GB VMs)"
if [[ ! -f /swapfile ]]; then
  fallocate -l 2G /swapfile || dd if=/dev/zero of=/swapfile bs=1M count=2048
  chmod 600 /swapfile; mkswap /swapfile; swapon /swapfile
  grep -q '/swapfile' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab
fi

echo "==> [3/9] .NET 8 SDK (architecture-aware)"
if [[ ! -x "$DOTNET/dotnet" ]]; then
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
  bash /tmp/dotnet-install.sh --channel 8.0 --install-dir "$DOTNET"
fi
ln -sf "$DOTNET/dotnet" /usr/local/bin/dotnet
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_HOME=/tmp

echo "==> [4/9] Get the source"
if [[ -d "$SRC/.git" ]]; then git -C "$SRC" fetch --depth 1 origin "$BRANCH" && git -C "$SRC" reset --hard FETCH_HEAD
else rm -rf "$SRC"; git clone --depth 1 -b "$BRANCH" "$REPO" "$SRC"; fi

echo "==> [5/9] Build & publish"
rm -rf "$APP"; mkdir -p "$APP" "$DATA"
dotnet publish "$SRC/server/MdmServer/MdmServer.csproj" -c Release -o "$APP" /p:UseAppHost=false
chown -R www-data:www-data /opt/mdm

echo "==> [6/9] systemd service (Kestrel on 127.0.0.1:5000)"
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
systemctl enable --now mdm
sleep 3
systemctl is-active --quiet mdm && echo "    service running" || { journalctl -u mdm -n 30 --no-pager; exit 1; }

echo "==> [7/9] nginx reverse proxy"
cat >/etc/nginx/sites-available/mdm <<EOF
server {
    listen 80;
    server_name $DOMAIN;
    client_max_body_size 512m;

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

echo "==> [8/9] Firewall (open 80 + 443 at the OS level)"
iptables -C INPUT -p tcp --dport 80  -j ACCEPT 2>/dev/null || iptables -I INPUT -p tcp --dport 80  -j ACCEPT
iptables -C INPUT -p tcp --dport 443 -j ACCEPT 2>/dev/null || iptables -I INPUT -p tcp --dport 443 -j ACCEPT
netfilter-persistent save || true

echo "==> [9/9] HTTPS certificate (Let's Encrypt)"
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
  echo "   isn't pointing at this VM yet, or ports 80/443 aren't open"
  echo "   in the Oracle Security List. The site already works on http."
  echo "   Once DNS + ingress are set, finish with:"
  echo "       sudo certbot --nginx -d $DOMAIN --agree-tos -m $EMAIL --redirect"
fi
