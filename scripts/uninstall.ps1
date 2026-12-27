param([switch]$Worker, [switch]$DeletePhotos)
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:ProgramFiles 'LoginGuard'
$local = Join-Path $env:LOCALAPPDATA 'LoginGuard'

if (-not $Worker) {
    if ((Read-Host 'Remove LoginGuard from this PC? (y/n)') -notmatch '^(y|yes)$') { exit }
    $photosToo = (Read-Host 'Delete all its photos too? (y/n)') -match '^(y|yes)$'
    try {
        $extra = if ($photosToo) { ' -DeletePhotos' } else { '' }
        Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Worker$extra"
        if (Test-Path "$app\LoginGuard.exe") { throw 'the program is still there. Stop Away mode and try again' }
        Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Away mode.lnk') -Force -ErrorAction SilentlyContinue
        if ($photosToo) { Remove-Item $local -Recurse -Force -ErrorAction SilentlyContinue }
        Write-Host "`nLoginGuard was removed."
        if (-not $photosToo) { Write-Host "Photos kept in:`n  $app\Photos`n  $local\Away" }
    } catch { Write-Host "`nNOT REMOVED: $($_.Exception.Message)" }
    Read-Host 'Press Enter to close' | Out-Null
    exit
}

Get-ScheduledTask LoginGuard, LoginGuardSend, LoginGuardNotice -ErrorAction SilentlyContinue | Stop-ScheduledTask
Start-Sleep 1
if (Get-Process LoginGuard -ErrorAction SilentlyContinue) { exit 1 }
foreach ($task in 'LoginGuard', 'LoginGuardSend', 'LoginGuardNotice') {
    Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
}
# Turn failed-login logging off again only if it was off before.
if (Test-Path "$app\audit-was-off.txt") {
    auditpol /set '/subcategory:{0CCE9215-69AE-11D9-BED3-505054503030}' /failure:disable | Out-Null
}
foreach ($item in 'LoginGuard.exe', 'audit-was-off.txt', 'telegram.txt', 'Outbox') {
    if (Test-Path "$app\$item") { Remove-Item "$app\$item" -Recurse -Force }
}
if ($DeletePhotos -and (Test-Path $app)) { Remove-Item $app -Recurse -Force }
