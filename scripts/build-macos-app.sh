#!/usr/bin/env bash
set -euo pipefail

# Build and stage the macOS Apple Silicon (osx-arm64) OoT Mod Studio .app bundle
# with the .NET 10 OotModStudio.Server sidecar co-located in Contents/MacOS/.
#
# Usage:
#   ./scripts/build-macos-app.sh                  # Full Release build (.NET sidecar + Tauri .app)
#   ./scripts/build-macos-app.sh --sidecar-only   # Publish & stage Release osx-arm64 sidecar only
#   ./scripts/build-macos-app.sh --offline        # Use local NuGet cache (~/.nuget/packages)

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SERVER_CSPROJ="$ROOT_DIR/cross-platform/OotModStudio.Server/OotModStudio.Server.csproj"
APP_DIR="$ROOT_DIR/cross-platform/OotModStudio.App"
STAGE_DIR="$ROOT_DIR/cross-platform/dist/server-osx-arm64"
SYROOT_MARKER="$ROOT_DIR/lib/syroot/Syroot.NintenTools.NSW.Bfres.dll"

SIDECAR_ONLY=0
OFFLINE=0
RID="${OMS_RID:-osx-arm64}"

for arg in "$@"; do
  case "$arg" in
    --sidecar-only) SIDECAR_ONLY=1 ;;
    --offline) OFFLINE=1 ;;
    -h|--help)
      sed -n '3,11p' "$0" | sed 's/^# \{0,1\}//'
      exit 0
      ;;
    *)
      echo "Unknown option: $arg" >&2
      exit 2
      ;;
  esac
done

# 1. Ensure pure-managed Syroot DLLs exist
if [[ ! -f "$SYROOT_MARKER" ]]; then
  echo "==> Bootstrapping Syroot libraries into lib/syroot/..."
  "$ROOT_DIR/scripts/bootstrap-syroot.sh"
fi

# 2. Publish .NET 10 OotModStudio.Server sidecar (framework-dependent Release osx-arm64)
echo "==> Publishing OotModStudio.Server (Release, $RID, framework-dependent)..."
rm -rf "$STAGE_DIR"
mkdir -p "$STAGE_DIR"

PUBLISH_ARGS=(
  publish "$SERVER_CSPROJ"
  -c Release
  -r "$RID"
  --self-contained false
  -m:1
  -o "$STAGE_DIR"
)

if [[ "$OFFLINE" -eq 1 ]]; then
  NUGET_CACHE="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
  PUBLISH_ARGS+=(--source "$NUGET_CACHE")
fi

DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-/tmp}" dotnet "${PUBLISH_ARGS[@]}"

if [[ ! -x "$STAGE_DIR/OotModStudio.Server" ]]; then
  echo "ERROR: Expected executable sidecar at $STAGE_DIR/OotModStudio.Server" >&2
  exit 1
fi

echo "==> Sidecar staged at: $STAGE_DIR"
file "$STAGE_DIR/OotModStudio.Server"

if [[ "$SIDECAR_ONLY" -eq 1 ]]; then
  echo "==> Done (--sidecar-only)."
  exit 0
fi

# 3. Build Web UI + Tauri macOS .app bundle
echo "==> Building Tauri macOS .app bundle..."
pushd "$APP_DIR" >/dev/null
npm run build
npx tauri build --bundles app
popd >/dev/null

APP_BUNDLE="$APP_DIR/src-tauri/target/release/bundle/macos/OoT Mod Studio.app"
APP_MACOS_DIR="$APP_BUNDLE/Contents/MacOS"

if [[ ! -d "$APP_MACOS_DIR" ]]; then
  echo "ERROR: Expected Tauri app bundle at $APP_BUNDLE" >&2
  exit 1
fi

# 4. Copy published sidecar next to the Tauri binary (discovered by sidecar.rs step 2)
echo "==> Staging OotModStudio.Server inside $APP_MACOS_DIR..."
cp -R "$STAGE_DIR/." "$APP_MACOS_DIR/"
chmod +x "$APP_MACOS_DIR/OotModStudio.Server"

# 5. Ad-hoc re-sign the bundle so macOS arm64 launches the bundled Mach-O sidecar cleanly
if command -v codesign >/dev/null 2>&1; then
  echo "==> Ad-hoc signing $APP_BUNDLE..."
  codesign --force --deep --sign - "$APP_BUNDLE"
fi

echo "==> macOS Release .app ready:"
echo "    $APP_BUNDLE"
