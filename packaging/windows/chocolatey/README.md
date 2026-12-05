# Chocolatey package

The `sluice` package for the [Chocolatey community repository](https://community.chocolatey.org/packages/sluice). It
contains no binaries: `tools/chocolateyinstall.ps1` downloads the release installer from GitHub, checks its SHA-256 and
runs it silently (`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-`); `tools/chocolateyuninstall.ps1` runs Sluice's own
uninstaller silently.

```powershell
choco install sluice      # as administrator
choco upgrade sluice
choco uninstall sluice
```

## A new release

1. In `sluice.nuspec` set `<version>` and the `releaseNotes` link; in `tools/chocolateyinstall.ps1` set `url64bit` and
   `checksum64` (the release's `Sluice-Setup-<version>-x64.exe.sha256`).
2. `choco pack packaging/windows/chocolatey/sluice.nuspec`
3. Test it on a clean Windows machine (as administrator): `choco install sluice --source .`, start Sluice, then
   `choco uninstall sluice`.
4. `choco push sluice.<version>.nupkg --source https://push.chocolatey.org/ --api-key <key>`. The key is on the owner's
   chocolatey.org account. The package then goes through Chocolatey's automatic checks and moderation.

Doing this from the release workflow is #330.
