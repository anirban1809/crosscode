#!/bin/bash
# Builds the Ghostty terminal library (libghostty-vt) for the Windows app.
# The makers only publish its source code and a ready-made Mac version, so the files in
# this folder come from here. Run it again only to move to another version. GhosttyLibrary.cs
# has to match the version, and GhosttyLibraryTests checks that.
#
# It needs Zig 0.17.0 (https://ziglang.org/download). Zig can build for Windows on any computer.
# Usage: ./build-ghostty.sh [path of the zig program]
set -euo pipefail

version="1.1.0"
address="https://release.files.ghostty.org/libghostty-vt/$version/libghostty-vt-$version.tar.gz"
zig="${1:-zig}"
native_folder="$(cd "$(dirname "$0")" && pwd)"

if [ "$("$zig" version)" != "0.17.0" ]; then
    echo "This needs Zig 0.17.0. Pass the path of its zig program." >&2
    exit 1
fi

work_folder="$(mktemp -d)"
trap 'rm -rf "$work_folder"' EXIT
curl --fail --location --output "$work_folder/source.tar.gz" "$address"
mkdir "$work_folder/source"
tar -xzf "$work_folder/source.tar.gz" -C "$work_folder/source" --strip-components 1

# build <Zig's name for the computer> <.NET's name for it> <file name>
build() {
    local target="$1" folder="$2" file_name="$3"
    local output="$work_folder/$folder"
    (cd "$work_folder/source" && "$zig" build \
        -Demit-lib-vt=true -Doptimize=ReleaseFast -Dtarget="$target" --prefix "$output")

    # Windows libraries end up in "bin" and Mac ones in "lib". On the Mac, the plain name
    # is a link to a file with the version in its name, and -L copies that file.
    local built_file
    built_file="$(find "$output" -name "$file_name" | head -n 1)"
    if [ -z "$built_file" ]; then
        echo "The build for $target made no $file_name." >&2
        exit 1
    fi
    mkdir -p "$native_folder/$folder"
    cp -L "$built_file" "$native_folder/$folder/$file_name"
}

build x86_64-windows-gnu win-x64 ghostty-vt.dll
build aarch64-windows-gnu win-arm64 ghostty-vt.dll
build aarch64-macos osx-arm64 libghostty-vt.dylib
