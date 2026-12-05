$ErrorActionPreference = 'Stop'

# Runs Sluice's own uninstaller (Inno Setup's unins000.exe, found through its uninstall registry key) silently. It
# closes a running Sluice, stops the WinDivert driver and removes the firewall rules; settings in %APPDATA%\Sluice
# are kept.
[array]$keys = Get-UninstallRegistryKey -SoftwareName 'Sluice'

if ($keys.Count -eq 1) {
  $packageArgs = @{
    packageName    = $env:ChocolateyPackageName
    fileType       = 'exe'
    silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    validExitCodes = @(0)
    file           = ($keys[0].UninstallString -replace '"', '')
  }
  Uninstall-ChocolateyPackage @packageArgs
} elseif ($keys.Count -eq 0) {
  Write-Warning "Sluice isn't installed any more (no uninstall entry found)."
} else {
  Write-Warning "$($keys.Count) uninstall entries match 'Sluice'; none was removed. Uninstall Sluice from Settings > Apps."
  $keys | ForEach-Object { Write-Warning "- $($_.DisplayName)" }
}
