#!/usr/bin/env bash
# One-time setup of the Allstats EC2 instance (Docs/AWS.md), Ubuntu 24.04. The instance's user data runs it as root on
# the first boot; it is safe to run again. It never formats a disk that already has a file system.
set -euo pipefail

if [ "$(id -u)" -ne 0 ]; then
  echo "Run as root." >&2
  exit 1
fi

BASE=/opt/allstats
SRC="$BASE/src"
CONFIG="$BASE/config"
DATA=/data
LABEL=allstats-data
export DEBIAN_FRONTEND=noninteractive

# --- Data volume: the disk that is not the root disk (CloudFormation attaches it a little after the boot) ---
root_disk() {
  local source
  source=$(findmnt -no SOURCE /)
  lsblk -no PKNAME "$source" | head -n1
}

find_data_disk() {
  local root name
  root=$(root_disk)
  for name in $(lsblk -dno NAME,TYPE | awk '$2 == "disk" { print $1 }'); do
    if [ "$name" != "$root" ]; then
      echo "/dev/$name"
      return 0
    fi
  done
  return 1
}

if ! findmnt -n "$DATA" >/dev/null; then
  disk=""
  for _ in $(seq 1 60); do
    if disk=$(find_data_disk); then
      break
    fi
    sleep 5
  done
  if [ -z "$disk" ]; then
    echo "The data volume did not show up." >&2
    exit 1
  fi
  if ! blkid "$disk" >/dev/null 2>&1; then
    mkfs.ext4 -q -L "$LABEL" "$disk"
  fi
  mkdir -p "$DATA"
  if ! grep -q "LABEL=$LABEL" /etc/fstab; then
    echo "LABEL=$LABEL $DATA ext4 defaults,nofail 0 2" >> /etc/fstab
  fi
  systemctl daemon-reload
  mount "$DATA"
fi

# --- Swap, so a .NET image build fits on a 2 GiB instance ---
if [ ! -f /swapfile ]; then
  fallocate -l 2G /swapfile
  chmod 600 /swapfile
  mkswap /swapfile >/dev/null
  echo "/swapfile none swap sw 0 0" >> /etc/fstab
fi
swapon --all

# --- Docker, on the root disk: only MongoDB's files go to the data volume (compose.cloud.yaml mounts $DATA/mongo) ---
# The data volume is the one with daily snapshots, so nothing else may live there: Docker keeps each container's
# settings, environment included (the data key, the MongoDB passwords), under its own data root.
install -d -m 700 "$DATA/mongo"
mkdir -p /etc/docker
cat > /etc/docker/daemon.json <<JSON
{
  "log-driver": "local",
  "log-opts": { "max-size": "10m", "max-file": "3" }
}
JSON
# Docker must never start while the data volume is missing: MongoDB would start over with an empty database on the
# root disk.
mkdir -p /etc/systemd/system/docker.service.d
cat > /etc/systemd/system/docker.service.d/allstats-data.conf <<UNIT
[Unit]
RequiresMountsFor=$DATA
UNIT
systemctl daemon-reload

apt-get update
apt-get install -y docker.io docker-compose-v2 docker-buildx curl ca-certificates python3
systemctl enable --now docker
systemctl restart docker

# --- Tailscale (official apt repository): the PC reaches MongoDB through it ---
if ! command -v tailscale >/dev/null; then
  codename=$(lsb_release -cs)
  curl -fsSL "https://pkgs.tailscale.com/stable/ubuntu/$codename.noarmor.gpg" -o /usr/share/keyrings/tailscale-archive-keyring.gpg
  curl -fsSL "https://pkgs.tailscale.com/stable/ubuntu/$codename.tailscale-keyring.list" -o /etc/apt/sources.list.d/tailscale.list
  apt-get update
  apt-get install -y tailscale
fi

# --- Configuration folder (outside the repository) and the allstats command ---
install -d -m 700 "$CONFIG"
if [ ! -f "$CONFIG/.env" ]; then
  install -m 600 "$SRC/deploy/aws/env.example" "$CONFIG/.env"
fi
ln -sf "$SRC/deploy/aws/allstats.sh" /usr/local/bin/allstats

echo "Allstats bootstrap done. Next steps: Docs/AWS.md."
