#!/usr/bin/env bash
# Publishes DUDE for one runtime and builds its packages into artifacts/packages.
#
#   packaging/build.sh <rid> [--version X.Y.Z] [--channel stable|preview] [--skip-publish]
#
#   linux-x64, linux-arm64  -> .tar.gz, .deb, .rpm, .pkg.tar.zst (Arch), .AppImage
#   win-x64, win-x86, win-arm64 -> .zip (install anywhere) and -portable.zip (settings next to dude.exe);
#                                  the Setup.exe installer is made by Velopack on Windows (see CI)
#   osx-x64, osx-arm64      -> DUDE.app in a .zip, plus a .dmg when hdiutil exists (macOS)
#
# Builds are self-contained (the .NET runtime is bundled) and ReadyToRun-compiled for fast start-up.
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$PWD"

RID="${1:?usage: packaging/build.sh <rid> [--version X.Y.Z] [--channel stable|preview] [--skip-publish]}"
shift
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
CHANNEL=stable
PUBLISH_STEP=1
while [[ $# -gt 0 ]]; do
  case "$1" in
    --version) VERSION="$2"; shift 2 ;;
    --channel) CHANNEL="$2"; shift 2 ;;
    --skip-publish) PUBLISH_STEP=0; shift ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
done

PY=$(command -v python3 || command -v python)   # Windows runners call it "python"

# Channels other than stable get their own package name, install folder and app id (side by side).
if [[ "$CHANNEL" == stable ]]; then
  PACKAGE=dude; APPID=io.github.diegostammer.Dude; NAME=DUDE
else
  Title=$(printf '%s' "$CHANNEL" | awk '{ print toupper(substr($0, 1, 1)) substr($0, 2) }')   # bash 3 on macOS has no ${x^}
  PACKAGE="dude-$CHANNEL"; APPID="io.github.diegostammer.Dude.$Title"; NAME="DUDE $Title"
fi

PUBLISH="$ROOT/artifacts/publish/$RID"
OUT="$ROOT/artifacts/packages"
STAGE="$ROOT/artifacts/stage/$RID"
mkdir -p "$OUT"
rm -rf "$STAGE" && mkdir -p "$STAGE"
BIN="$ROOT/.tools/bin"

