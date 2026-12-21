#!/usr/bin/env bash
# Exercise the delivery configure command with a moving toolchain and linked headers.
set -euo pipefail
umask 0002
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
scratch=$(mktemp -d "${TMPDIR:?Declare CI scratch}/site-externals.XXXXXXXX")
trap 'rm -rf -- "$scratch"' EXIT
LAPLACE_EXTERNAL="$scratch/external"
LAPLACE_DEPSRC="$scratch/dependencies"
LAPLACE_DATA="$scratch/data"
LAPLACE_EIGEN="$LAPLACE_DEPSRC/eigen"
for name in blake3 Laplace-Native tree-sitter Fathom spectra eigen; do mkdir -p "$LAPLACE_DEPSRC/$name"; done
mkdir -p "$LAPLACE_DATA/TreeSitter" "$LAPLACE_EIGEN/Eigen"
printf '#define HEADER_VALUE 11\n' > "$LAPLACE_EIGEN/Eigen/Core"
say() { :; }
fail() { echo "$*" >&2; exit 1; }
# shellcheck source=/dev/null
source <(sed -n '/^phase_externals() {/,/^}/p; /^configure_site_build() {/,/^}/p' "$root/deploy/linux/site.sh")

ROOT="$scratch/project"
SITE_BUILD="$scratch/build"
mkdir -p "$ROOT" "$scratch/old" "$scratch/new" "$scratch/mkl"
printf '#define MKL_VALUE 1\n' > "$scratch/old/mkl_version.h"
printf '#define MKL_VALUE 2\n' > "$scratch/new/mkl_version.h"
ln -s "$scratch/old" "$scratch/mkl/latest"
cat > "$ROOT/CMakeLists.txt" <<'CMAKE'
cmake_minimum_required(VERSION 3.24)
project(HeaderFixture C)
# Like oneMKL, find_file caches an absolute path to the versioned header.
file(REAL_PATH "${LATEST}" version_dir)
find_file(MKL_VERSION_H mkl_version.h PATHS "${version_dir}" NO_DEFAULT_PATH REQUIRED)
get_filename_component(mkl_include "${MKL_VERSION_H}" DIRECTORY)
add_executable(headers main.c)
target_include_directories(headers PRIVATE "${HEADERS}" "${mkl_include}")
CMAKE
cat > "$ROOT/main.c" <<'C'
#include <stdio.h>
#include <Eigen/Core>
#include <mkl_version.h>
int main(void) { printf("%d %d\n", HEADER_VALUE, MKL_VALUE); return 0; }
C
build_fixture() {
  phase_externals
  configure_site_build "$scratch" "-DHEADERS=$LAPLACE_EXTERNAL/eigen" "-DLATEST=$scratch/mkl/latest"
  cmake --build "$SITE_BUILD"
  local actual
  actual=$("$SITE_BUILD/headers")
  [[ $actual == "$1" ]] || fail "Expected $1, got $actual"
}
build_fixture '11 1'
build_fixture '11 1' | tee "$scratch/second.log"
grep -Fq 'ninja: no work to do.' "$scratch/second.log"
echo 'PASS unchanged headers and toolchain preserve a no-work build'
printf '#define HEADER_VALUE 23\n' > "$LAPLACE_EIGEN/Eigen/Core"
build_fixture '23 1'
echo 'PASS changed dependency headers rebuild and execute the new code'
ln -sfnT "$scratch/new" "$scratch/mkl/latest"
build_fixture '23 2'
echo 'PASS moving latest selects the new toolchain even while the old header still exists'
