# Removes To Do - Retro Edition. Your tasks stay in %LOCALAPPDATA%\RetroTodo; delete that folder yourself if you don't want them.
$ErrorActionPreference = 'Stop'
$target = Join-Path $env:LOCALAPPDATA 'Programs\RetroTodo'
$exe = Join-Path $target 'RetroTodo.exe'

if (Test-Path $exe) { Start-Process $exe 'quit' -Wait }
for ($i = 0; (Get-Process RetroTodo -ErrorAction SilentlyContinue) -and $i -lt 40; $i++) { Start-Sleep -Milliseconds 250 }
Get-AppxPackage 'RetroTodo.StickyNote' | Remove-AppxPackage
if (Test-Path $target) { Remove-Item $target -Recurse -Force }
Write-Host 'Removed. Your tasks are still in' (Join-Path $env:LOCALAPPDATA 'RetroTodo')
