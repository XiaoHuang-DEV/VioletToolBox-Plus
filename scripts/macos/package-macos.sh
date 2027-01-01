#!/usr/bin/env bash
# Assemble an Apple Silicon .app bundle from a published VioletToolBox-Plus
# output directory. On macOS the bundle is ad-hoc signed and a DMG is created;
# on other operating systems those steps are skipped with an explicit message.
#
# Usage:
#   package-macos.sh [--publish-dir <dir>] [--output-dir <dir>] [--dry-run]
#                    [--sign-identity <identity>] [--notarize]
#
# The script never invokes dotnet and never downloads a binary. It only
# rearranges an already published payload into the bundle layout.
#
# Signing is ad-hoc by default so a local build stays runnable. Passing
# --sign-identity switches to a hardened-runtime Developer ID signature, and
# --notarize additionally submits the archive to Apple and staples the ticket.
# Without a Developer ID certificate only the ad-hoc path can be exercised.
#
# Options:
#   --publish-dir <dir>  Published output directory
#                        (default: <repo-root>/dist/publish-osx-arm64)
#   --output-dir <dir>   Where to write the .app and DMG
#                        (default: <repo-root>/dist/macos)
#   --dry-run            Assemble the bundle in a temp directory, print its
#                        tree, and skip codesigning and DMG creation
#   --sign-identity <id> Developer ID Application identity, for example
#                        "Developer ID Application: Name (TEAMID)". Defaults to
#                        $MACOS_SIGN_IDENTITY when the flag is omitted
#   --notarize           Submit the signed archive to Apple and staple the
#                        ticket. Requires MACOS_NOTARY_APPLE_ID,
#                        MACOS_NOTARY_PASSWORD and MACOS_TEAM_ID, and implies
#                        --sign-identity
#   -h, --help           Show this help
set -euo pipefail

# ---------------------------------------------------------------------------
# Paths are derived from the script location, never from the caller's cwd.
# ---------------------------------------------------------------------------
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../.." && pwd)"

bundle_name="VioletToolBox"
bundle_id="com.violettoolbox.app"
bundle_category="public.app-category.developer-tools"
min_system_version="12.0"

publish_dir="$repo_root/dist/publish-osx-arm64"
output_dir="$repo_root/dist/macos"
dry_run=0
sign_identity="${MACOS_SIGN_IDENTITY:-}"
notarize=0

usage() {
    cat >&2 <<EOF
Usage: $(basename "$0") [options]

  --publish-dir <dir>    Published output directory (default: $publish_dir)
  --output-dir <dir>     Where to write the .app and DMG (default: $output_dir)
  --dry-run              Assemble the bundle in a temp directory, print its tree,
                         and skip codesigning and DMG creation
  --sign-identity <id>   Developer ID Application identity for a hardened-runtime
                         signature (default: \$MACOS_SIGN_IDENTITY)
  --notarize             Submit to Apple and staple the ticket; implies
                         --sign-identity and requires MACOS_NOTARY_APPLE_ID,
                         MACOS_NOTARY_PASSWORD and MACOS_TEAM_ID
  -h, --help             Show this help
EOF
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        --publish-dir)
            [ "$#" -ge 2 ] || { echo "error: --publish-dir requires a value" >&2; exit 2; }
            publish_dir="$2"; shift 2 ;;
        --output-dir)
            [ "$#" -ge 2 ] || { echo "error: --output-dir requires a value" >&2; exit 2; }
            output_dir="$2"; shift 2 ;;
        --sign-identity)
            [ "$#" -ge 2 ] || { echo "error: --sign-identity requires a value" >&2; exit 2; }
            sign_identity="$2"; shift 2 ;;
        --notarize)
            notarize=1; shift ;;
        --dry-run)
            dry_run=1; shift ;;
        -h|--help)
            usage; exit 0 ;;
        *)
            echo "error: unknown argument: $1" >&2
            usage; exit 2 ;;
    esac
done

