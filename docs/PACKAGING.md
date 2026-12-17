# Optional MSIX package

The portable build and the installer don't need this. The MSIX package gives the app a package identity, which Kora uses for a Windows startup task instead of the `Run` registry value. That path hasn't been tested end to end.

## Building the package

Use a Windows 11 x64 development machine with the .NET 10 SDK and a Windows SDK containing `MakeAppx.exe` and `SignTool.exe`. Validate the portable application first.

```powershell
.\scripts\package-msix.ps1
```

This script runs core tests, publishes a self-contained desktop build, stages the manifest/assets and invokes MakeAppx with validation enabled. Its default output is **unsigned**:

```text
artifacts\Kora-Island-0.1.0-x64.msix
```

An unsigned MSIX is not an install-ready release. No certificate or private key is supplied. The script neither creates a certificate, changes trust, installs the package, nor bypasses Windows policy.

A developer with an appropriate authorized signing identity can pass its current-user certificate thumbprint:

```powershell
.\scripts\package-msix.ps1 -CertificateThumbprint YOUR_CERTIFICATE_THUMBPRINT
```

The manifest's placeholder Publisher is `CN=KoraIsland.Local`. The certificate subject and Publisher must match. For an actual project/release signing identity, update both the manifest and the script's subject check deliberately. Signing does not by itself make Windows trust a certificate. Follow Microsoft's deployment guidance and your organization's policy; do not disable signature checks or install an untrusted certificate casually.

The manifest's `MaxVersionTested` is compatibility metadata required for packaging, not a record that this code was tested on that Windows build.

## Primary references

- Package identity: <https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps>
- Desktop startup-task declaration: <https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-desktop-startuptask>
- MakeAppx: <https://learn.microsoft.com/en-us/windows/msix/package/create-app-package-with-makeappx-tool>

## Drop runtime dependencies

The self-contained publish now includes ASP.NET Core for the optional Drop listener, QRCoder, and System.Management. No separate runtime installation is required for that publish. A framework-dependent build needs the matching .NET Desktop and ASP.NET Core runtimes. The October 2 test publish with the existing staged Voice engine and user docs measured 382.3 MiB across 660 files. This task did not measure an isolated pre/post publish size delta.
