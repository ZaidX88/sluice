$ErrorActionPreference = 'Stop'

# The release installer (Inno Setup) from GitHub, checked against the release's .sha256. A newer installer upgrades an
# installed Sluice in place and closes a running one first.
$packageArgs = @{
  packageName    = $env:ChocolateyPackageName
  fileType       = 'exe'
  url64bit       = 'https://github.com/ZaidX88/sluice/releases/download/v1.0.0/Sluice-Setup-1.0.0-x64.exe'
  checksum64     = 'edc0b30e9da4ec3e30aa421020b98d24e1dfe3bfb03425e2f9a76f0e2fe2dfc2'
  checksumType64 = 'sha256'
  softwareName   = 'Sluice*'
  silentArgs     = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-'
  validExitCodes = @(0)
}

Install-ChocolateyPackage @packageArgs
