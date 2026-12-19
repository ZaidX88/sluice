# winget manifests

The manifests Sluice submits to the Windows Package Manager catalogue
([microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs)), one folder per version, under the package
identifier `ZaidX88.Sluice`.

For a new release:

1. copy the latest folder to `<version>/` and change `PackageVersion`, `ReleaseDate`, `InstallerUrl`,
   `InstallerSha256` (the release's `Sluice-Setup-<version>-x64.exe.sha256`, in upper case) and `ReleaseNotesUrl`;
2. check them with `winget validate --manifest packaging/windows/winget/<version>`;
3. try them on a clean Windows machine: `winget install --manifest packaging/windows/winget/<version>` (needs
   `winget settings --enable LocalManifestFiles` once, as administrator), then `winget uninstall ZaidX88.Sluice`;
4. open a pull request to `microsoft/winget-pkgs` with the three files under `manifests/z/ZaidX88/Sluice/<version>/`.

`ProductCode` is Inno Setup's uninstall key: the `AppId` in `../Sluice.iss` followed by `_is1`. Keep it unchanged, so
winget recognises an installed Sluice and upgrades it in place.
