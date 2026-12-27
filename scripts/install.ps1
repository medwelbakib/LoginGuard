# Installs LoginGuard. Run Install.bat, or this script with -Yes to skip the questions.
param([switch]$Yes, [switch]$Worker, [string]$UserSid)
$ErrorActionPreference = 'Stop'

if (-not $Worker) {
    # Part 1: normal user. Explain, ask, start part 2 as admin, then add the shortcut.
    Write-Host @"
LoginGuard takes a webcam photo when someone fails to log in to this PC.

This installer will:
  - compile the program from the src folder into C:\Program Files\LoginGuard
  - turn on Windows logging of failed logins
  - add 3 scheduled tasks: LoginGuard, LoginGuardSend, LoginGuardNotice
  - take one test photo with your webcam
  - put an 'Away mode' shortcut on your desktop

Nothing is sent anywhere unless you set up Telegram yourself.
Uninstall.bat reverses these changes.

"@
    if (-not $Yes -and (Read-Host 'Install on this PC? (y/n)') -notmatch '^(y|yes)$') { exit }
    $me = [Security.Principal.WindowsIdentity]::GetCurrent()
    $result = Join-Path $env:ProgramFiles 'LoginGuard\Photos\install-result.txt'
    $started = Get-Date
    try {
        Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Worker -UserSid $($me.User.Value)"
        if (-not (Test-Path $result) -or (Get-Item $result).LastWriteTime -lt $started) { throw 'The admin step did not finish' }
        $msg = Get-Content $result
        if ($msg -like 'INSTALLED*') {
            $link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Away mode.lnk'))
            $link.TargetPath = Join-Path $env:ProgramFiles 'LoginGuard\LoginGuard.exe'
            $link.Arguments = 'away'
            $link.IconLocation = "$env:WINDIR\System32\imageres.dll,73"
            $link.Save()
            # The test photo is not a failed login, so mark it as seen.
            $local = Join-Path $env:LOCALAPPDATA 'LoginGuard'
            New-Item -ItemType Directory -Force $local | Out-Null
            Set-Content (Join-Path $local 'last-seen.txt') (Get-Date -Format 'yyyy-MM-dd_HH-mm-ss-fff')
        }
    } catch { $msg = "NOT INSTALLED: $($_.Exception.Message)" }
    Write-Host "`n$msg"
    if (-not $Yes) { Read-Host 'Press Enter to close' | Out-Null }
    exit
}

