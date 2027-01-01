# Builds Crosscode and takes light and dark screenshots of it with sample data.
# Usage: .\screenshots.ps1 [output folder] [build folder]
param(
    [string]$OutputFolder = "$PSScriptRoot\..\screenshots\windows",
    [string]$BuildFolder = "$PSScriptRoot\Crosscode\bin\Screenshots"
)
$ErrorActionPreference = "Stop"

# The app does not get the current folder of PowerShell, so it needs full paths.
$OutputFolder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFolder)
$BuildFolder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BuildFolder)
New-Item -ItemType Directory -Force $OutputFolder | Out-Null

# Only Debug builds can take screenshots.
dotnet build "$PSScriptRoot\Crosscode\Crosscode.csproj" --configuration Debug --output $BuildFolder --verbosity quiet
if ($LASTEXITCODE -ne 0) {
    throw "The app could not be built."
}
$app = Join-Path $BuildFolder "Crosscode.exe"
$script:failedPictures = @()

# Terminal and Name are only for pictures with a terminal, or with a file name that differs from the scene.
function Take([int]$Number, [string]$Scene, [string]$Grouping, [string]$Terminal = "hidden", [string]$Name = $Scene) {
    $running = @()
    foreach ($appearance in "light", "dark") {
        $file = Join-Path $OutputFolder "$Number-$Name-$appearance.png"
        # One text instead of a list, because Start-Process does not put quotes around paths with spaces.
        $arguments = "--screenshot `"$file`" --scene $Scene --terminal $Terminal " +
            "--set appearance=$appearance --set colorScheme=crosscode --set grouping=$Grouping --set zoomPercent=100"
        $process = Start-Process $app -ArgumentList $arguments -PassThru
        # Without asking for this now, Windows forgets the exit code when the app closes.
        $null = $process.Handle
        $running += [pscustomobject]@{ Process = $process; File = $file }
    }
    foreach ($picture in $running) {
        $picture.Process.WaitForExit()
        if ($picture.Process.ExitCode -ne 0) {
            $script:failedPictures += $picture.File
        }
    }
}

Take 1 chat project
Take 2 steps group
Take 3 models status
Take 4 projects project
Take 5 settings project
Take 6 environment project
Take 7 project project
Take 8 importing project
Take 9 code project
Take 10 thread project
Take 11 chat project below chat-terminal-below
Take 12 thread project right code-terminal-right
Take 13 reply project
Take 14 workPlace project
Take 15 effort project
Take 16 pictures project
Take 17 permissions project
Take 18 permissionRequest project
Take 19 branches project
Take 20 context project
Take 21 settingsSessions project hidden settings-sessions
Take 22 settingsEditor project hidden settings-editor
Take 23 settingsAgents project hidden settings-agents
Take 24 settingsFiles project hidden settings-files
Take 25 handoff project
Take 26 signInNeeded project hidden sign-in-needed
Take 27 signIn project hidden sign-in
Take 28 rewind project
Take 29 commands project
Take 30 skills project
Take 31 skillEditor project hidden skill-editor
Take 32 openRouter project hidden openrouter-models
Take 32 newSkill project hidden new-skill
Take 33 plugins project
Take 34 newPlugin project hidden new-plugin
Take 35 pluginBuilder project hidden plugin-builder
Take 36 pluginPermission project hidden plugin-permission
Take 37 pluginProblem project hidden plugin-problem
Take 38 pluginInstall project hidden plugin-install
Take 39 plugin project
Take 40 pluginPanel project hidden plugin-panel
Take 41 chatPlugin project hidden chat-plugin
Take 42 checklist project
Take 43 pluginMentions project hidden plugin-mentions
Take 44 pluginInChat project hidden plugin-in-chat
Take 45 pluginFormInChat project hidden plugin-form-in-chat
Take 46 pluginInfo project hidden plugin-info
Take 47 pluginVersions project hidden plugin-versions
Take 48 settingsLanguages project hidden settings-languages
Take 49 missingLanguage project hidden missing-language
Take 50 installLanguage project hidden install-language
Take 51 addMenu project hidden add-menu
Take 52 shortTurns project hidden short-turns

if ($failedPictures.Count -gt 0) {
    throw "These pictures could not be taken:`n$($failedPictures -join "`n")"
}
Write-Host "The pictures are in $OutputFolder"
