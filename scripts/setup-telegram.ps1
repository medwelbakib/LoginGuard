param([string]$UserSid)
$ErrorActionPreference = 'Stop'
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $UserSid) { $UserSid = $me.User.Value }
if (-not ([Security.Principal.WindowsPrincipal]$me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -UserSid $UserSid"
    exit
}
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$app = Join-Path $env:ProgramFiles 'LoginGuard'
try {
    if (-not (Test-Path "$app\LoginGuard.exe")) { throw 'Run Install.bat first' }
    Write-Host "1. In Telegram, open @BotFather and send /newbot"
    Write-Host "2. Copy the token it gives you`n"
    $token = (Read-Host 'Paste token here (right-click) and press Enter').Trim()
    if ($token -notmatch '^\d+:[\w-]{30,}$') { throw 'That does not look like a bot token' }
    try { $bot = (Invoke-RestMethod "https://api.telegram.org/bot$token/getMe").result }
    catch { throw 'Telegram did not accept this token, or there is no internet' }

    $code = Get-Random -Minimum 100000 -Maximum 999999
    Write-Host "`n3. Open https://t.me/$($bot.username), press Start, then send this code: $code"
    Write-Host 'Waiting up to 5 minutes...'
    $chat = $null
    $end = (Get-Date).AddMinutes(5)
    while (-not $chat -and (Get-Date) -lt $end) {
        Start-Sleep 2
        try { $updates = (Invoke-RestMethod "https://api.telegram.org/bot$token/getUpdates").result } catch { continue }
        $chat = $updates | Where-Object { $_.message.text -eq "$code" } | Select-Object -Last 1 | ForEach-Object { $_.message.chat.id }
    }
    if (-not $chat) { throw 'Code not received' }

    # Lock the file down before writing the token into it.
    $file = "$app\telegram.txt"
    Set-Content $file ''
    icacls $file /inheritance:r /grant '*S-1-5-18:F' '*S-1-5-32-544:F' "*${UserSid}:R" | Out-Null
    if ($LASTEXITCODE) { Remove-Item $file; throw 'Could not protect the token file' }
    Set-Content $file $token, $chat -Encoding ascii
    Invoke-RestMethod "https://api.telegram.org/bot$token/sendMessage" -Method Post -Body @{ chat_id = $chat; text = "LoginGuard connected to $env:COMPUTERNAME" } | Out-Null
    Write-Host "`nDONE. Check Telegram for the test message."
} catch { Write-Host "`nFAILED: $($_.Exception.Message)" }
Read-Host 'Press Enter to close'
