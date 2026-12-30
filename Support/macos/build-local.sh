#!/bin/bash

# Run from the project root with this project's Unity Editor closed:
# ./Support/macos/build-local.sh

set -euo pipefail

build_names=(
  "macOS OpenXR"
  "Android OpenXR"
  "Android AndroidXR"
  "Android Viewer OpenXR"
  "Android Viewer AndroidXR"
  "Android Meta Quest"
)

for i in "${!build_names[@]}"; do
  printf '%d. %s\n' "$((i + 1))" "${build_names[$i]}"
done
read -r -p 'Select build (1-6): ' choice
case "$choice" in
  1) target=StandaloneOSX; sdk=OpenXR; api=; bundle=false; define= ;;
  2) target=Android; sdk=OpenXR; api=35; bundle=false; define= ;;
  3) target=Android; sdk=AndroidXR; api=35; bundle=true; define= ;;
  4) target=Android; sdk=OpenXR; api=35; bundle=false; define=OPEN_BRUSH_VIEWER ;;
  5) target=Android; sdk=AndroidXR; api=35; bundle=true; define=OPEN_BRUSH_VIEWER ;;
  6) target=Android; sdk=OpenXR; api=34; bundle=false; define=USE_QUEST_PACKAGE_NAME ;;
  *) echo 'Choose a number from 1 to 6.' >&2; exit 2 ;;
esac

read -r -p 'Development build? [y/N]: ' development_answer
development=false
case "$development_answer" in
  y|Y|yes|YES|Yes) development=true ;;
esac

project="$(pwd -P)"
project_version_file="$project/ProjectSettings/ProjectVersion.txt"
if [[ ! -f "$project_version_file" ]]; then
  echo 'Run this script from the Open Brush project root.' >&2
  exit 2
fi

version="$(sed -n 's/^m_EditorVersion: //p' "$project_version_file")"
if [[ -z "$version" ]]; then
  echo 'Could not read the Unity version from ProjectVersion.txt.' >&2
  exit 1
fi

installation_json="$(unity editors path "$version" --format json)"
installation="$('/usr/bin/python3' -c \
  'import json, sys; print(json.load(sys.stdin)["data"]["path"])' \
  <<< "$installation_json")"
editor="$installation/Unity.app/Contents/MacOS/Unity"
java="$installation/PlaybackEngines/AndroidPlayer/OpenJDK/bin/java"
if [[ ! -x "$editor" ]]; then
  echo "Could not locate the Unity Editor executable at $editor." >&2
  exit 1
fi

name="${build_names[$((choice - 1))]// /-}"
output="$project/Builds/$name"
mkdir -p "$output" "$project/Logs"
if [[ "$target" != Android ]]; then
  extension=app
elif [[ "$bundle" == true ]]; then
  extension=aab
else
  extension=apk
fi
artifact="$output/OpenBrush.$extension"
log="$project/Logs/Local-$name.log"

arguments=(
  -batchmode -quit
  -projectPath "$project"
  -buildTarget "$target"
  -logFile "$log"
  -executeMethod BuildTiltBrush.CommandLine
  -btb-target "$target"
  -btb-display "$sdk"
  -btb-out "$artifact"
  -btb-app-id-suffix local
)
if [[ "$target" == Android ]]; then
  if [[ "$bundle" == true ]]; then
    export_type=androidAppBundle
  else
    export_type=androidPackage
  fi
  arguments+=(
    -btb-il2cpp
    -btb-android-target-sdk "$api"
    -androidExportType "$export_type"
  )
fi
if [[ "$development" == true ]]; then
  arguments+=(-btb-bopt Development)
fi

# CI selects Viewer/Quest through csc.rsp. Preserve the file byte-for-byte, including whether
# its last line has a newline, and restore it after either a successful or failed build.
response_file="$project/Assets/csc.rsp"
temporary_dir="$(mktemp -d "${TMPDIR:-/tmp}/open-brush-build.XXXXXX")"
response_backup="$temporary_dir/csc.rsp"
cp "$response_file" "$response_backup"
response_restored=false
bundletool_download=
restore_response_file() {
  if [[ "$response_restored" == false ]]; then
    cp "$response_backup" "$response_file"
    response_restored=true
  fi
}
cleanup() {
  restore_response_file
  if [[ -n "$bundletool_download" ]]; then
    rm -f "$bundletool_download"
  fi
  rm -rf "$temporary_dir"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

if [[ -n "$define" ]]; then
  printf '\n-define:%s\n' "$define" >> "$response_file"
fi

echo "Building ${build_names[$((choice - 1))]}. Log: $log"
if ! "$editor" "${arguments[@]}"; then
  echo "Unity build failed. See $log" >&2
  exit 1
fi
restore_response_file

if [[ "$bundle" == true ]]; then
  if [[ ! -x "$java" ]]; then
    echo "Could not locate the Unity OpenJDK executable at $java." >&2
    exit 1
  fi
  bundletool="$project/Builds/Tools/bundletool-all-1.18.3.jar"
  mkdir -p "$(dirname "$bundletool")"
  if [[ ! -f "$bundletool" ]]; then
    bundletool_download="$(mktemp "$bundletool.download.XXXXXX")"
    curl -fL \
      'https://github.com/google/bundletool/releases/download/1.18.3/bundletool-all-1.18.3.jar' \
      -o "$bundletool_download"
    mv "$bundletool_download" "$bundletool"
    bundletool_download=
  fi
  apk_set="$output/OpenBrush.apks"
  artifact="$output/OpenBrush.apk"
  "$java" -jar "$bundletool" build-apks \
    "--bundle=$output/OpenBrush.aab" \
    "--output=$apk_set" \
    --mode=universal \
    --overwrite
  unzip -p "$apk_set" universal.apk > "$artifact"
fi

echo "Build ready: $artifact"
