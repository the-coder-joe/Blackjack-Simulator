# Windows installer

## Publish a release

The [Release workflow](../.github/workflows/release.yml) builds the installer on GitHub, runs the tests, installs the result and walks through the app, then publishes it. Nothing is published if a step fails. Push the changes to `master` first, then start it either way:

- On GitHub, open **Actions**, **Release**, **Run workflow**, and enter a version such as `1.1.0`.
- Or push a tag: `git tag v1.1.0`, then `git push origin v1.1.0`.

The version must be higher than the newest release. It comes from what you enter or the tag, so there is no file to edit. The release notes combine [release-notes.md](release-notes.md) with GitHub's list of changes.

The README's download link depends on the file name `BlackjackSimulator-Setup.exe`, so keep it. The installer is not signed, so Windows warns the first time it is opened.

Pushing a branch that changes packaging runs the same steps without publishing. The installer they build is attached to the workflow run.

## Build it locally

Run from x64 PowerShell with Visual Studio 2022 C++ tools, CMake and the .NET 10 SDK installed:

```powershell
.\packaging\Package-Windows.ps1 -Version 1.1.0
```

The result is `build/packages/<version>/BlackjackSimulator-Setup.exe` and its SHA-256 sidecar. The .NET runtime and C++ runtime are included, so the destination needs nothing installed. The first run downloads the Inno Setup compiler into `build/tools`.

## Tuned engine

The script turns on the CMake option `BLACKJACK_TRAINED`. The build then plays several typical setups through a recording copy of the engine ([training.cpp](training.cpp)) and has the compiler tune the shipped DLL from that recording. It adds about 10 seconds. Setups that need the general engine, such as delayed dealing, finish about 20% faster. Most other runs gain only a few percent. The same setups are played again on the finished DLL, and the build stops if any total differs.

The option stays on in `build/native` afterwards and works only for Release builds. To return to ordinary builds, configure again with `-DBLACKJACK_TRAINED=OFF`.