# Resolve a possibly relative path against the repository root.
resolve_absolute() {
    local p="$1"
    case "$p" in
        /*) printf '%s\n' "$p" ;;
        *)  printf '%s\n' "$repo_root/$p" ;;
    esac
}

publish_dir="$(resolve_absolute "$publish_dir")"
output_dir="$(resolve_absolute "$output_dir")"
version_json="$repo_root/assets/Version.json"

# ---------------------------------------------------------------------------
# Validation
# ---------------------------------------------------------------------------
[ -f "$version_json" ] || { echo "error: version file not found: $version_json" >&2; exit 1; }
[ -d "$publish_dir" ] || { echo "error: publish directory not found: $publish_dir" >&2; exit 1; }

# Extract a quoted JSON string without relying on jq.
extract_json_string() {
    local key="$1" file="$2"
    sed -n "s/.*\"$key\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$file" | head -n 1
}

# Extract a bare JSON number without relying on jq.
extract_json_number() {
    local key="$1" file="$2"
    sed -n "s/.*\"$key\"[[:space:]]*:[[:space:]]*\([0-9][0-9]*\).*/\1/p" "$file" | head -n 1
}

app_display_name="$(extract_json_string appName "$version_json")"
version="$(extract_json_string version "$version_json")"
build="$(extract_json_number build "$version_json")"
[ -n "$version" ] || { echo "error: cannot read version from $version_json" >&2; exit 1; }
[ -n "$build" ] || build="1"

# Top-level entries that must never be copied into a shipped bundle.
forbidden_entries=(src frontend tests docs installer .github .git node_modules _tools vendor)

for entry in "${forbidden_entries[@]}"; do
    if [ -e "$publish_dir/$entry" ]; then
        echo "error: publish directory contains a non-shippable entry: $entry" >&2
        exit 1
    fi
done

is_darwin=0
if [ "$(uname -s)" = "Darwin" ]; then
    is_darwin=1
fi

# macOS-only tool availability check. On non-Darwin hosts the tools are
# expected to be absent and the matching steps are skipped below.
need_tool() {
    local tool="$1"
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "error: required macOS tool not found: $tool" >&2
        exit 1
    fi
}

if [ "$is_darwin" -eq 1 ]; then
    need_tool codesign
    need_tool hdiutil
    need_tool plutil
fi

# Signing intent is validated before any file is copied. A notarization request
# without an identity cannot produce a submittable archive, and the credentials
# stay in the environment so they never reach the repository or the bundle.
if [ "$notarize" -eq 1 ] && [ -z "$sign_identity" ]; then
    echo "error: --notarize requires --sign-identity or \$MACOS_SIGN_IDENTITY" >&2
    exit 2
fi

if [ -n "$sign_identity" ] && [ "$is_darwin" -ne 1 ]; then
    echo "error: signing requires macOS; this host is $(uname -s)" >&2
    exit 1
fi

if [ "$notarize" -eq 1 ]; then
    missing_vars=""
    for required_var in MACOS_NOTARY_APPLE_ID MACOS_NOTARY_PASSWORD MACOS_TEAM_ID; do
        if [ -z "${!required_var:-}" ]; then
            missing_vars="$missing_vars $required_var"
        fi
    done
    if [ -n "$missing_vars" ]; then
        echo "error: --notarize requires:$missing_vars" >&2
        exit 2
    fi
fi

# ---------------------------------------------------------------------------
# Assemble the bundle
# ---------------------------------------------------------------------------
if [ "$dry_run" -eq 1 ]; then
    stage_dir="$(mktemp -d -t violettoolbox-macos.XXXXXX)"
    bundle_dir="$stage_dir/$bundle_name.app"
else
    rm -rf -- "$output_dir"
    mkdir -p -- "$output_dir"
    bundle_dir="$output_dir/$bundle_name.app"
    rm -rf -- "$bundle_dir"
fi

contents_dir="$bundle_dir/Contents"
macos_dir="$contents_dir/MacOS"
resources_dir="$contents_dir/Resources"
mkdir -p -- "$macos_dir" "$resources_dir"

