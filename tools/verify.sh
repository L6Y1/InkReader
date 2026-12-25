#!/usr/bin/env bash
# InkReader verification gate (see docs/testing.md section 1).
# Usage:
#   bash tools/verify.sh                       # full gate: build, arch rules, all unit tests, all probe slices
#   bash tools/verify.sh --probe toc,cleanup   # build, arch rules, all unit tests, selected probe slices
#   bash tools/verify.sh --skip-probe          # build, arch rules, all unit tests (no UI probe)
# Exits non-zero on any failure or invalid arguments.

cd "$(dirname "$0")/.." || exit 1

usage() {
  cat <<'EOF'
Usage: bash tools/verify.sh [--probe <slice[,slice...]>] [--skip-probe]

Options:
  --probe <list>   Run selected probe slices (comma separated, repeatable).
                   Slices: reader, tapzones, chrome, bottom, running, typo, jumpback,
                           tts, voice, select, toc, cleanup, toc-rules, shelf (or "all").
                   Unit tests (all projects) are always run.
  --skip-probe     Skip the UI walkthrough probe entirely (unit tests still run).
  -h, --help       Show this help.
EOF
}

# Canonical slice list and diag mapping (must stay in sync with UiProbe.AllSlices).
ALL_SLICES=(reader tapzones chrome bottom running typo jumpback tts voice select toc cleanup toc-rules shelf)

diag_files_for_slice() {
  case "$1" in
    reader)    echo "diag.txt" ;;
    tapzones)  echo "diag-tapzones.txt" ;;
    chrome)    echo "diag-chrome.txt" ;;
    bottom)    echo "diag-bottom.txt" ;;
    running)   echo "diag-running.txt" ;;
    typo)      echo "diag-typo.txt" ;;
    jumpback)  echo "diag-jumpback.txt" ;;
    tts)       echo "diag-tts.txt" ;;
    voice)     echo "diag-voice.txt" ;;
    select)    echo "diag-select.txt" ;;
    toc)       echo "diag-toc.txt diag-contrast.txt" ;;
    cleanup)   echo "diag-cleanup.txt" ;;
    toc-rules) echo "diag-toc-rules.txt" ;;
    shelf)     echo "diag-shelf.txt" ;;
    *)         return 1 ;;
  esac
}

probe_mode="full"   # full | partial | skip
raw_probe_args=()

while [ $# -gt 0 ]; do
  case "$1" in
    --probe)
      if [ $# -lt 2 ] || [ -z "${2// /}" ]; then
        echo "ARGUMENT ERROR: --probe requires a non-empty slice list"
        usage
        exit 2
      fi
      raw_probe_args+=("$2")
      shift 2
      ;;
    --probe=*)
      val="${1#--probe=}"
      if [ -z "${val// /}" ]; then
        echo "ARGUMENT ERROR: --probe requires a non-empty slice list"
        usage
        exit 2
      fi
      raw_probe_args+=("$val")
      shift
      ;;
    --skip-probe)
      probe_mode="skip"
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "ARGUMENT ERROR: unknown argument: $1"
      usage
      exit 2
      ;;
  esac
done

