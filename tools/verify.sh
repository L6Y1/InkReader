#!/usr/bin/env bash
# InkReader pre-commit verification gate (see docs/testing.md section 1).
# Usage: bash tools/verify.sh
# Exits non-zero on any failure: build warning, architecture rule violation,
# test failure, probe FAIL.

cd "$(dirname "$0")/.." || exit 1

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

echo "=== [4/4] walkthrough probe ==="
rm -rf artifacts/verify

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

INKREADER_PROBE="artifacts/verify" dotnet run --project src/InkReader.App --no-build
# probe app may exit non-zero on some Windows setups; rely on diag files instead
probe_fail=0

# every diagnostic file must be written: a missing file means the probe stopped early
for f in diag.txt diag-contrast.txt diag-tapzones.txt diag-chrome.txt \
         diag-bottom.txt diag-running.txt diag-typo.txt diag-jumpback.txt diag-tts.txt diag-voice.txt \
         diag-select.txt diag-toc.txt diag-cleanup.txt diag-toc-rules.txt; do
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

echo "ALL GREEN: build 0 warnings, architecture rules ok, tests passed, probe diag clean, production data untouched."
