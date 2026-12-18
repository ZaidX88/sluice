<#
  Release install test on a Windows runner (#292): installs Sluice-Setup-<version>-x64.exe silently with outbound
  network blocked for it, checks what Setup put in place, runs the CLI and the app, captures curl through a local
  SOCKS5 tunnel, uninstalls and checks that nothing is left.

    pwsh .github/install-test/windows.ps1 -Version <v> -Dist <dir with the installer> -ProfileFile <install-test.sluice> -Out <dir>

  Every check is reported; the script fails at the end when any failed. Needs administrator rights and Python 3
  (the hosted runners have both).
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Dist,
    [Parameter(Mandatory)][string]$ProfileFile,
    [Parameter(Mandatory)][string]$Out
)
$ErrorActionPreference = 'Stop'
$script:failed = @()
function Check([string]$what, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Host "  ok    $what" }
    else { Write-Host "  FAIL  $what $detail"; $script:failed += $what }
}
function Step([string]$s) { Write-Host "`n== $s" }

New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$ProfileFile = (Resolve-Path $ProfileFile).Path
$setup = (Resolve-Path (Join-Path $Dist "Sluice-Setup-$Version-x64.exe")).Path
$app = Join-Path $env:ProgramFiles 'Sluice'
$exes = 'Sluice.Desktop.exe', 'Sluice.Cli.exe', 'sing-box.exe' | ForEach-Object { Join-Path $app $_ }
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6F0E8B2C-5A3D-4E8B-9C71-5C1CE0000001}_is1'
$startMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'

Step 'Checksum'
$want = ((Get-Content "$setup.sha256") -split '\s+')[0]
Check 'the installer matches its .sha256' ((Get-FileHash $setup -Algorithm SHA256).Hash.ToLower() -eq $want)

# ------------------------------------------------------------------ install, offline
# Outbound blocked by default, with the runner's own processes (and the DNS client in svchost) still allowed so the
# job keeps reporting, and explicit block rules for Setup and Sluice's programs. Setup must succeed and the CLI start:
# the installer holds everything (.NET, WinDivert, sing-box) and downloads nothing (DECISIONS.md, 2026-11-22).
Step 'Install with outbound network blocked'
$profiles = Get-NetFirewallProfile | Select-Object Name, DefaultOutboundAction
$runner = Get-Process -Name 'Runner.Worker', 'Runner.Listener' -ErrorAction SilentlyContinue | ForEach-Object Path | Sort-Object -Unique
$group = 'Sluice install test'
try {
    foreach ($p in $runner + "$env:SystemRoot\System32\svchost.exe") {
        New-NetFirewallRule -Group $group -DisplayName "allow $p" -Direction Outbound -Action Allow -Program $p | Out-Null
    }
    foreach ($p in @($setup) + $exes) {
        New-NetFirewallRule -Group $group -DisplayName "block $p" -Direction Outbound -Action Block -Program $p | Out-Null
    }
    Set-NetFirewallProfile -All -DefaultOutboundAction Block
    $probe = Start-Process curl.exe -ArgumentList '-s', '-m', '5', '-o', 'NUL', 'https://example.com' -PassThru -Wait -NoNewWindow
    Check 'outbound network is blocked (curl fails)' ($probe.ExitCode -ne 0)

    $p = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=$Out\setup.log" -PassThru -Wait
    Check "Setup exits with 0" ($p.ExitCode -eq 0) "(exit code $($p.ExitCode))"
    $v = & (Join-Path $app 'Sluice.Cli.exe') --version
    Check "Sluice.Cli --version offline prints $Version" ("$v" -like "Sluice $Version*") "(printed: $v)"
}
finally {
    foreach ($fp in $profiles) { Set-NetFirewallProfile -Name $fp.Name -DefaultOutboundAction $fp.DefaultOutboundAction }
    Get-NetFirewallRule -Group $group -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}

