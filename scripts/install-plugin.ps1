# Builds the SessionDock plugin and installs it into Stream Dock.
# Stream Dock is restarted because it keeps the running plugin exe locked
# and only picks up a new plugin folder when it starts.
#
#   powershell -ExecutionPolicy Bypass -File scripts\install-plugin.ps1

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path $PSScriptRoot -Parent
$pluginFolderName = 'com.sessiondock.plugin.sdPlugin'
$publishDir = Join-Path $repoRoot "artifacts\$pluginFolderName"
$installDir = Join-Path $env:APPDATA "HotSpot\StreamDock\plugins\$pluginFolderName"
$streamDockExe = Join-Path ${env:ProgramFiles(x86)} 'StreamDock\StreamDock.exe'

Write-Host "Publishing plugin to $publishDir"
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}
dotnet publish (Join-Path $repoRoot 'src\SessionDock.Plugin\SessionDock.Plugin.csproj') -c Release -r win-x64 --self-contained false -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw 'dotnet publish failed'
}

Write-Host 'Closing Stream Dock'
$streamDock = Get-Process -Name 'StreamDock' -ErrorAction SilentlyContinue
if ($streamDock) {
    # Ask it to close first so it can save its settings; force it only if it does not exit.
    $streamDock | ForEach-Object { [void]$_.CloseMainWindow() }
    $streamDock | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
    $stuck = Get-Process -Name 'StreamDock' -ErrorAction SilentlyContinue
    if ($stuck) {
        $stuck | Stop-Process -Force
        $stuck | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
    }
}
$plugin = Get-Process -Name 'SessionDock.Plugin' -ErrorAction SilentlyContinue
if ($plugin) {
    $plugin | Stop-Process -Force
    $plugin | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
}

Write-Host "Installing to $installDir"
# Windows can release the plugin's file handles a moment after its process exits, so retry the delete.
for ($attempt = 1; Test-Path $installDir; $attempt++) {
    try {
        Remove-Item $installDir -Recurse -Force
    }
    catch {
        if ($attempt -ge 5) {
            throw
        }
        Start-Sleep -Seconds 1
    }
}
Copy-Item $publishDir $installDir -Recurse

Write-Host 'Starting Stream Dock'
Start-Process $streamDockExe

# The Claude Code hook recorder lives outside the Stream Dock plugin folder so hooks keep working
# while the plugin is reinstalled. ~/.claude/settings.json points at this path.
$hookPublishDir = Join-Path $repoRoot 'artifacts\hook'
$hookInstallDir = Join-Path $env:LOCALAPPDATA 'SessionDock\hook'

Write-Host "Publishing hook recorder to $hookPublishDir"
if (Test-Path $hookPublishDir) {
    Remove-Item $hookPublishDir -Recurse -Force
}
dotnet publish (Join-Path $repoRoot 'src\SessionDock.Hook\SessionDock.Hook.csproj') -c Release -r win-x64 --self-contained false -o $hookPublishDir
if ($LASTEXITCODE -ne 0) {
    throw 'dotnet publish failed for the hook recorder'
}

Write-Host "Installing hook recorder to $hookInstallDir"
New-Item -ItemType Directory -Force $hookInstallDir | Out-Null
# A hook that is running right now keeps the exe locked for a moment, so retry the copy.
for ($attempt = 1; ; $attempt++) {
    try {
        Copy-Item (Join-Path $hookPublishDir '*') $hookInstallDir -Recurse -Force
        break
    }
    catch {
        if ($attempt -ge 10) {
            throw
        }
        Start-Sleep -Milliseconds 500
    }
}