if [ ${#raw_probe_args[@]} -gt 0 ]; then
  if [ "$probe_mode" = "skip" ]; then
    echo "ARGUMENT ERROR: --probe cannot be combined with --skip-probe"
    usage
    exit 2
  fi
  probe_mode="partial"
fi

# Resolve selected slices (preserving order, deduplicated) and expected diag files.
selected_slices=()
expected_diags=()

add_slice() {
  local s="$1" diag d seen
  if ! diag="$(diag_files_for_slice "$s")"; then
    return 1
  fi
  seen=0
  for existing in "${selected_slices[@]}"; do
    if [ "$existing" = "$s" ]; then seen=1; break; fi
  done
  if [ "$seen" -eq 0 ]; then selected_slices+=("$s"); fi
  for d in $diag; do
    if [[ ! " ${expected_diags[*]} " =~ " ${d} " ]]; then
      expected_diags+=("$d")
    fi
  done
  return 0
}

if [ "$probe_mode" = "partial" ]; then
  joined="$(IFS=,; echo "${raw_probe_args[*]}")"
  IFS=',' read -ra parts <<< "$joined"
  for part in "${parts[@]}"; do
    # trim surrounding spaces
    name="$(echo "$part" | sed 's/^[[:space:]]*//;s/[[:space:]]*$//')"
    if [ -z "$name" ]; then
      echo "ARGUMENT ERROR: empty slice name in --probe value '$part'"
      usage
      exit 2
    fi
    if [ "$name" = "all" ]; then
      for s in "${ALL_SLICES[@]}"; do add_slice "$s"; done
    else
      # slice names in UiProbe are lowercase canonical names; accept case-insensitively
      name_lc="$(echo "$name" | tr '[:upper:]' '[:lower:]')"
      if ! add_slice "$name_lc"; then
        echo "ARGUMENT ERROR: unknown probe slice '$name'"
        echo "Available slices: ${ALL_SLICES[*]}"
        exit 2
      fi
    fi
  done
  if [ ${#selected_slices[@]} -eq 0 ]; then
    echo "ARGUMENT ERROR: no probe slices selected"
    exit 2
  fi
else
  for s in "${ALL_SLICES[@]}"; do add_slice "$s"; done
fi

echo "=== [1/4] build (warnings as errors) ==="
dotnet build InkReader.slnx -c Debug -warnaserror
if [ $? -ne 0 ]; then echo "BUILD FAIL"; exit 1; fi

echo "=== [2/4] architecture rules ==="
# Views talk to the view models only: no data-layer types in Views/.
arch_fail=0
if grep -rnE "LibraryService|AppDatabase|BookContext|InkReader\.Data\b" src/InkReader.App/Views --include='*.cs'; then
  echo "ARCH FAIL: code under Views/ references the data layer"
  arch_fail=1
fi
# Fire-and-forget async must be explicit (discarded Task), never async void.
if grep -rn "async void" src/InkReader.App --include='*.cs' --exclude-dir=obj --exclude-dir=bin; then
  echo "ARCH FAIL: async void in src/InkReader.App"
  arch_fail=1
fi
# MainWindow is a thin shell: it must stay small.
main_lines=$(grep -c "" src/InkReader.App/MainWindow.xaml.cs)
if [ "$main_lines" -gt 150 ]; then
  echo "ARCH FAIL: MainWindow.xaml.cs has $main_lines lines (limit 150)"
  arch_fail=1
fi
echo "MainWindow.xaml.cs: $main_lines lines (limit 150)"
if [ "$arch_fail" -ne 0 ]; then exit 1; fi

echo "=== [3/4] unit tests ==="
dotnet test InkReader.slnx -c Debug --no-build
if [ $? -ne 0 ]; then echo "TEST FAIL"; exit 1; fi

if [ "$probe_mode" = "skip" ]; then
  echo "=== [4/4] walkthrough probe (SKIPPED by --skip-probe) ==="
  echo "TESTS GREEN: build 0 warnings, architecture rules ok, all unit tests passed (probe skipped)."
  exit 0
fi

echo "=== [4/4] walkthrough probe ($probe_mode) ==="
# Clean previous diagnostic files explicitly rather than rm -rf on the whole directory:
# avoids recursive bulk-delete guards and avoids directory lock races on Windows.
# The probe's temporary database directory (data/) is recreated by the app on startup.
mkdir -p artifacts/verify
if ! rm -f artifacts/verify/diag*.txt artifacts/verify/probe-error.txt; then
  echo "PROBE FAIL: could not remove previous diagnostic files in artifacts/verify"
  exit 1
fi

# The probe must use its own temporary database. Record the state of the
# production database before the run and verify afterwards that it is unchanged.
prod_db="$LOCALAPPDATA/InkReader/inkreader.db"
prod_before="absent"
if [ -f "$prod_db" ]; then prod_before="$(stat -c '%Y %s' "$prod_db")"; fi
prod_wal_before="absent"
if [ -f "$prod_db-wal" ]; then prod_wal_before="$(stat -c '%Y %s' "$prod_db-wal")"; fi

# The probe must not touch the production speech cache either: it redirects the
# cache root into the probe output directory. Record file count and total size.
prod_cache="$LOCALAPPDATA/InkReader/speech-cache"
cache_state() {
  if [ -d "$prod_cache" ]; then
    echo "$(find "$prod_cache" -type f 2>/dev/null | wc -l) $(du -sb "$prod_cache" 2>/dev/null | cut -f1)"
  else
    echo "absent"
  fi
}
cache_before="$(cache_state)"

if [ "$probe_mode" = "full" ]; then
  # Explicitly clear INKREADER_PROBE_ONLY so an ambient shell variable cannot narrow a full gate.
  env -u INKREADER_PROBE_ONLY INKREADER_PROBE="artifacts/verify" dotnet run --project src/InkReader.App --no-build
else
  slice_csv="$(IFS=,; echo "${selected_slices[*]}")"
  echo "probe slices: $slice_csv"
  INKREADER_PROBE="artifacts/verify" INKREADER_PROBE_ONLY="$slice_csv" dotnet run --project src/InkReader.App --no-build
fi
# probe app may exit non-zero on some Windows setups; rely on diag files instead
probe_fail=0

# every diagnostic file expected for this run must be written: a missing file means the probe stopped early
for f in "${expected_diags[@]}"; do
  if [ ! -f "artifacts/verify/$f" ]; then
    echo "PROBE FAIL: missing $f"
    probe_fail=1
  fi
done

if [ -f artifacts/verify/probe-error.txt ]; then
  echo "PROBE FAIL: probe raised an exception"
  head -n 5 artifacts/verify/probe-error.txt
  probe_fail=1
fi

if grep -q "FAIL" artifacts/verify/diag*.txt 2>/dev/null; then
  echo "PROBE FAIL:"
  grep -H "FAIL" artifacts/verify/diag*.txt
  probe_fail=1
fi

prod_after="absent"
if [ -f "$prod_db" ]; then prod_after="$(stat -c '%Y %s' "$prod_db")"; fi
prod_wal_after="absent"
if [ -f "$prod_db-wal" ]; then prod_wal_after="$(stat -c '%Y %s' "$prod_db-wal")"; fi
if [ "$prod_before" != "$prod_after" ] || [ "$prod_wal_before" != "$prod_wal_after" ]; then
  echo "PROBE FAIL: the production database was modified during the probe run"
  probe_fail=1
fi

cache_after="$(cache_state)"
if [ "$cache_before" != "$cache_after" ]; then
  echo "PROBE FAIL: the production speech cache was modified during the probe run"
  echo "  before: $cache_before"
  echo "  after:  $cache_after"
  probe_fail=1
fi

if [ "$probe_fail" -ne 0 ]; then exit 1; fi

if [ "$probe_mode" = "full" ]; then
  echo "ALL GREEN: build 0 warnings, architecture rules ok, tests passed, probe diag clean, production data untouched."
else
  slice_csv="$(IFS=,; echo "${selected_slices[*]}")"
  echo "PARTIAL PROBE GREEN: build 0 warnings, architecture rules ok, tests passed, slices [$slice_csv] diag clean, production data untouched."
fi