# Copy the published payload flattened into MacOS. The native executable is
# placed below with an explicit executable bit.
shopt -s dotglob
for entry in "$publish_dir"/*; do
    name="$(basename "$entry")"
    if [ "$name" = "$bundle_name" ]; then
        continue
    fi
    cp -R -- "$entry" "$macos_dir/"
done
shopt -u dotglob

# Drop debug symbols, build leftovers and the crash-dump helper; none are
# needed by the app at runtime, and a default publish can leave them behind.
find "$macos_dir" -type f \( \
    -name '*.pdb' -o -name '*.xml' -o -name '*.cs' -o -name '*.csproj' -o \
    -name '*.sln' -o -name '*.map' -o -name '*.lib' -o -name '*.exp' -o \
    -name '*.ilk' -o -name '*.user' -o -name '*.suo' \
\) -delete
rm -f -- "$macos_dir/createdump"

executable_src="$publish_dir/$bundle_name"
if [ ! -f "$executable_src" ]; then
    if [ -f "$publish_dir/$bundle_name.exe" ]; then
        echo "error: publish directory contains the Windows executable $bundle_name.exe; an osx-arm64 publish is required" >&2
    else
        echo "error: native executable not found: $executable_src" >&2
    fi
    exit 1
fi
cp -R -- "$executable_src" "$macos_dir/$bundle_name"
chmod +x "$macos_dir/$bundle_name"

# libusb powers the native EDL transport and macOS has no system copy, so the
# bundle carries its own. The dylib is signed together with the app by --deep.
libusb_src="$repo_root/vendor/macos/libusb-1.0.dylib"
if [ -f "$libusb_src" ]; then
    mkdir -p -- "$contents_dir/Frameworks"
    cp -- "$libusb_src" "$contents_dir/Frameworks/libusb-1.0.dylib"
    chmod 755 "$contents_dir/Frameworks/libusb-1.0.dylib"
else
    echo "warning: vendor/macos/libusb-1.0.dylib not found; EDL will report a missing runtime"
fi

# License texts travel with the bundle: the LGPL runtime needs its notice, and the
# application license is what the project already ships at the repository root.
licenses_dir="$resources_dir/licenses"
mkdir -p -- "$licenses_dir"
if [ -f "$repo_root/vendor/macos/libusb-COPYING.LGPL-2.1" ]; then
    cp -- "$repo_root/vendor/macos/libusb-COPYING.LGPL-2.1" "$licenses_dir/libusb-LGPL-2.1.txt"
fi
if [ -f "$repo_root/LICENSE" ]; then
    cp -- "$repo_root/LICENSE" "$licenses_dir/VioletToolBox-LICENSE.txt"
fi

# Bundle icon. The source lives in assets/ so the same artwork drives the
# Windows icon and the macOS bundle icon.
icon_src="$repo_root/assets/logo2.icns"
if [ -f "$icon_src" ]; then
    cp -- "$icon_src" "$resources_dir/AppIcon.icns"
else
    echo "warning: assets/logo2.icns not found; the bundle keeps the generic icon"
fi

# Render Info.plist from the template with placeholders substituted.
plist_template="$script_dir/Info.plist.template"
[ -f "$plist_template" ] || { echo "error: Info.plist template not found: $plist_template" >&2; exit 1; }
plist_file="$contents_dir/Info.plist"

sed \
    -e "s|__CFBUNDLE_EXECUTABLE__|$bundle_name|g" \
    -e "s|__CFBUNDLE_IDENTIFIER__|$bundle_id|g" \
    -e "s|__CFBUNDLE_NAME__|$bundle_name|g" \
    -e "s|__CFBUNDLE_DISPLAY_NAME__|${app_display_name:-$bundle_name}|g" \
    -e "s|__CFBUNDLE_SHORT_VERSION__|$version|g" \
    -e "s|__CFBUNDLE_VERSION__|$build|g" \
    -e "s|__MIN_SYSTEM_VERSION__|$min_system_version|g" \
    -e "s|__BUNDLE_CATEGORY__|$bundle_category|g" \
    -e "s|__COPYRIGHT__|Copyright © 2026 VioletToolBox-Plus contributors|g" \
    "$plist_template" > "$plist_file"

# Validate the property list with the native macOS plutil. The GNUstep plutil
# that ships on some Linux distributions is not a compatible replacement.
if [ "$is_darwin" -eq 1 ]; then
    plutil -lint "$plist_file"
else
    echo "note: non-macOS host; skipping Info.plist lint"
fi

# ---------------------------------------------------------------------------
# macOS-only steps
# ---------------------------------------------------------------------------
if [ "$is_darwin" -ne 1 ]; then
    echo "note: not running on macOS; skipping codesign"
elif [ "$dry_run" -eq 1 ]; then
    echo "note: dry-run enabled; skipping codesign"
elif [ -n "$sign_identity" ]; then
    need_tool security
    if ! security find-identity -v -p codesigning | grep -Fq -- "$sign_identity"; then
        echo "error: signing identity not found in the keychain: $sign_identity" >&2
        exit 1
    fi
    entitlements_file="$script_dir/entitlements.plist"
    [ -f "$entitlements_file" ] || { echo "error: entitlements not found: $entitlements_file" >&2; exit 1; }
    echo "codesigning (hardened runtime): $bundle_dir"
    codesign --force --deep --timestamp --options runtime \
        --entitlements "$entitlements_file" --sign "$sign_identity" "$bundle_dir"
    codesign --verify --deep --strict --verbose=2 "$bundle_dir"
else
    echo "codesigning (ad-hoc): $bundle_dir"
    codesign --force --deep --sign - "$bundle_dir"
fi

if [ "$dry_run" -eq 1 ]; then
    echo "note: dry-run enabled; skipping DMG creation"
    echo
    echo "bundle tree:"
    (cd "$bundle_dir/.." && find "$bundle_name.app" -print | sort)
    echo
    echo "dry-run complete: $bundle_dir"
    exit 0
fi

if [ "$is_darwin" -ne 1 ]; then
    echo "note: not running on macOS; skipping DMG creation"
    echo "bundle assembled without signature or DMG: $bundle_dir"
    exit 0
fi

dmg_name="$bundle_name-$version-arm64.dmg"
dmg_path="$output_dir/$dmg_name"
rm -f -- "$dmg_path"

if [ "$notarize" -eq 1 ]; then
    need_tool xcrun
    need_tool ditto
    # notarytool accepts a zip, a DMG or a .pkg; the zip keeps the bundle intact
    # so the stapled ticket lands on the .app inside the DMG as well.
    zip_path="$output_dir/$bundle_name-$version-arm64.zip"
    rm -f -- "$zip_path"
    echo "creating notarization archive: $zip_path"
    ditto -c -k --keepParent "$bundle_dir" "$zip_path"
    echo "submitting for notarization"
    xcrun notarytool submit "$zip_path" \
        --apple-id "$MACOS_NOTARY_APPLE_ID" \
        --password "$MACOS_NOTARY_PASSWORD" \
        --team-id "$MACOS_TEAM_ID" \
        --wait
    echo "stapling the ticket to the bundle"
    xcrun stapler staple "$bundle_dir"
    xcrun stapler validate "$bundle_dir"
    rm -f -- "$zip_path"
fi

echo "creating DMG: $dmg_path"
hdiutil create -volname "$bundle_name" -srcfolder "$bundle_dir" -ov -format UDZO "$dmg_path"

if [ "$notarize" -eq 1 ]; then
    # The DMG is a separate notarizable container; stapling it keeps the
    # download verifiable without an online check at first launch.
    echo "stapling the ticket to the DMG"
    xcrun stapler staple "$dmg_path"
fi

echo "done: $bundle_dir"
echo "done: $dmg_path"
