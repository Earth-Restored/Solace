#!/usr/bin/env bash
# Exports Solace < 1.0.0 SQLite databases and object store from Termux into
# solace-v0-backup.zip for import into the Solace Server Android app
# (Settings -> Data Migration -> Import < 1.0.0 Backup (.zip)).
#
# Usage:
#   bash export-termux-v0-backup.sh [path-to-old-solace-dir]

set -euo pipefail

PROOT_UBUNTU_SOLACE="${PREFIX:-/data/data/com.termux/files/usr}/var/lib/proot-distro/installed-rootfs/ubuntu/root/Solace"

if [ -n "${1:-}" ]; then
    SOLACE_DIR="$1"
elif [ -d "$PROOT_UBUNTU_SOLACE" ]; then
    SOLACE_DIR="$PROOT_UBUNTU_SOLACE"
elif [ -d "$HOME/Solace" ]; then
    SOLACE_DIR="$HOME/Solace"
else
    echo "Error: Solace directory not found at:" >&2
    echo "  - $PROOT_UBUNTU_SOLACE (Termux proot-distro Ubuntu)" >&2
    echo "  - $HOME/Solace" >&2
    echo "Pass the path explicitly: bash export-termux-v0-backup.sh /path/to/Solace" >&2
    exit 1
fi

EARTH_DB="$SOLACE_DIR/data/earth.db"
WEB_DB="$SOLACE_DIR/launcher/Data/app.db"

if [ ! -f "$EARTH_DB" ]; then
    echo "Error: Missing '$EARTH_DB'." >&2
    exit 1
fi

if [ ! -f "$WEB_DB" ]; then
    echo "Error: Missing '$WEB_DB'." >&2
    exit 1
fi

if ! command -v zip >/dev/null 2>&1; then
    echo "Error: 'zip' command not found. Install it in Termux with: pkg install -y zip" >&2
    exit 1
fi

if pgrep -f "Solace" >/dev/null 2>&1; then
    echo "Warning: Solace appears to be running. Stop the old server first so SQLite databases are consistent." >&2
fi

if [ -d "$HOME/storage/downloads" ] && [ -w "$HOME/storage/downloads" ]; then
    OUTPUT_ZIP="$HOME/storage/downloads/solace-v0-backup.zip"
elif [ -d "/sdcard/Download" ] && [ -w "/sdcard/Download" ]; then
    OUTPUT_ZIP="/sdcard/Download/solace-v0-backup.zip"
else
    OUTPUT_ZIP="$HOME/solace-v0-backup.zip"
    echo "Note: Downloads folder is not writable; run 'termux-setup-storage' to export directly to Downloads."
fi

ITEMS=(
    "data/earth.db"
    "launcher/Data/app.db"
)

for extra in "data/earth.db-wal" "data/earth.db-shm" "launcher/Data/app.db-wal" "launcher/Data/app.db-shm" "data/object_store"; do
    if [ -e "$SOLACE_DIR/$extra" ]; then
        ITEMS+=("$extra")
    fi
done

rm -f "$OUTPUT_ZIP"
echo "Exporting Solace < 1.0.0 data from '$SOLACE_DIR'..."
(
    cd "$SOLACE_DIR"
    zip -r "$OUTPUT_ZIP" "${ITEMS[@]}"
)

echo ""
echo "Backup exported to: $OUTPUT_ZIP"
echo "Open Solace Server --> Start Server --> Menu --> Settings --> Import < 1.0.0 Backup (.zip)."
