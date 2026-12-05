#!/usr/bin/env bash
set -euo pipefail

# Bootstraps gitignored lib/syroot/ with the 4 pure-managed Syroot BFRES/BNTX DLLs
# from Switch Toolbox (KillzXGaming/Switch-Toolbox, Toolbox-Latest.zip) or a local folder/zip.
#
# Usage:
#   ./scripts/bootstrap-syroot.sh
#   ./scripts/bootstrap-syroot.sh --from-zip /path/to/Toolbox-Latest.zip
#   ./scripts/bootstrap-syroot.sh --from-dir /path/to/SwitchToolbox

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT_DIR="${REPO_ROOT}/lib/syroot"
DLLS=(
  "Syroot.NintenTools.NSW.Bfres.dll"
  "Syroot.NintenTools.NSW.Bntx.dll"
  "Syroot.Maths.dll"
  "Syroot.BinaryData.dll"
)

FROM_ZIP=""
FROM_DIR=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --from-zip) FROM_ZIP="$2"; shift 2 ;;
    --from-dir) FROM_DIR="$2"; shift 2 ;;
    -h|--help)
      sed -n '3,11p' "$0" | sed 's/^# \{0,1\}//'
      exit 0
      ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

mkdir -p "${OUT_DIR}"

all_present() {
  for dll in "${DLLS[@]}"; do
    [[ -s "${OUT_DIR}/${dll}" ]] || return 1
  done
  return 0
}

if [[ -z "${FROM_ZIP}" && -z "${FROM_DIR}" ]] && all_present; then
  echo "lib/syroot/ already contains all 4 Syroot DLLs."
  ls -lh "${OUT_DIR}"
  exit 0
fi

if [[ -n "${FROM_DIR}" ]]; then
  echo "Copying Syroot DLLs from ${FROM_DIR}..."
  for dll in "${DLLS[@]}"; do
    found="$(find "${FROM_DIR}" -name "${dll}" -type f | head -n 1 || true)"
    if [[ -z "${found}" ]]; then
      echo "ERROR: ${dll} not found under ${FROM_DIR}" >&2
      exit 1
    fi
    cp -f "${found}" "${OUT_DIR}/${dll}"
  done
  ls -lh "${OUT_DIR}"
  exit 0
fi

TMP_DIR=""
cleanup() {
  if [[ -n "${TMP_DIR}" && -d "${TMP_DIR}" ]]; then
    rm -rf "${TMP_DIR}"
  fi
}
trap cleanup EXIT

ZIP_PATH="${FROM_ZIP}"
if [[ -z "${ZIP_PATH}" ]]; then
  TMP_DIR="$(mktemp -d)"
  ZIP_PATH="${TMP_DIR}/Toolbox-Latest.zip"
  URL="https://github.com/KillzXGaming/Switch-Toolbox/releases/latest/download/Toolbox-Latest.zip"
  echo "Downloading ${URL}..."
  curl -fL --retry 3 --progress-bar "${URL}" -o "${ZIP_PATH}"
fi

echo "Extracting 4 managed Syroot DLLs into ${OUT_DIR}..."
python3 - "${ZIP_PATH}" "${OUT_DIR}" "${DLLS[@]}" <<'PY'
import os, sys, zipfile

zip_path, out_dir, *dlls = sys.argv[1:]
wanted = {d.lower(): d for d in dlls}
found = {}

with zipfile.ZipFile(zip_path, "r") as zf:
    for info in zf.infolist():
        if info.is_dir():
            continue
        base = os.path.basename(info.filename)
        key = base.lower()
        if key in wanted and key not in found:
            target = os.path.join(out_dir, wanted[key])
            with zf.open(info, "r") as src, open(target, "wb") as dst:
                dst.write(src.read())
            found[key] = info.filename

missing = [d for k, d in wanted.items() if k not in found]
if missing:
    print(f"ERROR: missing DLL(s) in {zip_path}: {', '.join(missing)}", file=sys.stderr)
    sys.exit(1)

for k, src in sorted(found.items()):
    print(f"  extracted {wanted[k]}  (from {src})")
PY

ls -lh "${OUT_DIR}"
