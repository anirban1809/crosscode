#!/bin/bash
# Builds Crosscode and takes light and dark screenshots of it with sample data.
# Usage: ./screenshots.sh [output folder] [build folder]
set -euo pipefail

cd "$(dirname "$0")"
output_folder="${1:-../screenshots}"
build_folder="${2:-build}"
mkdir -p "$output_folder"
output_folder="$(cd "$output_folder" && pwd)"

xcodebuild -project Crosscode.xcodeproj -scheme Crosscode -configuration Debug \
    -derivedDataPath "$build_folder" build -quiet
app="$build_folder/Build/Products/Debug/Crosscode.app/Contents/MacOS/Crosscode"

# The last two are only for pictures with a terminal: its place, and a name for the file.
take() {
    local number="$1" scene="$2" grouping="$3" terminal="${4:-hidden}" name="${5:-$2}"
    for appearance in light dark; do
        "$app" --screenshot "$output_folder/$number-$name-$appearance.png" --scene "$scene" \
            --terminal "$terminal" \
            -appearance "$appearance" -colorScheme crosscode -sidebarGrouping "$grouping" -showsEachAgent NO -zoomPercent 100 \
            -ApplePersistenceIgnoreState YES 2>/dev/null &
    done
    wait
}

take 1 chat project
take 2 steps group
take 3 models status
take 4 projects project
take 5 settings project
take 6 environment project
take 7 project project
take 8 importing project
take 9 code project
take 10 thread project
take 11 chat project below chat-terminal-below
take 12 thread project right code-terminal-right
take 13 reply project
take 14 workPlace project
take 15 effort project
take 16 pictures project
take 17 permissions project
take 18 permissionRequest project
take 19 branches project
take 20 context project
take 21 settingsSessions project hidden settings-sessions
take 22 settingsEditor project hidden settings-editor
take 23 settingsAgents project hidden settings-agents
take 24 settingsFiles project hidden settings-files
take 25 handoff project
take 26 signInNeeded project hidden sign-in-needed
take 27 signIn project hidden sign-in
take 28 rewind project
take 29 commands project
take 30 skills project
take 31 skillEditor project hidden skill-editor
take 32 openRouter project hidden openrouter-models
take 32 newSkill project hidden new-skill
take 33 plugins project
take 34 newPlugin project hidden new-plugin
take 35 pluginBuilder project hidden plugin-builder
take 36 pluginPermission project hidden plugin-permission
take 37 pluginProblem project hidden plugin-problem
take 38 pluginInstall project hidden plugin-install
take 39 plugin project
take 40 pluginPanel project hidden plugin-panel
take 41 chatPlugin project hidden chat-plugin
take 42 checklist project
take 43 pluginMentions project hidden plugin-mentions
take 44 pluginInChat project hidden plugin-in-chat
take 45 pluginFormInChat project hidden plugin-form-in-chat
take 46 pluginInfo project hidden plugin-info
take 47 pluginVersions project hidden plugin-versions
take 48 settingsLanguages project hidden settings-languages
take 49 missingLanguage project hidden missing-language
take 50 installLanguage project hidden install-language
take 51 addMenu project hidden add-menu
take 52 shortTurns project hidden short-turns
