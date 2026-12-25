# Windows installer

Run from x64 PowerShell with Visual Studio 2022 C++ tools, CMake and the .NET 10 SDK installed:

```powershell
.\packaging\Package-Windows.ps1
```

The result is `build/packages/<version>/BlackjackSimulator-Setup.exe` and its SHA-256 sidecar. The .NET runtime and C++ runtime are included, so the destination needs nothing installed. The first run downloads the Inno Setup compiler into `build/tools`.

The version comes from `<Version>` in `src/Blackjack.Desktop/Blackjack.Desktop.csproj`.

## Publish a release

1. Raise `<Version>`, commit, and run the script.
2. On GitHub, create a release tagged `v<version>` and attach `BlackjackSimulator-Setup.exe`. Keep that file name, because the README's download link depends on it.

The installer is not signed, so Windows warns the first time it is opened.
