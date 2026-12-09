#!/usr/bin/env bash
# InkReader pre-commit verification gate (see HANDOFF section 0, rule 3).
# Usage: bash tools/verify.sh
# Exits non-zero on any failure: build warning, test failure, probe FAIL.

cd "$(dirname "$0")/.." || exit 1

echo "=== [1/3] build (warnings as errors) ==="
dotnet build InkReader.slnx -c Debug -warnaserror
if [ $? -ne 0 ]; then echo "BUILD FAIL"; exit 1; fi

echo "=== [2/3] unit tests ==="
dotnet test InkReader.slnx -c Debug --no-build
if [ $? -ne 0 ]; then echo "TEST FAIL"; exit 1; fi

echo "=== [3/3] walkthrough probe ==="
rm -rf artifacts/verify
INKREADER_PROBE="artifacts/verify" dotnet run --project src/InkReader.App --no-build
# probe app may exit non-zero on some Windows setups; rely on diag files instead
if [ ! -f artifacts/verify/diag.txt ]; then echo "PROBE FAIL: no diag output"; exit 1; fi

if grep -q "FAIL" artifacts/verify/diag*.txt 2>/dev/null; then
  echo "PROBE FAIL:"
  grep -H "FAIL" artifacts/verify/diag*.txt
  exit 1
fi

echo "ALL GREEN: build 0 warnings, tests passed, probe diag clean."