# ------------------------------------------------------------------ what Setup put in place
Step 'Installed files, shortcut, firewall rules, uninstall entry'
foreach ($f in 'Sluice.Desktop.exe', 'Sluice.Cli.exe', 'coreclr.dll', 'WinDivert.dll', 'WinDivert64.sys', 'sing-box.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md', 'unins000.exe') {
    Check "$f installed" (Test-Path (Join-Path $app $f))
}
Check 'no .pdb files installed' (-not (Get-ChildItem $app -Filter *.pdb -Recurse))
$rc = Get-Content (Join-Path $app 'Sluice.Desktop.runtimeconfig.json') -Raw | ConvertFrom-Json
Check 'the app is self-contained (runtimeconfig has includedFrameworks)' ($null -ne $rc.runtimeOptions.includedFrameworks)

$lnk = Join-Path $startMenu 'Sluice.lnk'
Check 'Start Menu shortcut' (Test-Path $lnk)
if (Test-Path $lnk) {
    $item = (New-Object -ComObject Shell.Application).NameSpace($startMenu).ParseName('Sluice.lnk')
    $appId = $item.ExtendedProperty('System.AppUserModel.ID')
    Check 'shortcut app ID is "Sluice"' ($appId -eq 'Sluice') "(found: $appId)"
    $target = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath
    Check 'shortcut target is the installed app' ($target -eq (Join-Path $app 'Sluice.Desktop.exe')) "(found: $target)"
}
Check 'no desktop shortcut (unchecked by default)' (-not (Test-Path (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'Sluice.lnk')))

foreach ($r in @(@{ Name = 'Sluice'; Exe = 'Sluice.Desktop.exe' }, @{ Name = 'Sluice CLI'; Exe = 'Sluice.Cli.exe' })) {
    $rule = Get-NetFirewallRule -DisplayName $r.Name -ErrorAction SilentlyContinue
    $prog = if ($rule) { ($rule | Get-NetFirewallApplicationFilter).Program } else { $null }
    Check "firewall rule ""$($r.Name)"" allows inbound for $($r.Exe)" (
        $rule -and $rule.Direction -eq 'Inbound' -and $rule.Action -eq 'Allow' -and $rule.Enabled -eq 'True' -and
        $prog -eq (Join-Path $app $r.Exe)) "(program: $prog)"
}

$entry = Get-ItemProperty $uninstallKey -ErrorAction SilentlyContinue
Check 'uninstall entry' ($null -ne $entry)
Check "uninstall entry version $Version" ($entry.DisplayVersion -eq $Version) "(found: $($entry.DisplayVersion))"

# ------------------------------------------------------------------ the app runs
Step 'The app renders its pages (--screenshot)'
$shots = Join-Path $Out 'screenshots'
$p = Start-Process (Join-Path $app 'Sluice.Desktop.exe') -ArgumentList '--screenshot', $shots -PassThru
if (-not $p.WaitForExit(180000)) { $p.Kill(); Check 'Sluice.Desktop --screenshot finishes within 3 minutes' $false }
else { Check 'Sluice.Desktop --screenshot exits with 0' ($p.ExitCode -eq 0) "(exit code $($p.ExitCode))" }
$png = @(Get-ChildItem $shots -Filter *.png -ErrorAction SilentlyContinue)
Check 'screenshots written' ($png.Count -gt 0) "($($png.Count) PNG files)"

