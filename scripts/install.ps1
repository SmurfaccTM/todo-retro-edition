# Builds To Do - Retro Edition and installs it for the current Windows user. Run it again to update.
# Needs the .NET 10 SDK, and Developer Mode (Settings > System > Advanced), because the app is not signed.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\src\RetroTodo.App\RetroTodo.App.csproj'
$target = Join-Path $env:LOCALAPPDATA 'Programs\RetroTodo'
$name = 'RetroTodo.StickyNote'

$mode = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -ErrorAction SilentlyContinue
if ($mode.AllowDevelopmentWithoutDevLicense -ne 1) { throw 'Turn on Developer Mode in Windows Settings first, then run this again.' }

# For the card on the Widgets Board. Most PCs already have it, because other apps bring it along.
$runtime = Get-AppxPackage 'Microsoft.WindowsAppRuntime.2' | Where-Object { [version]$_.Version -ge [version]'2.7.0.0' }
if (-not $runtime) { throw 'Install the Windows App Runtime 2.7 or newer first: https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads' }

$build = Join-Path ([IO.Path]::GetTempPath()) ('RetroTodo-' + [guid]::NewGuid().ToString('N'))
try {
    dotnet publish $project -c Release -r win-x64 --self-contained false -o $build -v quiet --nologo
    if ($LASTEXITCODE -ne 0) { throw 'The app could not be built.' }

    # Ask a running copy to save and close.
    Start-Process (Join-Path $build 'RetroTodo.exe') 'quit' -Wait
    for ($i = 0; (Get-Process RetroTodo -ErrorAction SilentlyContinue) -and $i -lt 40; $i++) { Start-Sleep -Milliseconds 250 }
    if (Get-Process RetroTodo -ErrorAction SilentlyContinue) { throw 'To Do - Retro Edition is still running. Quit it, then run this again.' }

    if (Test-Path $target) { Remove-Item $target -Recurse -Force }
    New-Item $target -ItemType Directory -Force | Out-Null
    Copy-Item (Join-Path $build '*') $target -Recurse
}
finally {
    if (Test-Path $build) { Remove-Item $build -Recurse -Force }
}

Add-AppxPackage -Register (Join-Path $target 'AppxManifest.xml') -ForceUpdateFromAnyVersion

# The Widgets Board does not notice an unsigned app until it restarts. Windows starts it again by itself.
Stop-Process -Name WidgetBoard, WidgetService, Widgets -Force -ErrorAction SilentlyContinue
$family = (Get-AppxPackage $name).PackageFamilyName
Start-Process "shell:AppsFolder\$family!App"
Write-Host 'Installed. The note is on your screen, and in the Start menu as "To Do - Retro Edition".'
Write-Host 'For the card: press Win+W, choose "+" and pin "To Do - Retro Edition".'
