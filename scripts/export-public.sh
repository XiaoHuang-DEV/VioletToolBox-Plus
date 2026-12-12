#!/usr/bin/env bash
# Export the release-facing tree of VioletToolBox-Plus for the public repository.
#
# Usage:
#   export-public.sh <ref> <output-dir> [--exclude-proprietary | --strip-testkeys]
#
# The exported tree is produced from git, so only tracked files are considered.
# Internal-only material is always dropped: acceptance checklists, review notes,
# change summaries kept for the development repository.
#
#   --exclude-proprietary  drop the Qualcomm tools that carry no redistribution grant
#   --strip-testkeys       also drop tests/fixtures/avb (breaks AvbRebuilderTests)
set -euo pipefail

if [ "$#" -lt 2 ]; then
    echo "usage: $0 <ref> <output-dir> [--exclude-proprietary | --strip-testkeys]" >&2
    echo "  --exclude-proprietary  drop the Qualcomm tools that have no redistribution grant" >&2
    echo "  --strip-testkeys       drop tests/fixtures/avb (AvbRebuilderTests then fails)" >&2
    exit 2
fi

ref="$1"
out="$2"
mode="${3:-}"

repo_root="$(git rev-parse --show-toplevel)"
cd "$repo_root"

if ! git rev-parse --verify --quiet "$ref^{commit}" >/dev/null; then
    echo "unknown ref: $ref" >&2
    exit 1
fi

rm -rf -- "$out"
mkdir -p -- "$out"

git archive --format=tar "$ref" | tar -x -C "$out"

# Internal documents: acceptance checklists, review notes and audit reports are
# maintained only in the development repository.
while IFS= read -r path; do
    [ -n "$path" ] && rm -rf -- "$out/$path"
done <<'EXCLUDE'
docs/RELEASE-CHECKLIST.md
docs/REVIEW.md
docs/CHANGES-SINCE-3.2.321.md
EXCLUDE

# Windows shortcuts are local dev artifacts: they carry the machine name and the
# developer's checkout path, so they never reach the public tree.
find "$out" -type f -name "*.lnk" -delete

# AOSP test keys are Apache-2.0 public material, already declared in
# THIRD_PARTY_NOTICES.md with provenance, and AvbRebuilderTests fails without
# them. They stay in by default so the exported tree is testable; pass
# --strip-testkeys when a public mirror must carry no key material at all.
if [ "$mode" = "--strip-testkeys" ]; then
    rm -rf -- "$out/tests/fixtures/avb"
    echo "dropped tests/fixtures/avb"
fi

if [ "$mode" = "--exclude-proprietary" ]; then
    # Qualcomm flashing tools ship without a redistribution grant. They stay in the
    # development repository only; the public export must not carry them.
    rm -f -- "$out/vendor/tools/fh_loader.exe" \
              "$out/vendor/tools/QSaharaServer.exe" \
              "$out/vendor/exe/NDM.exe" \
              "$out/vendor/exe/Neko.exe"
    echo "dropped Qualcomm tools (fh_loader, QSaharaServer, NDM, Neko)"
fi

echo "exported $(git rev-parse --short "$ref") -> $out"
echo "files: $(find "$out" -type f | wc -l)"

leaks=$(find "$out" -type f \( -iname "*.pem" -o -iname "*.pfx" -o -iname "*.p12" -o -iname "*.key" \) \
    -not -path "$out/tests/fixtures/avb/*" | head -5)
if [ -n "$leaks" ]; then
    echo "unexpected key material:" >&2
    echo "$leaks" >&2
    exit 1
fi

if grep -rIl -E "internal-docs|BRICK-RISK|MAIN-AUDIT" "$out" --include="*.md" >/dev/null 2>&1; then
    echo "internal document references remain:" >&2
    grep -rIl -E "internal-docs|BRICK-RISK|MAIN-AUDIT" "$out" --include="*.md" >&2
    exit 1
fi

echo "checks passed"
