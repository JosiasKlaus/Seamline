#!/bin/sh
# Installs Seamline for the current user (no root): the binary to ~/.local/bin,
# the desktop entry and icon to ~/.local/share, so it shows up in the GNOME app grid.
#
#   ./install.sh [path/to/seamline]   install (default: ./seamline next to this script)
#   ./install.sh --uninstall          remove everything installed here
set -eu

APP_ID=io.github.JosiasKlaus.Seamline
HERE=$(cd "$(dirname "$0")" && pwd)
BIN_DIR=${XDG_BIN_HOME:-$HOME/.local/bin}
DATA_DIR=${XDG_DATA_HOME:-$HOME/.local/share}
APPS_DIR=$DATA_DIR/applications
ICON_DIR=$DATA_DIR/icons/hicolor/scalable/apps

refresh() {
    command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$APPS_DIR" || true
    command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t "$DATA_DIR/icons/hicolor" || true
}

if [ "${1:-}" = "--uninstall" ]; then
    rm -f "$BIN_DIR/seamline" "$APPS_DIR/$APP_ID.desktop" "$ICON_DIR/$APP_ID.svg"
    refresh
    echo "Seamline uninstalled. (Settings remain in ${XDG_CONFIG_HOME:-$HOME/.config}/Seamline.)"
    exit 0
fi

BINARY=${1:-$HERE/seamline}
if [ ! -f "$BINARY" ]; then
    echo "Binary not found: $BINARY" >&2
    echo "Usage: $0 [path/to/seamline] | --uninstall" >&2
    exit 1
fi

mkdir -p "$BIN_DIR" "$APPS_DIR" "$ICON_DIR"
install -m 755 "$BINARY" "$BIN_DIR/seamline"
install -m 644 "$HERE/$APP_ID.svg" "$ICON_DIR/$APP_ID.svg"
# Absolute Exec path: ~/.local/bin is not on PATH for every session type.
sed "s|^Exec=seamline|Exec=$BIN_DIR/seamline|" "$HERE/$APP_ID.desktop" > "$APPS_DIR/$APP_ID.desktop"
chmod 644 "$APPS_DIR/$APP_ID.desktop"
refresh
echo "Seamline installed to $BIN_DIR/seamline — find it as \"Seamline\" in the app grid."
