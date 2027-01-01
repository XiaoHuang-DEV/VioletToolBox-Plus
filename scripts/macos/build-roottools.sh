#!/usr/bin/env bash
# Build the two host tools upstream does not ship as macOS binaries: kptools
# from KernelPatch and magiskboot from Magisk. Both are compiled from the
# pinned source tags on an Apple Silicon Mac and installed into the per-user
# drop-in folder that ToolResolver probes for self-built binaries:
#
#   ~/Library/Application Support/VioletToolBox/toolchain/local
#
# Usage:
#   build-roottools.sh [--only kptools|magiskboot] [--work-dir <dir>]
#                      [--jobs <n>] [--force] [--dry-run]
#
# Options:
#   --only <tool>      Build only one tool (kptools or magiskboot); default both
#   --work-dir <dir>   Clone and build directory (default: ${TMPDIR:-/tmp}/vtb-roottools)
#   --jobs <n>         Parallel compile jobs (default: CPU count)
#   --force            Rebuild and overwrite an existing installed binary
#   --dry-run          Print the plan without cloning, compiling or writing
#   -h, --help         Show this help
#
# Environment:
#   VTB_GITHUB_MIRROR  Optional prefix for GitHub clones, for example
#                      https://ghfast.top/ ; the official URL is used when unset
#
# Requirements: macOS 13+ on Apple Silicon, Xcode Command Line Tools (clang,
# make), git, and for magiskboot a nightly Rust toolchain with rust-src
# (rustup toolchain install nightly && rustup component add rust-src --toolchain nightly).
#
# Both products are copyleft: kptools is GPL-2.0-only (KernelPatch) and
# magiskboot is GPL-3.0 (Magisk). They stay in the user folder and are never
# added to the repository or the signed application bundle.
set -euo pipefail

# Fixed upstream tags. Bump both together with the documentation when a new
# upstream release has been reviewed.
readonly KP_TAG="0.9.0"
readonly MAGISK_TAG="v31.1"
readonly KP_URL="https://github.com/bmax121/KernelPatch.git"
readonly MAGISK_URL="https://github.com/topjohnwu/Magisk.git"
readonly KP_LICENSE="GPL-2.0-only (https://github.com/bmax121/KernelPatch/blob/${KP_TAG}/LICENSE)"
readonly MAGISK_LICENSE="GPL-3.0 (https://github.com/topjohnwu/Magisk/blob/${MAGISK_TAG}/LICENSE)"

readonly HOST_TRIPLE="aarch64-apple-darwin"

usage() {
    cat <<'EOF'
Build kptools (KernelPatch) and magiskboot (Magisk) from pinned source tags on
an Apple Silicon Mac and install them into the per-user tool folder
~/Library/Application Support/VioletToolBox/toolchain/local

Usage:
  build-roottools.sh [--only kptools|magiskboot] [--work-dir <dir>]
                     [--jobs <n>] [--force] [--dry-run]

Options:
  --only <tool>      Build only one tool (kptools or magiskboot); default both
  --work-dir <dir>   Clone and build directory (default: ${TMPDIR:-/tmp}/vtb-roottools)
  --jobs <n>         Parallel compile jobs (default: CPU count)
  --force            Rebuild and overwrite an existing installed binary
  --dry-run          Print the plan without cloning, compiling or writing
  -h, --help         Show this help

Environment:
  VTB_GITHUB_MIRROR  Optional prefix for GitHub clones, for example
                     https://ghfast.top/ ; the official URL is used when unset
EOF
}

die() {
    printf '错误：%s\n' "$*" >&2
    exit 1
}

# ---------------------------------------------------------------------------
# Argument parsing. Unknown flags and malformed values fail before any work.
# ---------------------------------------------------------------------------
only=""
work_dir=""
jobs=""
force=0
dry_run=0

while [[ $# -gt 0 ]]; do
    case "$1" in
        --only)
            [[ $# -ge 2 ]] || die "--only 需要一个参数（kptools 或 magiskboot）"
            only="$2"
            shift 2
            ;;
        --only=*)
            only="${1#*=}"
            shift
            ;;
        --work-dir)
            [[ $# -ge 2 ]] || die "--work-dir 需要一个目录参数"
            work_dir="$2"
            shift 2
            ;;
        --work-dir=*)
            work_dir="${1#*=}"
            shift
            ;;
        --jobs)
            [[ $# -ge 2 ]] || die "--jobs 需要一个正整数"
            jobs="$2"
            shift 2
            ;;
        --jobs=*)
            jobs="${1#*=}"
            shift
            ;;
        --force)
            force=1
            shift
            ;;
        --dry-run)
            dry_run=1
            shift
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            printf '错误：未知参数 %s\n\n' "$1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

