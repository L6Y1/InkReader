#!/usr/bin/env bash
# InkReader verification gate.
# Usage:
#   bash tools/verify.sh                       # full gate: build, arch rules, all unit tests, all probe slices
#   bash tools/verify.sh --smart               # auto-route probe slices from git diff (fallback: main...HEAD)
#   bash tools/verify.sh --probe toc,cleanup   # build, arch rules, all unit tests, selected probe slices
#   bash tools/verify.sh --skip-probe          # build, arch rules, all unit tests (no UI probe)
# Exits non-zero on any failure or invalid arguments.

cd "$(dirname "$0")/.." || exit 1

usage() {
  cat <<'EOF'
Usage: bash tools/verify.sh [--smart | --probe <slice[,slice...]> | --skip-probe]

Options:
  --smart          Auto-route probe slices based on changed files in git status/diff
                   (falls back to main...HEAD if working tree is clean).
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

probe_mode="full"   # full | partial | skip | smart
raw_probe_args=()
smart_flag=0
skip_flag=0

while [ $# -gt 0 ]; do
  case "$1" in
    --smart)
      smart_flag=1
      shift
      ;;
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
      skip_flag=1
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

mode_count=0
if [ "$smart_flag" -eq 1 ]; then mode_count=$((mode_count + 1)); fi
if [ "$skip_flag" -eq 1 ]; then mode_count=$((mode_count + 1)); fi
if [ ${#raw_probe_args[@]} -gt 0 ]; then mode_count=$((mode_count + 1)); fi
if [ "$mode_count" -gt 1 ]; then
  echo "ARGUMENT ERROR: --smart, --probe, and --skip-probe are mutually exclusive"
  usage
  exit 2
fi

if [ "$smart_flag" -eq 1 ]; then
  probe_mode="smart"
elif [ "$skip_flag" -eq 1 ]; then
  probe_mode="skip"
elif [ ${#raw_probe_args[@]} -gt 0 ]; then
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

route_smart() {
  local changed=() line p full_trigger=""
  while IFS= read -r line; do
    [ -n "$line" ] && changed+=("$line")
  done < <({ git -c core.quotepath=false diff --name-only HEAD 2>/dev/null; git -c core.quotepath=false ls-files --others --exclude-standard 2>/dev/null; } | sort -u)

  if [ ${#changed[@]} -eq 0 ]; then
    while IFS= read -r line; do
      [ -n "$line" ] && changed+=("$line")
    done < <(git -c core.quotepath=false diff --name-only main...HEAD 2>/dev/null | sort -u)
  fi

  for p in "${changed[@]}"; do
    case "$p" in
      *.md|LICENSE|.gitignore|.gitattributes|.task.md)
        continue
        ;;
      tests/*)
        continue
        ;;
      Directory.Build.props|InkReader.slnx|*.csproj|tools/verify.sh|tools/verify.bat|installer/*|\
      src/InkReader.App/Diagnostics/*|src/InkReader.App/Themes/*|src/InkReader.App/Converters/*|\
      src/InkReader.App/App.xaml*|src/InkReader.App/MainWindow.xaml*|\
      src/InkReader.App/Controls/PageView.cs|src/InkReader.App/Text/*|\
      src/InkReader.App/Views/DrawerView.xaml*|src/InkReader.App/Views/ReaderView*|\
      src/InkReader.App/ViewModels/ShellViewModel.cs|src/InkReader.App/ViewModels/ReaderViewModel.cs|\
      src/InkReader.App/ViewModels/ReaderSession.cs|src/InkReader.App/ViewModels/Settings/SettingsViewModel.cs|\
      src/InkReader.App/Services/SettingsStore.cs|src/InkReader.App/Services/ThemeService.cs|\
      src/InkReader.App/Services/DialogService.cs)
        full_trigger="$p"
        break
        ;;
      *Shelf*|src/InkReader.App/Views/Shelf/*|src/InkReader.App/ViewModels/Shelf/*)
        add_slice shelf; add_slice reader
        ;;
      src/InkReader.App/Controls/AspectBox.cs|src/InkReader.App/Controls/AutoFillPanel.cs|\
      src/InkReader.App/Controls/ProgressRing.cs|src/InkReader.App/Controls/VerticalText.cs)
        add_slice shelf; add_slice reader
        ;;
      *TapZone*)
        add_slice tapzones
        ;;
      src/InkReader.Core/Paging/*)
        add_slice typo; add_slice running; add_slice reader; add_slice select; add_slice bottom; add_slice jumpback
        ;;
      *Typography*|src/InkReader.Core/Settings/ParagraphIndentMode.cs)
        add_slice typo; add_slice running; add_slice reader
        ;;
      src/InkReader.Core/Settings/RunningHeadFoot.cs|src/InkReader.App/Controls/SpacedTextBlock.cs)
        add_slice running; add_slice typo
        ;;
      *TocRule*|src/InkReader.Core/Toc/*)
        add_slice toc-rules; add_slice toc; add_slice reader
        ;;
      *Replacement*|src/InkReader.Core/Replacement/*)
        add_slice cleanup; add_slice reader
        ;;
      src/InkReader.App/Views/Settings/RulePanelStyles.xaml|src/InkReader.Core/Rules/*)
        add_slice toc-rules; add_slice cleanup
        ;;
      src/InkReader.Core/Chaptering/*)
        add_slice toc; add_slice toc-rules; add_slice reader
        ;;
      *TocItemStyleSelector*)
        add_slice toc
        ;;
      src/InkReader.App/Controls/HighlightTextBlock.cs)
        add_slice toc; add_slice tts; add_slice cleanup; add_slice toc-rules
        ;;
      *Search*|src/InkReader.Core/Search/*)
        add_slice toc; add_slice cleanup; add_slice toc-rules
        ;;
      *Voice*|*Speech*|*Doubao*|*Tts*|src/InkReader.Speech/*|src/InkReader.App/Views/Speech/*|src/InkReader.App/ViewModels/SpokenChapterText.cs)
        add_slice tts; add_slice voice; add_slice select
        ;;
      src/*)
        full_trigger="$p"
        break
        ;;
      *)
        continue
        ;;
    esac
  done

  if [ -n "$full_trigger" ]; then
    selected_slices=()
    expected_diags=()
    for s in "${ALL_SLICES[@]}"; do add_slice "$s"; done
    probe_mode="full"
    echo "=== smart router: full probe ($full_trigger) ==="
  elif [ ${#selected_slices[@]} -gt 0 ]; then
    probe_mode="partial"
    echo "=== smart router: partial probe [${selected_slices[*]}] ==="
  else
    probe_mode="skip"
    echo "=== smart router: skip probe (no UI-affecting changes) ==="
  fi
}

if [ "$probe_mode" = "smart" ]; then
  route_smart
elif [ "$probe_mode" = "partial" ]; then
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
arch_fail=0
# Shell scripts must use LF line endings so Git Bash never fails after checkout.
while IFS= read -r sh_file; do
  if LC_ALL=C grep -q $'\r' "$sh_file"; then
    echo "ARCH FAIL: CRLF (\\r) line endings found in '$sh_file' (shell scripts must use LF only)"
    arch_fail=1
  fi
done < <(find . -name '*.sh' -not -path './.git/*' -not -path './.vs/*' -not -path './.workbuddy/*')
# Layering & forbidden package redlines.
if grep -rnE '<PackageReference[^>]*Microsoft\.Windows\.Compatibility' src tests tools Directory.Build.props --include='*.csproj' --include='*.props'; then
  echo "ARCH FAIL: Microsoft.Windows.Compatibility meta-package is forbidden (breaks .NET 10 WPF clipboard; reference System.Speech / ProtectedData individually)"
  arch_fail=1
fi
if grep -nE '<ProjectReference[^>]*InkReader\.(Data|App)\b|<UseWPF>[[:space:]]*true|<TargetFramework>[^<]*-windows' src/InkReader.Speech/InkReader.Speech.csproj; then
  echo "ARCH FAIL: InkReader.Speech must remain pure cross-platform net10.0 with zero WPF or InkReader.Data references"
  arch_fail=1
fi
# Views talk to the view models only: no data-layer types in Views/.
if grep -rnE "LibraryService|AppDatabase|BookContext|InkReader\.Data\b|\bData\.(Models|Repositories|Services|Cache)\b|(Book|Shelf|Bookmark|Progress|Settings)Repository\b" src/InkReader.App/Views --include='*.cs'; then
  echo "ARCH FAIL: code under Views/ references the data layer (Views may talk to ViewModels only)"
  arch_fail=1
fi
# Fire-and-forget async must be explicit (discarded Task), never async void across src/.
if grep -rnE '\basync[[:space:]]+void\b' src --include='*.cs' --exclude-dir=obj --exclude-dir=bin | grep -vE '^[^:]+:[0-9]+:[[:space:]]*//'; then
  echo "ARCH FAIL: async void in src/ is forbidden (use '_ = RunAsync()' with internal try/catch crash logging)"
  arch_fail=1
fi
# MainWindow is a thin shell: it must stay small.
main_lines=$(grep -c "" src/InkReader.App/MainWindow.xaml.cs)
if [ "$main_lines" -gt 150 ]; then
  echo "ARCH FAIL: MainWindow.xaml.cs has $main_lines lines (limit 150)"
  arch_fail=1
fi
echo "MainWindow.xaml.cs: $main_lines lines (limit 150)"
# PasswordBox.Password must never be data-bound.
if grep -rnE '<PasswordBox[^>]*Password="[[:space:]]*\{Binding' src/InkReader.App --include='*.xaml'; then
  echo "ARCH FAIL: PasswordBox.Password must not use {Binding}"
  arch_fail=1
fi
# Read-only ScrollViewer offsets must bind OneWay.
if grep -rnE '\{Binding (Vertical|Horizontal)Offset\b' src/InkReader.App --include='*.xaml' | grep -v 'Mode=OneWay'; then
  echo "ARCH FAIL: VerticalOffset/HorizontalOffset binding requires Mode=OneWay"
  arch_fail=1
fi
# Views XAML must use Ink.* theme tokens instead of hardcoded hex colors (except alpha masks & cover art literals).
if grep -rnE '#[0-9A-Fa-f]{3,8}\b' src/InkReader.App/Views --include='*.xaml' | grep -vE 'GradientStop|#(3D5A80|F3EEE2|F5F1E6)\b'; then
  echo "ARCH FAIL: hardcoded hex color found in Views XAML (use Ink.* theme tokens)"
  arch_fail=1
fi
# Tracked Markdown must not contain dead references to removed legacy docs.
if grep -rnE 'ui-spec\.md|conventions\.md|testing\.md|decisions\.md|known-issues\.md|product\.md|release\.md|prototype/index\.html|work-items/' README.md CHANGELOG.md AGENTS.md docs/; then
  echo "ARCH FAIL: dead reference to deleted legacy doc found in Markdown"
  arch_fail=1
fi
# Uncommitted changes or local commits on 'main' are forbidden; .task.md must stay untracked.
cur_branch=$(git rev-parse --abbrev-ref HEAD 2>/dev/null || echo "")
if [ "$cur_branch" = "main" ]; then
  if [ -n "$(git status --porcelain 2>/dev/null)" ]; then
    echo "ARCH FAIL: uncommitted changes on 'main' are forbidden; switch branch first: git checkout -b work/batch-MMDD"
    arch_fail=1
  fi
  if git rev-parse --verify origin/main >/dev/null 2>&1; then
    ahead_main=$(git rev-list --count origin/main..HEAD 2>/dev/null || echo "0")
    if [ "$ahead_main" -gt 0 ]; then
      echo "ARCH FAIL: 'main' has $ahead_main local commit(s) ahead of 'origin/main' (direct commits or local merges on 'main' are forbidden; stop and ask the user)"
      arch_fail=1
    fi
  fi
fi
if git ls-files --error-unmatch .task.md >/dev/null 2>&1; then
  echo "ARCH FAIL: .task.md must not be tracked by Git (run: git rm --cached .task.md)"
  arch_fail=1
fi
# Strict Markdown whitelist (prevents inventing extra docs or misnaming .task.md).
while IFS= read -r md_file; do
  case "$md_file" in
    ./AGENTS.md|./CHANGELOG.md|./README.md|./docs/architecture.md|./docs/ui-system.md) ;;
    *)
      echo "ARCH FAIL: unauthorized Markdown file '$md_file' — delete it (allowed: AGENTS.md, CHANGELOG.md, README.md, docs/ui-system.md, docs/architecture.md, plus untracked root .task.md)"
      arch_fail=1
      ;;
  esac
done < <(find . -name '*.md' -not -path './.git/*' -not -path './.vs/*' -not -path './.workbuddy/*' -not -path '*/bin/*' -not -path '*/obj/*' -not -path './artifacts/*' -not -path './.task.md')
# Document line-count ceilings (relaxed headroom for normal growth, blocks doc bloat).
agents_lines=$(wc -l < AGENTS.md)
arch_lines=$(wc -l < docs/architecture.md)
ui_lines=$(wc -l < docs/ui-system.md)
echo "Doc lines: AGENTS.md=${agents_lines}/160, architecture.md=${arch_lines}/300, ui-system.md=${ui_lines}/600"
if [ "$agents_lines" -gt 160 ]; then
  echo "ARCH FAIL: AGENTS.md has $agents_lines lines (limit 160)"
  arch_fail=1
fi
if [ "$arch_lines" -gt 300 ]; then
  echo "ARCH FAIL: docs/architecture.md has $arch_lines lines (limit 300)"
  arch_fail=1
fi
if [ "$ui_lines" -gt 600 ]; then
  echo "ARCH FAIL: docs/ui-system.md has $ui_lines lines (limit 600)"
  arch_fail=1
fi
# CHANGELOG.md bullets must describe user-facing capabilities only (no code/metrics/keys).
if grep -nE '^[[:space:]]*-[[:space:]]' CHANGELOG.md | grep -E '`|\.(cs|xaml|slnx|csproj|props|iss|sh|bat|md)\b|ViewModel\b|[0-9]+[[:space:]]*(px|ms|DIP)\b|\b(reader|toc|replace|cleanup|tts|secret|shelf|ai|page|typo)\.[a-zA-Z0-9_]+'; then
  echo "ARCH FAIL: CHANGELOG.md bullet entries must describe user-facing capabilities only (no backticks, file/class names, px/ms/DIP metrics, or setting keys)"
  arch_fail=1
fi
if [ "$arch_fail" -ne 0 ]; then exit 1; fi

echo "=== [3/4] unit tests ==="
dotnet test InkReader.slnx -c Debug --no-build
if [ $? -ne 0 ]; then echo "TEST FAIL"; exit 1; fi

if [ "$probe_mode" = "skip" ]; then
  echo "=== [4/4] walkthrough probe (SKIPPED) ==="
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
