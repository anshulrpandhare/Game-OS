#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if ! command -v mcs >/dev/null 2>&1; then
  echo "Error: Mono C# compiler (mcs) not found. Install with: sudo apt-get install -y mono-complete zip" >&2
  exit 1
fi
if ! command -v mono >/dev/null 2>&1; then
  echo "Error: mono runtime not found." >&2
  exit 1
fi

WV_CORE="$ROOT/lib/webview2/lib/net462/Microsoft.Web.WebView2.Core.dll"
WV_WINFORMS="$ROOT/lib/webview2/lib/net462/Microsoft.Web.WebView2.WinForms.dll"
WV_NATIVE="$ROOT/lib/webview2/runtimes/win-x64/native/WebView2Loader.dll"

DIST_DIR="$ROOT/dist"
APP_OUT="$DIST_DIR/GameOS"
TEST_OUT="$DIST_DIR/tests"
STAGE_DIR="$DIST_DIR/_stage"
ICO_FILE="$ROOT/assets/GameOS.ico"

mkdir -p "$APP_OUT" "$TEST_OUT"

echo "[1/4] Compiling GameOS.Core.dll (Mono)..."
CORE_DLL="$APP_OUT/GameOS.Core.dll"
mcs -nologo -target:library -platform:x64 -optimize+ -langversion:5 \
  -out:"$CORE_DLL" \
  -r:System.dll \
  -r:System.Core.dll \
  -r:System.Drawing.dll \
  -r:System.Management.dll \
  -r:System.Web.Extensions.dll \
  "$ROOT/src/PlayniteCompat/PlayniteSDKModels.cs" \
  "$ROOT/src/Core/PortablePaths.cs" \
  "$ROOT/src/Core/JsonHelper.cs" \
  "$ROOT/src/Core/ConfigModels.cs" \
  "$ROOT/src/Core/LibraryDatabase.cs" \
  "$ROOT/src/Core/GameScannerEngine.cs" \
  "$ROOT/src/Core/IconAndMetadataService.cs" \
  "$ROOT/src/Core/ProcessTracker.cs" \
  "$ROOT/src/Core/GameUninstaller.cs" \
  "$ROOT/src/Core/XInputControllerService.cs"

echo "[2/4] Cross-compiling GameOS.exe (Mono + WebView2 managed refs)..."
cp -f "$WV_CORE" "$WV_WINFORMS" "$WV_NATIVE" "$APP_OUT/"
printf "PORTABLE=1\n" > "$APP_OUT/portable.cfg"

APP_EXE="$APP_OUT/GameOS.exe"
mcs -nologo -target:winexe -platform:x64 -optimize+ -langversion:5 \
  -win32icon:"$ICO_FILE" \
  -out:"$APP_EXE" \
  -r:System.dll \
  -r:System.Core.dll \
  -r:System.Drawing.dll \
  -r:System.Windows.Forms.dll \
  -r:System.Web.Extensions.dll \
  -r:"$CORE_DLL" \
  -r:"$WV_CORE" \
  -r:"$WV_WINFORMS" \
  -resource:"$ROOT/src/App/UI/index.html,UI.index.html" \
  -resource:"$ROOT/src/App/UI/styles.css,UI.styles.css" \
  -resource:"$ROOT/src/App/UI/app.js,UI.app.js" \
  -resource:"$ICO_FILE,UI.favicon.ico" \
  -resource:"$CORE_DLL,GameOS.Core.dll" \
  -resource:"$WV_CORE,Microsoft.Web.WebView2.Core.dll" \
  -resource:"$WV_WINFORMS,Microsoft.Web.WebView2.WinForms.dll" \
  -resource:"$WV_NATIVE,WebView2Loader.dll" \
  "$ROOT/src/App/WebBridge.cs" \
  "$ROOT/src/App/MainForm.cs" \
  "$ROOT/src/App/Program.cs"

echo "[3/4] Packaging GameOS-Installer.exe (Mono)..."
rm -rf "$STAGE_DIR" "$DIST_DIR/payload.zip"
mkdir -p "$STAGE_DIR"
cp -f "$APP_OUT"/*.exe "$APP_OUT"/*.dll "$APP_OUT/portable.cfg" "$STAGE_DIR/"
(cd "$STAGE_DIR" && zip -q -r "$DIST_DIR/payload.zip" .)
rm -rf "$STAGE_DIR"

INSTALLER_EXE="$DIST_DIR/GameOS-Installer.exe"
mcs -nologo -target:winexe -platform:anycpu -optimize+ -langversion:5 \
  -win32icon:"$ICO_FILE" \
  -out:"$INSTALLER_EXE" \
  -r:System.dll \
  -r:System.Core.dll \
  -r:System.Drawing.dll \
  -r:System.Windows.Forms.dll \
  -r:System.IO.Compression.dll \
  -r:System.IO.Compression.FileSystem.dll \
  -resource:"$DIST_DIR/payload.zip,payload.zip" \
  "$ROOT/src/Installer/InstallerProgram.cs"
rm -f "$DIST_DIR/payload.zip"

echo "[4/4] Compiling & Running GameOS.Tests.exe (Mono)..."
cp -f "$CORE_DLL" "$TEST_OUT/"
TEST_EXE="$TEST_OUT/GameOS.Tests.exe"
mcs -nologo -target:exe -platform:x64 -optimize+ -langversion:5 \
  -out:"$TEST_EXE" \
  -r:System.dll \
  -r:System.Core.dll \
  -r:System.Web.Extensions.dll \
  -r:"$CORE_DLL" \
  "$ROOT/tests/GameOSTests.cs"

mono "$TEST_EXE"

echo ""
echo "Linux Mono Build & Tests Succeeded!"
echo "  Portable App:       $APP_EXE"
echo "  Portable Installer: $INSTALLER_EXE"