if [[ $PUBLISH_STEP == 1 ]]; then
  echo "==> publish $RID ($CHANNEL $VERSION)"
  rm -rf "$PUBLISH"
  dotnet publish src/Dude.Desktop/Dude.Desktop.csproj -c Release -r "$RID" --self-contained \
    -p:PublishReadyToRun=true -p:Version="$VERSION" -p:DudeChannel="$CHANNEL" -o "$PUBLISH" -v q -nologo
  rm -f "$PUBLISH"/*.pdb
fi

render() { # render <template> <output>: replaces @VAR@ placeholders
  "$PY" - "$1" "$2" <<PY
import sys
text = open(sys.argv[1]).read()
for key, value in {"PACKAGE": "$PACKAGE", "APPID": "$APPID", "NAME": "$NAME", "VERSION": "$VERSION",
                   "PUBLISH": "$PUBLISH", "STAGE": "$STAGE", "ROOT": "$ROOT", "NFPM_ARCH": "${NFPM_ARCH:-}",
                   "BIN": "${DESKTOP_BIN:-}", "ICONS": """${ICONS:-}"""}.items():
    text = text.replace("@" + key + "@", value)
open(sys.argv[2], "w").write(text)
PY
}

case "$RID" in
  linux-*)
    [[ -x "$BIN/nfpm" && -x "$BIN/appimagetool" ]] || scripts/tools.sh
    ARCH=${RID#linux-}
    NFPM_ARCH=$([[ $ARCH == x64 ]] && echo amd64 || echo arm64)
    APPIMAGE_ARCH=$([[ $ARCH == x64 ]] && echo x86_64 || echo aarch64)

    echo "==> tar.gz"
    tar -C "$(dirname "$PUBLISH")" --transform "s,^$RID,$PACKAGE-$VERSION," -czf "$OUT/$PACKAGE-$VERSION-$RID.tar.gz" "$RID"

    echo "==> deb, rpm, Arch package"
    DESKTOP_BIN="/usr/bin/$PACKAGE" render packaging/linux/io.github.diegostammer.Dude.desktop "$STAGE/io.github.diegostammer.Dude.desktop"
    sed -i "s/^Name=DUDE$/Name=$NAME/" "$STAGE/io.github.diegostammer.Dude.desktop"
    ICONS=""
    for size in 16 24 32 48 64 128 256 512; do
      ICONS+="  - src: \"$ROOT/packaging/icons/dude-$size.png\""$'\n'"    dst: \"/usr/share/icons/hicolor/${size}x${size}/apps/$APPID.png\""$'\n'
    done
    NFPM_ARCH=$NFPM_ARCH ICONS="$ICONS" render packaging/linux/nfpm.yaml.in "$STAGE/nfpm.yaml"
    for packager in deb rpm archlinux; do
      "$BIN/nfpm" package --config "$STAGE/nfpm.yaml" --packager "$packager" --target "$OUT/" >/dev/null
    done

    echo "==> AppImage"
    APPDIR="$STAGE/AppDir"
    mkdir -p "$APPDIR/usr/lib" "$APPDIR/usr/share/metainfo" "$APPDIR/usr/share/applications"
    cp -a "$PUBLISH" "$APPDIR/usr/lib/dude"
    cp packaging/linux/AppRun "$APPDIR/AppRun"
    DESKTOP_BIN=dude render packaging/linux/io.github.diegostammer.Dude.desktop "$APPDIR/$APPID.desktop"
    sed -i "s/^Name=DUDE$/Name=$NAME/; s/^Icon=.*/Icon=$APPID/" "$APPDIR/$APPID.desktop"
    cp "$APPDIR/$APPID.desktop" "$APPDIR/usr/share/applications/"
    cp packaging/icons/dude-256.png "$APPDIR/$APPID.png"
    cp packaging/icons/dude-256.png "$APPDIR/.DirIcon"
    cp packaging/linux/io.github.diegostammer.Dude.metainfo.xml "$APPDIR/usr/share/metainfo/$APPID.appdata.xml"
    [[ $APPID == io.github.diegostammer.Dude ]] || sed -i "s/io.github.diegostammer.Dude/$APPID/g" "$APPDIR/usr/share/metainfo/$APPID.appdata.xml"
    ARCH=$APPIMAGE_ARCH APPIMAGE_EXTRACT_AND_RUN=1 "$BIN/appimagetool" --no-appstream "$APPDIR" "$OUT/$NAME-$VERSION-$APPIMAGE_ARCH.AppImage" >/dev/null 2>&1
    mv "$OUT/$NAME-$VERSION-$APPIMAGE_ARCH.AppImage" "$OUT/$PACKAGE-$VERSION-$APPIMAGE_ARCH.AppImage" 2>/dev/null || true
    ;;

  win-*)
    echo "==> zip (installable) and portable zip"
    rm -f "$OUT/$PACKAGE-$VERSION-$RID.zip" "$OUT/$PACKAGE-$VERSION-$RID-portable.zip"
    (cd "$PUBLISH" && "$PY" -c "import shutil,sys; shutil.make_archive(sys.argv[1], 'zip', '.')" "$OUT/$PACKAGE-$VERSION-$RID")
    PORTABLE="$STAGE/portable"
    cp -a "$PUBLISH" "$PORTABLE"
    : > "$PORTABLE/dude.portable" # settings, logs and caches live in dude-data next to dude.exe
    (cd "$PORTABLE" && "$PY" -c "import shutil,sys; shutil.make_archive(sys.argv[1], 'zip', '.')" "$OUT/$PACKAGE-$VERSION-$RID-portable")
    ;;

  osx-*)
    echo "==> $NAME.app"
    APP="$STAGE/$NAME.app"
    mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
    cp -a "$PUBLISH/." "$APP/Contents/MacOS/"
    cp packaging/icons/dude.icns "$APP/Contents/Resources/dude.icns"
    render packaging/macos/Info.plist.in "$APP/Contents/Info.plist"
    (cd "$STAGE" && "$PY" - "$OUT/$PACKAGE-$VERSION-$RID.zip" "$NAME.app" <<'PY'
import os, sys, zipfile
# Keep the executable bits (shutil.make_archive drops them).
with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk(sys.argv[2]):
        for name in files:
            path = os.path.join(root, name)
            info = zipfile.ZipInfo.from_file(path)
            info.compress_type = zipfile.ZIP_DEFLATED
            with open(path, "rb") as f:
                z.writestr(info, f.read())
PY
    )
    if command -v hdiutil >/dev/null; then
      echo "==> dmg"
      # The image holds the app and a link to /Applications to drag it onto. Both go in one folder: a
      # -srcfolder that is itself the link would copy the whole /Applications folder into the image.
      DMG_ROOT="$STAGE/dmg"
      rm -rf "$DMG_ROOT" && mkdir -p "$DMG_ROOT"
      cp -a "$APP" "$DMG_ROOT/"
      ln -s /Applications "$DMG_ROOT/Applications"
      # hdiutil sometimes fails with "Resource busy" on build machines; try a few times.
      for attempt in 1 2 3; do
        hdiutil create -quiet -volname "$NAME" -srcfolder "$DMG_ROOT" -ov -format UDZO "$OUT/$PACKAGE-$VERSION-$RID.dmg" && break
        [ "$attempt" -lt 3 ] || exit 1
        sleep 5
      done
    fi
    ;;

  *) echo "unsupported runtime $RID" >&2; exit 2 ;;
esac

echo "==> packages for $RID:"
ls -1 "$OUT" | grep -E "($RID|_${NFPM_ARCH:-none}|${APPIMAGE_ARCH:-none})" || true
