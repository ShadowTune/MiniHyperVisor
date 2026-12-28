#!/usr/bin/env bash
# Creates and starts a VM called "hello". Run from the project folder after building.
# Needs nasm, qemu-utils and virsh.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

nasm -f bin "$here/hello.asm" -o "$work/hello.img"
truncate -s 1M "$work/hello.img"   # the BIOS cannot boot a one-sector disk
qemu-img convert -f raw -O qcow2 "$work/hello.img" "$work/hello.qcow2"
"$here/../../build/mh-agent" create hello --memory 128 --disk 1
virsh -c qemu:///system vol-upload --pool default hello.qcow2 "$work/hello.qcow2"
"$here/../../build/mh-agent" start hello
echo "Started. Remove it with: mh-agent stop hello --force; mh-agent delete hello --yes --delete-disk"
