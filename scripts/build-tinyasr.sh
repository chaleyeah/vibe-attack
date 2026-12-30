#!/usr/bin/env bash
set -euo pipefail

TINYASR_COMMIT="c2e03f26442ab2e4b9e14c3919a85eede2f86d84"
FORCE=0
if [[ "${1:-}" == "--force" ]]; then
  FORCE=1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
OUT_DIR="${REPO_ROOT}/native/linux-x64"
OUT_LIB="${OUT_DIR}/libtinyasr.so"

if [[ -f "${OUT_LIB}" && "${FORCE}" -eq 0 ]]; then
  echo "libtinyasr.so already exists at ${OUT_LIB} (pass --force to rebuild)."
  exit 0
fi

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "${TMP_DIR}"' EXIT

SRC_DIR="${TMP_DIR}/tinyasr"
echo "Fetching dkaraush/tinyasr source (sparse, no models) @ ${TINYASR_COMMIT}..."
git clone --filter=blob:none --no-checkout https://github.com/dkaraush/tinyasr.git "${SRC_DIR}"
(
  cd "${SRC_DIR}"
  git sparse-checkout set --no-cone Cargo.toml LICENSE README.md /include/ /src/
  git checkout --detach "${TINYASR_COMMIT}"
  echo "Building libtinyasr.so (release, c-api, cdylib)..."
  cargo rustc --release --features c-api --crate-type cdylib
)

mkdir -p "${OUT_DIR}"
cp "${SRC_DIR}/target/release/libtinyasr.so" "${OUT_LIB}"
ls -lh "${OUT_LIB}"
