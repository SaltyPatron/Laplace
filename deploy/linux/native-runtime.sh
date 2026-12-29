#!/usr/bin/env bash
# Discover the non-platform loader closure of the actual release libraries and
# executables. A missing dependency is a failed release, not an empty result.
native_runtime_libraries() {
  local result
  if ! result=$(ldd "$@" 2>&1); then
    printf '%s\n' "$result" >&2
    return 1
  fi
  if [[ "$result" == *'not found'* ]]; then
    printf '%s\n' "$result" >&2
    return 1
  fi
  awk '$2 == "=>" && $3 ~ "^/" {
    name=$3; sub(/^.*\//, "", name)
    if (name !~ /^(lib(c|m|dl|pthread|rt|gcc_s|stdc\+\+|resolv|util|anl)|ld-linux)[-.]/) print $3
  }' <<< "$result" | sort -u
}

# Resolve from a fresh DESTDIR. The live prefix may still need older
# generations for other databases, but none of those files is a build input.
stage_native_runtime() {
  local libdir="$1" resolved lib dest openmp
  shift
  local -a inputs=("$@" "$libdir"/lib*.so* "$libdir"/grammars/*.so*)
  local -a dependencies=()
  local LD_LIBRARY_PATH="$libdir:${LD_LIBRARY_PATH:-}"
  export LD_LIBRARY_PATH
  resolved=$(native_runtime_libraries "${inputs[@]}") || return 1
  while IFS= read -r lib; do [[ -z "$lib" ]] || dependencies+=("$lib"); done <<< "$resolved"
  # MKL selects kernels by name at runtime, outside the ELF dependency graph.
  for lib in "${MKLROOT:-/opt/intel/oneapi/mkl/latest}"/lib/libmkl_{core,def,mc3,avx2,avx512,vml_def,vml_mc3,vml_avx2,vml_avx512,vml_cmpt,intel_thread,sequential,tbb_thread,intel_lp64,intel_ilp64}.so.[0-9]; do
    [[ ! -e "$lib" ]] || dependencies+=("$lib")
  done
  openmp=$(icx -print-file-name=libiomp5.so) || return 1
  [[ "$openmp" == /* && -s "$openmp" ]] || { echo "Unresolved compiler OpenMP runtime" >&2; return 1; }
  dependencies+=("$openmp")
  for lib in "${dependencies[@]}"; do
    dest="$libdir/${lib##*/}"
    if [[ -e "$dest" ]]; then
      [[ "$dest" -ef "$lib" ]] || cmp -s "$dest" "$lib" || { echo "Conflicting loader inputs for $dest" >&2; return 1; }
    else
      cp -L "$lib" "$dest" || return 1
    fi
  done
  LD_LIBRARY_PATH="$libdir" native_runtime_libraries "${inputs[@]}" >/dev/null || return 1
}

# A receipt from this build selects exactly what may cross the host boundary.
copy_native_runtime() {
  local src="$1" dest="$2" receipt="$3" digest file
  [[ -s "$receipt" ]] || { echo "Missing native release receipt: $receipt" >&2; return 1; }
  while read -r digest file; do
    [[ "$digest" =~ ^[0-9a-f]{64}$ && "$file" =~ ^lib[a-zA-Z0-9_.+-]+[.]so([.][0-9]+)*$ ]] ||
      { echo "Invalid native release entry: $file" >&2; return 1; }
    cp -fL "$src/$file" "$dest/" || return 1
  done < "$receipt"
  (cd "$dest" && sha256sum --strict --quiet --check "$receipt")
}
