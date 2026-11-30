#!/usr/bin/env bash
# Bibi PBA – QEMU/OVMF-Integrationstests. Aufruf: tests/run-qemu.sh [Ausgabeverzeichnis für Bildschirmfotos]
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
make -C "$HERE/.." -s all
exec python3 -u "$HERE/qemu_tests.py" "$HERE/../build/BibiPBA.efi" "$HERE/../build/bootmgfw-test.efi" "${1:-$HERE/../build/shots}"
