#!/usr/bin/env bash
# Cross-platform build gate for the macOS branch.
#
# Usage:
#   verify-macos.sh [--skip-tests]
#
# Steps:
#   1. Build VioletToolBox.Core (Release, default RID)
#   2. Build VioletToolBox.Core (Release, osx-arm64)
#   3. Run the test suite (Release); skipped with --skip-tests
#   4. Cross-compile the WPF host (Debug, full build) as a regression gate
#      on non-Windows platforms
#   5. Publish the Avalonia host for osx-arm64 into dist/publish-osx-arm64
#   6. Assemble the .app bundle in dry-run mode from that publish output
#
# Each step writes its own log under dist/logs/. Directory.Build.props enables
# the Roslyn analyzers and promotes every warning to an error, so a clean
# exit code means zero warnings and zero errors. On failure the script stops
# immediately and prints the tail of the failing step's log.
set -euo pipefail

skip_tests=0
for arg in "$@"; do
    case "$arg" in
        --skip-tests)
            skip_tests=1
            ;;
        *)
            echo "error: unknown argument: $arg" >&2
            echo "usage: $0 [--skip-tests]" >&2
            exit 2
            ;;
    esac
done

repo_root="$(git rev-parse --show-toplevel)"
cd "$repo_root"

# Resolve the dotnet SDK: prefer one on PATH, fall back to the local install
# under $HOME/.dotnet.
if command -v dotnet >/dev/null 2>&1; then
    dotnet_cmd="$(command -v dotnet)"
elif [ -x "${HOME}/.dotnet/dotnet" ]; then
    dotnet_cmd="${HOME}/.dotnet/dotnet"
else
    echo "error: dotnet SDK not found on PATH or in \$HOME/.dotnet/dotnet" >&2
    exit 1
fi

logs_dir="$repo_root/dist/logs"
mkdir -p "$logs_dir"

run_step() {
    local log_file="$1"
    local description="$2"
    shift 2
    echo "==> $description"
    : > "$log_file"
    if ! "$@" >"$log_file" 2>&1; then
        echo "FAILED: $description" >&2
        echo "    log: $log_file" >&2
        echo "---- log tail ----" >&2
        tail -n 40 "$log_file" >&2
        exit 1
    fi
    echo "    ok (log: $log_file)"
}

# Step 1: Core, Release, default RID.
run_step "$logs_dir/step1-core-release.log" \
    "Step 1: build VioletToolBox.Core (Release, default RID)" \
    "$dotnet_cmd" build src/VioletToolBox.Core/VioletToolBox.Core.csproj -c Release

# Step 2: Core, Release, osx-arm64.
run_step "$logs_dir/step2-core-osx-arm64.log" \
    "Step 2: build VioletToolBox.Core (Release, osx-arm64)" \
    "$dotnet_cmd" build src/VioletToolBox.Core/VioletToolBox.Core.csproj -c Release -r osx-arm64

# Step 3: test suite (skippable).
if [ "$skip_tests" -eq 1 ]; then
    echo "==> Step 3: test suite (Release) skipped (--skip-tests)"
else
    run_step "$logs_dir/step3-tests.log" \
        "Step 3: test suite (Release)" \
        "$dotnet_cmd" test tests/VioletToolBox.Tests -c Release
fi

# Step 4: WPF host cross-compile gate. The full build runs the XAML markup
# compiler; the Compile target alone skips it, so generated members such as
# InitializeComponent and the named controls are missing until a real build.
run_step "$logs_dir/step4-wpf-host-compile.log" \
    "Step 4: cross-compile WPF host (Debug)" \
    "$dotnet_cmd" build src/VioletToolBox.csproj -c Debug -p:EnableWindowsTargeting=true

# Step 5: publish the Avalonia host for the target RID. The bundle is
# self-contained on purpose: a distributed .app cannot assume the recipient has
# the matching .NET runtime installed.
run_step "$logs_dir/step5-desktop-publish-osx-arm64.log" \
    "Step 5: publish Avalonia host (Release, osx-arm64)" \
    "$dotnet_cmd" publish src/VioletToolBox.Desktop/VioletToolBox.Desktop.csproj \
        -c Release -r osx-arm64 --self-contained true -o dist/publish-osx-arm64

# Step 6: dry-run bundle assembly. This validates the layout, the Info.plist
# rendering and the Windows-artifact guard without codesign or hdiutil.
run_step "$logs_dir/step6-package-dry-run.log" \
    "Step 6: assemble .app bundle (dry run)" \
    bash scripts/macos/package-macos.sh --dry-run

echo "all gate steps passed"