# Part 2: admin.
$app = Join-Path $env:ProgramFiles 'LoginGuard'
$photos = Join-Path $app 'Photos'
$result = Join-Path $photos 'install-result.txt'
try {
    # Updating: close our own tasks (an open notice window would block the update).
    Get-ScheduledTask LoginGuard, LoginGuardSend, LoginGuardNotice -ErrorAction SilentlyContinue | Stop-ScheduledTask
    Start-Sleep 1
    if (Get-Process LoginGuard -ErrorAction SilentlyContinue) { throw 'LoginGuard is running. Stop Away mode and try again' }
    New-Item -ItemType Directory -Force $photos | Out-Null
    # Photos are private: only you, admins and SYSTEM. You can view and delete, not change.
    icacls $photos /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "*${UserSid}:(OI)(CI)(RX,D,DC)" | Out-Null
    if ($LASTEXITCODE) { throw 'Could not protect the photo folder' }
    # Photos waiting for Telegram: admins and SYSTEM only.
    New-Item -ItemType Directory -Force "$app\Outbox" | Out-Null
    icacls "$app\Outbox" /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' | Out-Null
    if ($LASTEXITCODE) { throw 'Could not protect the outbox folder' }

    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $fw = Split-Path $csc
    $refs = @('System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Net.Http.dll', "$fw\System.Runtime.dll", "$fw\System.Runtime.InteropServices.WindowsRuntime.dll", "$fw\System.Threading.Tasks.dll", "$fw\System.Runtime.WindowsRuntime.dll")
    $refs += 'Foundation', 'Media', 'Graphics', 'Storage', 'Devices' | ForEach-Object { "$env:WINDIR\System32\WinMetadata\Windows.$_.winmd" }
    & $csc /nologo /target:winexe /platform:x64 /optimize "/out:$app\LoginGuard.exe" ($refs | ForEach-Object { "/r:$_" }) "$(Split-Path $PSScriptRoot)\src\*.cs"
    if ($LASTEXITCODE) { throw 'Compile failed' }

    # Make Windows record failed sign-ins. Remember if it was off, for uninstall.
    $sub = '{0CCE9215-69AE-11D9-BED3-505054503030}'
    # The backup file has a numeric setting (2 = failure), so this works in every Windows language.
    $backup = Join-Path $app 'audit-backup.csv'
    auditpol /backup /file:$backup | Out-Null
    $line = Get-Content $backup | Where-Object { $_ -like "*$sub*" } | Select-Object -First 1
    Remove-Item $backup -Force
    if (-not $line) { throw 'Could not read the audit setting' }
    if (-not ([int]($line -split ',')[-1] -band 2)) { Set-Content "$app\audit-was-off.txt" 'x' }
    auditpol /set /subcategory:$sub /failure:enable | Out-Null
    if ($LASTEXITCODE) { throw 'Could not enable failed sign-in auditing' }

    # Only attempts made through Windows itself (S-1-5-18 = SYSTEM). Browsers also cause failed logins
    # when they check the Windows password, for example before showing saved passwords.
    # Logon types: 2 = sign-in at the PC, 7 = unlock, 11 = cached sign-in. Network logons are ignored.
    $xml = @"
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Takes a webcam photo after a failed sign-in.</Description></RegistrationInfo>
  <Triggers><EventTrigger><Enabled>true</Enabled><Subscription>&lt;QueryList&gt;&lt;Query Id="0" Path="Security"&gt;&lt;Select Path="Security"&gt;*[System[(EventID=4625)]] and *[EventData[Data[@Name='SubjectUserSid']='S-1-5-18']] and *[EventData[Data[@Name='LogonType']='2' or Data[@Name='LogonType']='7' or Data[@Name='LogonType']='11']]&lt;/Select&gt;&lt;/Query&gt;&lt;/QueryList&gt;</Subscription></EventTrigger></Triggers>
  <Principals><Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context="Author"><Exec><Command>"$app\LoginGuard.exe"</Command></Exec></Actions>
</Task>
"@
    Register-ScheduledTask -TaskName LoginGuard -Xml $xml -Force | Out-Null

    $settings = @{ AllowStartIfOnBatteries = $true; DontStopIfGoingOnBatteries = $true }
    # Sends waiting photos: started after each photo, at boot, and when a network connects.
    $class = Get-CimClass -Namespace root/Microsoft/Windows/TaskScheduler -ClassName MSFT_TaskEventTrigger
    $net = New-CimInstance -CimClass $class -ClientOnly
    $net.Enabled = $true
    $net.Subscription = '<QueryList><Query Id="0" Path="Microsoft-Windows-NetworkProfile/Operational"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[(EventID=10000)]]</Select></Query></QueryList>'
    Register-ScheduledTask -TaskName LoginGuardSend -Force -Trigger (New-ScheduledTaskTrigger -AtStartup), $net `
        -Action (New-ScheduledTaskAction -Execute "$app\LoginGuard.exe" -Argument send) `
        -Principal (New-ScheduledTaskPrincipal -UserId S-1-5-18) `
        -Settings (New-ScheduledTaskSettingsSet @settings -MultipleInstances Queue -ExecutionTimeLimit (New-TimeSpan -Minutes 30)) | Out-Null

    # Shows failed logins after unlock (8) or sign-in, as the normal user.
    $name = (New-Object Security.Principal.SecurityIdentifier $UserSid).Translate([Security.Principal.NTAccount]).Value
    $class = Get-CimClass -Namespace root/Microsoft/Windows/TaskScheduler -ClassName MSFT_TaskSessionStateChangeTrigger
    $unlock = New-CimInstance -CimClass $class -ClientOnly -Property @{ Enabled = $true; StateChange = [uint32]8; UserId = $name }
    Register-ScheduledTask -TaskName LoginGuardNotice -Force -Trigger $unlock, (New-ScheduledTaskTrigger -AtLogOn -User $name) `
        -Action (New-ScheduledTaskAction -Execute "$app\LoginGuard.exe" -Argument notice) `
        -Principal (New-ScheduledTaskPrincipal -UserId $name -LogonType Interactive) `
        -Settings (New-ScheduledTaskSettingsSet @settings -MultipleInstances Queue -ExecutionTimeLimit ([TimeSpan]::Zero)) | Out-Null

    # Test run as SYSTEM, the same way the real trigger runs it.
    $count = @(Get-ChildItem $photos -Filter *.jpg).Count
    Start-ScheduledTask LoginGuard
    $deadline = (Get-Date).AddSeconds(50)
    do { Start-Sleep 1 } while ((Get-ScheduledTask LoginGuard).State -ne 'Ready' -and (Get-Date) -lt $deadline)
    if (@(Get-ChildItem $photos -Filter *.jpg).Count -gt $count) { $msg = 'INSTALLED, test photo OK' }
    else { $msg = 'INSTALLED, but test photo FAILED. See log.txt' }
} catch { $msg = "INSTALL FAILED: $_" }
if (Test-Path $photos) { Set-Content $result $msg }
Write-Host $msg
