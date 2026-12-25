# Windows release package

Run from an x64 Windows PowerShell or PowerShell 7 process with CMake, a C++20 compiler, and the .NET 10 SDK installed. The NuGet packages used by the solution must already be in the global package cache. Restore uses an empty local source to keep packaging offline.

```powershell
.\packaging\Package-Windows.ps1 -Name release-1
```

The script builds the native DLL in Release with one build job, publishes the framework-dependent x64 desktop, and writes a ZIP and SHA-256 sidecar under `build/packages/release-1`. The ZIP contains a per-file checksum manifest. The script verifies the archived files and checks the executable and native DLL architecture. Names must be unique. Failed runs leave their output for inspection.

Extract the ZIP and launch `Blackjack.Desktop.exe`. The destination needs the x64 .NET 10 desktop runtime and the Visual C++ runtime required by the compiler. Keep all extracted files together. Verify the ZIP with `Get-FileHash -Algorithm SHA256` against its sidecar before extraction.

This is a portable application folder, not an installer. A clean-machine launch and the desktop workflow still need separate testing.
