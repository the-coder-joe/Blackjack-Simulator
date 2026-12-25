using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

var count = Native.ReadLayout(out var size, out var low, out var high);
Require(size == 16 && Marshal.SizeOf<SignedLimbs>() == size, "16-byte native and managed layout");
Require(low == 0 && Marshal.OffsetOf<SignedLimbs>(nameof(SignedLimbs.Low)).ToInt32() == low, "low offset");
Require(high == 8 && Marshal.OffsetOf<SignedLimbs>(nameof(SignedLimbs.High)).ToInt32() == high, "high offset");

Int128 beyondBinary64 = (1L << 53) + 1;
Int128[] expected =
[
    0, -1, beyondBinary64, -beyondBinary64, Int128.MaxValue, Int128.MinValue,
    (Int128)1 << 63, -((Int128)1 << 64), (Int128)1 << 64
];
Require(count == expected.Length, "matching sample count");
var transported = new Int128[count];
for (uint i = 0; i < transported.Length; i++)
{
    Require(Native.ReadValue(i, out var limbs) == 1, $"native sample {i} exists");
    transported[i] = limbs.ToInt128();
    Require(transported[i] == expected[i], $"exact signed native sample {i}");
}
Require(Native.ReadValue((uint)count, out _) == 0, "native rejects out-of-range sample");

Require(Sum(transported[2], transported[2], transported[3]) == ((BigInteger)beyondBinary64, false),
    "checked Int128 addition retains more than 53 bits");
Require(Sum(transported[4], 1) == ((BigInteger)Int128.MaxValue + 1, true),
    "positive overflow promotes without losing the triggering term");
Require(Sum(transported[5], -1) == ((BigInteger)Int128.MinValue - 1, true),
    "negative overflow promotes without losing the triggering term");
Require(Sum(transported[4], 1, -1) == ((BigInteger)Int128.MaxValue, true),
    "promotion preserves an exact result after cancellation");

Native.ReadPayout(out var scale, out var sumX, out var sumXX);
Require(scale == 10, "common payout scale for denominators 2 and 5");
Require(sumX.ToInt128() == 12 && sumXX.ToInt128() == 144, "transported ticks and squared ticks");
Require(Reduce(sumX.ToInt128(), scale) == (new BigInteger(6), new BigInteger(5)), "6:5 net return");
Require(Reduce(sumXX.ToInt128(), (BigInteger)scale * scale) == (new BigInteger(36), new BigInteger(25)),
    "squared net return uses squared scale");

Console.WriteLine("Exact interop passed: 16-byte layout, 9 signed values, checked promotion, and 6:5 payout.");

static (BigInteger Value, bool Promoted) Sum(params Int128[] values)
{
    Int128 narrowTotal = 0;
    for (var i = 0; i < values.Length; i++)
    {
        try
        {
            narrowTotal = checked(narrowTotal + values[i]);
        }
        catch (OverflowException)
        {
            BigInteger wideTotal = narrowTotal;
            for (; i < values.Length; i++)
                wideTotal += values[i];
            return (wideTotal, true);
        }
    }
    return (narrowTotal, false);
}

static (BigInteger Numerator, BigInteger Denominator) Reduce(Int128 numerator, BigInteger denominator)
{
    BigInteger exactNumerator = numerator;
    var factor = BigInteger.GreatestCommonDivisor(exactNumerator, denominator);
    return (exactNumerator / factor, denominator / factor);
}

static void Require(bool condition, string check)
{
    if (!condition)
        throw new InvalidOperationException($"Exact interop failed: {check}.");
}

[StructLayout(LayoutKind.Sequential)]
internal struct SignedLimbs
{
    public ulong Low;
    public long High;

    public readonly Int128 ToInt128() => ((Int128)High << 64) | Low;
}

internal static partial class Native
{
    private const string Library = "exact_interop_fixture";

    [LibraryImport(Library, EntryPoint = "exact_fixture_layout")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int ReadLayout(out int bytes, out int lowOffset, out int highOffset);

    [LibraryImport(Library, EntryPoint = "exact_fixture_value")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int ReadValue(uint index, out SignedLimbs value);

    [LibraryImport(Library, EntryPoint = "exact_fixture_payout")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ReadPayout(out int scale, out SignedLimbs sumX, out SignedLimbs sumXX);
}
