# Exact signed tick transport fixture

The native DLL writes a two's-complement signed value through caller-owned storage. The first eight bytes are the unsigned low limb. The next eight bytes are the signed high limb. C++ statically checks the 16-byte layout, eight-byte alignment and field offsets. C# verifies the size and offsets against those returned by the DLL and uses source-generated `LibraryImport` with an `out` value. Casting the high limb to `Int128` before shifting preserves its sign and leaves room for the low limb.

The executable checks both `Int128` extrema, signed values beyond binary64's consecutive integer range, and the carry and sign boundaries between limbs. It checks exact managed summation inside `Int128` and promotion to `BigInteger` for both overflow signs, including a cancellation after promotion. With a tick scale of 10, a 6:5 return crosses the boundary as 12 ticks. The squared return crosses as 144 squared ticks and reduces to 36/25 using the scale squared.

## Run on Windows x64

Use an **x64 Native Tools Command Prompt for Visual Studio** with the C++ workload and .NET 10 SDK. Run from the repository root.

```cmd
dotnet build tests\ExactInterop -c Release
cl /nologo /std:c++20 /W4 /WX /O2 /MT /LD tests\ExactInterop\exact_interop.cpp /Fotests\ExactInterop\obj\Release\net10.0\ /link /OUT:tests\ExactInterop\bin\Release\net10.0\exact_interop_fixture.dll /IMPLIB:tests\ExactInterop\obj\Release\net10.0\exact_interop_fixture.lib
dotnet tests\ExactInterop\bin\Release\net10.0\ExactInterop.dll
```

Verified with MSVC from Visual Studio 2026 18.9.2 and .NET 10 on Windows x64. This fixture covers one scalar limb layout through pointer parameters. Native wide multiplication and overflow checks, production aggregate buffers, archives, and other architectures need separate verification.
