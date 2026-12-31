#!/bin/bash
# Makes a folder with the Windows app that runs on computers without .NET. Works on a Mac, Linux
# or Windows (in Git Bash), and needs the .NET SDK 10.
#
#   ./publish.sh        for most computers (x64)
#   ./publish.sh arm64  for computers with an Arm processor
set -euo pipefail
cd "$(dirname "$0")"

processor="${1:-x64}"
output="publish/$processor"

dotnet publish Crosscode/Crosscode.csproj \
    --configuration Release --runtime "win-$processor" --self-contained true \
    --output "$output" -verbosity:quiet

echo "The app is in Windows/$output. Start Crosscode.exe there."