case "$only" in
    ""|kptools|magiskboot) ;;
    *) die "--only 只接受 kptools 或 magiskboot，收到：$only" ;;
esac

if [[ -n "$jobs" ]]; then
    [[ "$jobs" =~ ^[1-9][0-9]*$ ]] || die "--jobs 必须是正整数，收到：$jobs"
fi

if [[ -z "$work_dir" ]]; then
    work_dir="${TMPDIR:-/tmp}/vtb-roottools"
fi

# ---------------------------------------------------------------------------
# Platform and destination. The folder matches ToolchainPaths.LocalToolsDirectory:
#   <LocalDataDirectory>/VioletToolBox/toolchain/local
# ---------------------------------------------------------------------------
dest_dir="${HOME}/Library/Application Support/VioletToolBox/toolchain/local"
mirror="${VTB_GITHUB_MIRROR:-}"

host_os="$(uname -s)"
host_arch="$(uname -m)"
if [[ "$host_os" != "Darwin" ]]; then
    if [[ "$dry_run" -eq 1 ]]; then
        printf '提示：当前系统是 %s，不是 MacOS；--dry-run 只打印计划，不会执行任何步骤\n' "$host_os"
    else
        die "此脚本只能在 MacOS 上运行（当前系统：$host_os）"
    fi
fi

if [[ -z "$jobs" ]]; then
    if [[ "$host_os" == "Darwin" ]]; then
        jobs="$(sysctl -n hw.ncpu 2>/dev/null || echo 4)"
    else
        jobs="$(getconf _NPROCESSORS_ONLN 2>/dev/null || echo 4)"
    fi
fi

should_build() {
    [[ -z "$only" || "$only" == "$1" ]]
}

# ---------------------------------------------------------------------------
# Execution helpers. Every side effect goes through run() or run_in() so the
# dry-run mode prints the exact command instead of executing it.
# ---------------------------------------------------------------------------
run() {
    if [[ "$dry_run" -eq 1 ]]; then
        printf '[dry-run] %s\n' "$*"
    else
        "$@"
    fi
}

run_in() {
    local dir="$1"
    shift
    if [[ "$dry_run" -eq 1 ]]; then
        printf '[dry-run] (cd %s && %s)\n' "$dir" "$*"
    else
        (cd "$dir" && "$@")
    fi
}

require_cmd() {
    command -v "$1" >/dev/null 2>&1 || die "缺少命令 $1，请先安装 $2"
}

print_license_notice() {
    local tool="$1" tag="$2" repo="$3" license="$4"
    printf '\n许可提示：%s 来自 %s 标签 %s，许可 %s\n' "$tool" "$repo" "$tag" "$license"
    printf '  该二进制属于用户自建产物，只保存在 %s\n' "$dest_dir"
    printf '  再次分发二进制时必须同时履行对应 GPL 义务，提供或指明对应源码\n'
}

# ---------------------------------------------------------------------------
# Preconditions: tools and compilers. Skipped under --dry-run so the plan can
# be printed on any machine.
# ---------------------------------------------------------------------------
if [[ "$dry_run" -eq 0 ]]; then
    require_cmd git "Git（xcode-select --install 会同时安装 git）"
    require_cmd make "Xcode Command Line Tools：xcode-select --install"
    require_cmd install "MacOS 自带的 install 命令"
    if [[ "$host_arch" != "arm64" ]]; then
        die "当前 CPU 架构是 $host_arch；脚本只构建 Apple Silicon（arm64）产物"
    fi
    if should_build kptools; then
        require_cmd clang "Xcode Command Line Tools：xcode-select --install"
    fi
    if should_build magiskboot; then
        require_cmd cargo "Rust 工具链（https://rustup.rs）"
        require_cmd rustc "Rust 工具链（https://rustup.rs）"
    fi
fi

printf '== VioletToolBox 工具自建 ==\n'
printf '系统：%s %s  并行：%s\n' "$host_os" "$host_arch" "$jobs"
printf '源码目录：%s\n' "$work_dir"
printf '安装目录：%s\n' "$dest_dir"