# ------------------------------------------------------------------ capture
# curl's connections, captured by WinDivert, go to the relay (allowed in by the "Sluice CLI" firewall rule) and through
# the SOCKS5 test tunnel (Sluice answers DNS with a fake address, looks the name up with public DNS through the tunnel
# and gives the tunnel the address).
Step 'Capture: curl through the SOCKS5 test tunnel'
$socksLog = Join-Path $Out 'socks.log'
$socks = Start-Process python -ArgumentList '-u', (Join-Path $PSScriptRoot '..\..\scripts\linux\test-socks5.py'), '1080' `
    -RedirectStandardOutput $socksLog -RedirectStandardError (Join-Path $Out 'socks.err') -PassThru -NoNewWindow
$cliLog = Join-Path $Out 'cli.log'
$cli = Start-Process (Join-Path $app 'Sluice.Cli.exe') -ArgumentList "`"$ProfileFile`"", '--intercept', '--socks', '127.0.0.1:10808', '--log', 'debug', '--duration', '40' `
    -RedirectStandardOutput $cliLog -RedirectStandardError (Join-Path $Out 'cli.err') -PassThru -NoNewWindow
$ready = $false
for ($i = 0; $i -lt 30 -and -not $ready -and -not $cli.HasExited; $i++) {
    Start-Sleep 1
    $ready = (Get-Content $cliLog -Raw -ErrorAction SilentlyContinue) -match 'interception ON'
}
Check 'capture started' $ready
if ($ready) {
    Start-Sleep 3
    $code = & curl.exe -sS -m 20 -o NUL -w '%{http_code}' https://example.com/
    Check 'curl https://example.com through the tunnel' ($code -match '^[23]\d\d$') "(http $code)"
}
if (-not $cli.WaitForExit(60000)) { $cli.Kill(); Check 'the CLI stops after --duration' $false }
else { Check 'the CLI stops cleanly (exit code 0)' ($cli.ExitCode -eq 0) "(exit code $($cli.ExitCode))" }
Stop-Process -Id $socks.Id -Force -ErrorAction SilentlyContinue
Start-Sleep 1
# Public DNS (#363): Sluice looks example.com up through the tunnel and gives the tunnel the address it got; by name
# only when that lookup fails.
$target = 'example.com'
$m = [regex]::Match((Get-Content $cliLog -Raw -ErrorAction SilentlyContinue), 'example\.com resolved by .* to ([0-9a-fA-F.:]+)')
if ($m.Success) { $target = $m.Groups[1].Value }
Check "the tunnel got curl's connection (SOCKS CONNECT ${target}:443)" (
    (Get-Content $socksLog -Raw -ErrorAction SilentlyContinue).Contains("SOCKS CONNECT ${target}:443"))
$after = & curl.exe -sS -m 20 -o NUL -w '%{http_code}' https://example.com/
Check 'after capture, curl works directly' ($after -match '^[23]\d\d$') "(http $after)"

# ------------------------------------------------------------------ uninstall
Step 'Uninstall'
$p = Start-Process (Join-Path $app 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$Out\uninstall.log" -PassThru -Wait
Check 'the uninstaller exits with 0' ($p.ExitCode -eq 0) "(exit code $($p.ExitCode))"
if ($p.ExitCode) { Get-ChildItem $env:TEMP -Filter 'Setup Log*.txt' -ErrorAction SilentlyContinue | Copy-Item -Destination $Out }
# The uninstaller finishes in a copy of itself; wait for it to remove the folder.
for ($i = 0; $i -lt 60 -and (Test-Path $app); $i++) { Start-Sleep 1 }
Check 'install folder removed' (-not (Test-Path $app))
Check 'Start Menu shortcut removed' (-not (Test-Path $lnk))
Check 'firewall rules removed' (-not (Get-NetFirewallRule -DisplayName 'Sluice', 'Sluice CLI' -ErrorAction SilentlyContinue))
Check 'uninstall entry removed' (-not (Test-Path $uninstallKey))
$svc = Get-Service WinDivert -ErrorAction SilentlyContinue
Check 'the WinDivert driver is not running' ($null -eq $svc -or $svc.Status -ne 'Running') "(status: $($svc.Status))"

Write-Host ''
if ($script:failed.Count) { Write-Host "$($script:failed.Count) check(s) failed:"; $script:failed | ForEach-Object { Write-Host "  - $_" }; exit 1 }
Write-Host 'All checks passed.'
