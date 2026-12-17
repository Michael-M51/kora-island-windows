# Primary implementation references

API and product references used while building Kora Island. See the [third-party notices](../THIRD_PARTY_NOTICES.md) for the voice engine, vendored code and other dependencies.

## Product reference

- DynamicLake public product page: <https://www.dynamiclake.com/>. Used to understand the floating-island utility concept and feature categories. No proprietary code, extracted imagery, font files, logos or branding are included.

## Framework and build

- .NET 10 overview: <https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/overview>
- Windows-targeting build setting: <https://learn.microsoft.com/en-us/dotnet/core/tools/sdk-errors/netsdk1100>
- Official SDK download: <https://dotnet.microsoft.com/download/dotnet/10.0>

## Media

- GSMTC manager: <https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionmanager?view=winrt-26100>
- Playback controls: <https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionplaybackcontrols?view=winrt-26100>
- Timeline properties: <https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessiontimelineproperties?view=winrt-26100>
- Nullable playback rate: <https://learn.microsoft.com/en-us/uwp/api/windows.media.control.globalsystemmediatransportcontrolssessionplaybackinfo.playbackrate?view=winrt-26100>

## Core Audio and windowing

- Endpoint volume: <https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nn-endpointvolume-iaudioendpointvolume>
- Endpoint notification client and callback constraints: <https://learn.microsoft.com/en-us/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immnotificationclient>
- Volume callback data: <https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/ns-endpointvolume-audio_volume_notification_data>
- Rounded native window-region ownership: <https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowrgn>
- Managed DPI background guidance: <https://learn.microsoft.com/en-us/windows/win32/hidpi/declaring-managed-apps-dpi-aware>. This is background/legacy guidance; validate actual current WPF per-monitor behavior on the chosen runtime.

## Packaging

- Package identity: <https://learn.microsoft.com/en-us/windows/apps/desktop/modernize/grant-identity-to-nonpackaged-apps>
- Desktop startup-task declaration: <https://learn.microsoft.com/en-us/uwp/schemas/appxpackage/uapmanifestschema/element-desktop-startuptask>
- MakeAppx packaging: <https://learn.microsoft.com/en-us/windows/msix/package/create-app-package-with-makeappx-tool>

Use official API references to resolve errors encountered in the first Windows build. Do not infer a successful end-to-end permission flow from the existence of an API page or a well-formed manifest.

## Drop and hardware controls

- LocalSend protocol: <https://github.com/localsend/protocol>
- Kestrel endpoints: <https://learn.microsoft.com/en-us/aspnet/core/fundamentals/servers/kestrel/endpoints>
- QRCoder package and license: <https://www.nuget.org/packages/QRCoder/1.8.0>
- System.Management package: <https://www.nuget.org/packages/System.Management/10.0.12>
- Audio sessions: <https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nn-audiopolicy-iaudiosessionmanager2>
- Physical-monitor VCP reads: <https://learn.microsoft.com/en-us/windows/win32/api/lowlevelmonitorconfigurationapi/nf-lowlevelmonitorconfigurationapi-getvcpfeatureandvcpfeaturereply>
- Laptop WMI brightness: <https://learn.microsoft.com/en-us/windows/win32/wmicoreprov/wmimonitorbrightness>
- Controller battery reports: <https://learn.microsoft.com/en-us/uwp/api/windows.gaming.input.rawgamecontroller.trygetbatteryreport>
