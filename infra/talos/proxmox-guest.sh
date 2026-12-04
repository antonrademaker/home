#!/usr/bin/env bash
# Run on the authorized Proxmox node. No implicit start, reset, resize, or delete.
set -euo pipefail
die() { printf '%s\n' "$*" >&2; exit 1; }
[[ $# == 11 ]] || die 'Usage: script inspect|create|verify ID NAME STORAGE ISO MEMORY_MIB CORES DISK_GIB BRIDGE OWNER ISO_SHA256'
action=$1 id=$2 name=$3 storage=$4 iso=$5 memory=$6 cores=$7 disk=$8 bridge=$9 owner=${10} checksum=${11}
[[ $action =~ ^(inspect|create|verify)$ ]] || die 'Invalid operation'
[[ $id =~ ^[1-9][0-9]{2,8}$ ]] || die 'Invalid guest ID'
[[ $name =~ ^[a-z][a-z0-9-]{0,62}$ && $storage =~ ^[a-zA-Z0-9_-]+$ && $bridge =~ ^[a-zA-Z0-9_-]+$ ]] || die 'Invalid identifier'
[[ $owner =~ ^[a-zA-Z0-9-]{8,64}$ && $checksum =~ ^[a-f0-9]{64}$ ]] || die 'Invalid ownership/checksum input'
[[ $iso =~ ^[a-zA-Z0-9_-]+:iso/[a-zA-Z0-9._-]+\.iso$ ]] || die 'Invalid ISO volume'
for value in "$memory" "$cores" "$disk"; do [[ $value =~ ^[1-9][0-9]{0,5}$ ]] || die 'Invalid resource allocation'; done
(( memory >= 4096 && cores >= 2 && disk >= 32 )) || die 'Allocation below control-plane baseline'
if config=$(qm config "$id" 2>/dev/null); then
  [[ $action != create ]] || die 'Guest ID occupied; use verify, never implicit overwrite'
  [[ $config == *"description: talos-owner-$owner"* && $config == *"name: $name"* ]] || die 'Guest ownership mismatch'
  printf '%s\n' "$config"
  qm status "$id"
  exit 0
fi
[[ $action != verify ]] || die 'Guest does not exist'
# Fail closed if management/storage commands cannot enumerate current state.
pvesh get /cluster/resources --type vm --output-format json > /dev/null
volumes=$(pvesm list "$storage" --vmid "$id")
[[ $(printf '%s\n' "$volumes" | awk 'NF { n++ } END { print n+0 }') == 1 ]] || die 'Guest ID has existing disks; inspect ownership manually'
image=$(pvesm path "$iso")
[[ -f $image ]] || die 'ISO missing'
printf '%s  %s\n' "$checksum" "$image" | sha256sum -c -
[[ $action == create ]] || { printf 'Preflight inputs valid; no guest created\n'; exit 0; }
qm create "$id" --name "$name" --description "talos-owner-$owner" \
  --ostype l26 --machine q35 --bios ovmf --cpu host --sockets 1 --cores "$cores" \
  --memory "$memory" --balloon 0 --hotplug disk,network,usb --numa 0 \
  --scsihw virtio-scsi-pci --scsi0 "$storage:$disk,discard=on,ssd=1,cache=writethrough" \
  --efidisk0 "$storage:0,efitype=4m,pre-enrolled-keys=0" \
  --ide2 "$iso,media=cdrom" --boot 'order=scsi0;ide2' \
  --net0 "virtio,bridge=$bridge" --serial0 socket --vga std --agent 0 --onboot 1
printf 'Guest created and left stopped; verify before first boot\n'
