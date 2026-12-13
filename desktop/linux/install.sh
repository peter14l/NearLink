#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

PREFIX="${PREFIX:-${HOME}/.local}"
BIN_DIR="${PREFIX}/bin"
APP_DIR="${PREFIX}/share/applications"
ICON_DIR="${PREFIX}/share/icons/hicolor/512x512/apps"

if [[ ! -f "${SCRIPT_DIR}/NearLink" ]]; then
    echo "Error: NearLink binary not found in ${SCRIPT_DIR}" >&2
    exit 1
fi

install -Dm755 "${SCRIPT_DIR}/NearLink" "${BIN_DIR}/NearLink"
ln -sf "${BIN_DIR}/NearLink" "${BIN_DIR}/nearlink"

if [[ -f "${SCRIPT_DIR}/app_icon.png" ]]; then
    install -Dm644 "${SCRIPT_DIR}/app_icon.png" "${ICON_DIR}/nearlink.png"
fi

if [[ -f "${SCRIPT_DIR}/nearlink.desktop" ]]; then
    mkdir -p "${APP_DIR}"
    sed "s|^Exec=.*|Exec=${BIN_DIR}/NearLink|" "${SCRIPT_DIR}/nearlink.desktop" > "${APP_DIR}/nearlink.desktop"
    chmod 644 "${APP_DIR}/nearlink.desktop"
fi

if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "${APP_DIR}" >/dev/null 2>&1 || true
fi

if command -v gtk-update-icon-cache >/dev/null 2>&1; then
    gtk-update-icon-cache -f -t "${PREFIX}/share/icons/hicolor" >/dev/null 2>&1 || true
fi

echo "NearLink installed to ${BIN_DIR}/NearLink"
echo "Launcher shortcut created at ${APP_DIR}/nearlink.desktop"
if [[ ":${PATH}:" != *":${BIN_DIR}:"* ]]; then
    echo "Note: ${BIN_DIR} is not in your PATH. Add it to launch 'nearlink' from a terminal."
fi