# ---------------------------------------------------------------------------
# kptools: KernelPatch tools/ is a plain C program with a Makefile; upstream
# documents `cd tools && make` for host builds and ships no macOS binary.
# ---------------------------------------------------------------------------
build_kptools() {
    local src_dir="${work_dir}/KernelPatch"
    local built="${src_dir}/tools/kptools"
    local target="${dest_dir}/kptools"

    printf '\n-- kptools（KernelPatch %s）\n' "$KP_TAG"
    if [[ -x "$target" && "$force" -eq 0 && "$dry_run" -eq 0 ]]; then
        printf '已存在 %s，使用 --force 可重新构建\n' "$target"
        return 0
    fi

    if [[ ! -d "${src_dir}/.git" ]]; then
        run git clone --depth 1 --branch "$KP_TAG" "${mirror}${KP_URL}" "$src_dir"
    else
        printf '复用已有源码目录 %s\n' "$src_dir"
    fi

    run_in "${src_dir}/tools" make clean
    run_in "${src_dir}/tools" make -j"$jobs"

    run mkdir -p "$dest_dir"
    run install -m 0755 "$built" "$target"

    if [[ "$dry_run" -eq 0 ]]; then
        printf '已安装 %s\n' "$target"
        shasum -a 256 "$target" | awk '{print "sha256: "$1}'
    else
        printf '[dry-run] shasum -a 256 %s\n' "$target"
    fi
    print_license_notice kptools "$KP_TAG" "$KP_URL" "$KP_LICENSE"
}

# ---------------------------------------------------------------------------
# magiskboot: Magisk v31.1 added native host builds for Linux and macOS. The
# crate needs nightly Rust (unstable features) and its git submodules (cxx-rs,
# lz4 and friends); the output path differs depending on whether the Android
# cargo config applies, so both known locations are checked.
# ---------------------------------------------------------------------------
build_magiskboot() {
    local src_dir="${work_dir}/Magisk"
    local target="${dest_dir}/magiskboot"
    local cargo=(cargo)

    printf '\n-- magiskboot（Magisk %s）\n' "$MAGISK_TAG"
    if [[ -x "$target" && "$force" -eq 0 && "$dry_run" -eq 0 ]]; then
        printf '已存在 %s，使用 --force 可重新构建\n' "$target"
        return 0
    fi

    if [[ ! -d "${src_dir}/.git" ]]; then
        run git clone --depth 1 --branch "$MAGISK_TAG" --recurse-submodules --shallow-submodules \
            "${mirror}${MAGISK_URL}" "$src_dir"
    else
        printf '复用已有源码目录 %s\n' "$src_dir"
    fi

    if command -v rustup >/dev/null 2>&1 && rustup toolchain list 2>/dev/null | grep -q '^nightly'; then
        cargo=(cargo +nightly)
        run rustup component add rust-src --toolchain nightly
    fi

    local built=""
    local candidates=(
        "${src_dir}/native/out/rust/${HOST_TRIPLE}/release/magiskboot"
        "${src_dir}/native/src/target/${HOST_TRIPLE}/release/magiskboot"
        "${src_dir}/native/src/target/release/magiskboot"
    )

    if [[ "$dry_run" -eq 1 ]]; then
        run_in "${src_dir}/native/src" "${cargo[@]}" build --release -p magiskboot --bin magiskboot --target "$HOST_TRIPLE"
        printf '[dry-run] 候选产物：%s\n' "${candidates[*]}"
        run mkdir -p "$dest_dir"
        run install -m 0755 "<magiskboot>" "$target"
        printf '[dry-run] shasum -a 256 %s\n' "$target"
    else
        run_in "${src_dir}/native/src" "${cargo[@]}" build --release -p magiskboot --bin magiskboot --target "$HOST_TRIPLE" \
            || die "magiskboot 编译失败；请确认已安装 nightly Rust 与 rust-src 组件（rustup component add rust-src --toolchain nightly），并参考 Magisk 构建文档"

        for candidate in "${candidates[@]}"; do
            if [[ -x "$candidate" ]]; then
                built="$candidate"
                break
            fi
        done
        [[ -n "$built" ]] || die "编译完成但未找到 magiskboot 产物（已检查：${candidates[*]}）"

        run mkdir -p "$dest_dir"
        run install -m 0755 "$built" "$target"
        printf '已安装 %s\n' "$target"
        shasum -a 256 "$target" | awk '{print "sha256: "$1}'
    fi

    print_license_notice magiskboot "$MAGISK_TAG" "$MAGISK_URL" "$MAGISK_LICENSE"
}

if should_build kptools; then
    build_kptools
fi

if should_build magiskboot; then
    build_magiskboot
fi

printf '\n完成：重新启动 VioletToolBox 后，工具状态会从用户工具目录读取上述二进制\n'
