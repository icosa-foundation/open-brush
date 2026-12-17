#!/usr/bin/env bash
set -euo pipefail

# Both the app and DMG jobs use the same Developer ID identity and signing tool.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
archive=apple-codesign-0.29.0-x86_64-unknown-linux-musl
curl -fsSL --retry 3 "https://github.com/indygreg/apple-platform-rs/releases/download/apple-codesign/0.29.0/$archive.tar.gz" \
  -o "$work/rcodesign.tar.gz"
echo "dbe85cedd8ee4217b64e9a0e4c2aef92ab8bcaaa41f20bde99781ff02e600002  $work/rcodesign.tar.gz" | sha256sum -c -
tar xzf "$work/rcodesign.tar.gz" -C "$RUNNER_TEMP" --strip-components=1 "$archive/rcodesign"

printf '%s' "$BUILD_CERTIFICATE_BASE64" | base64 --decode > "$work/developer.p12"
printf '%s' "$P12_PASSWORD" > "$work/password"
"$RUNNER_TEMP/rcodesign" sign --p12-file "$work/developer.p12" --p12-password-file "$work/password" "$@"
