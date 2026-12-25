using Blackjack.Application;

namespace Blackjack.Desktop.Views;

/// <summary>95% sampling margins. These describe the simulation, not the range of future outcomes.</summary>
internal readonly record struct ResultsMargins(double? Hourly, double? Edge, double? Score)
{
    const double Normal95 = 1.959963984540054;

    public static ResultsMargins From(PriceResult price)
    {
        static double? Margin(double? error) =>
            error is { } value && double.IsFinite(value * Normal95) ? value * Normal95 : null;
        var hourly = Margin(price.HourlyStandardError);
        // The score squares the win rate, so a symmetric margin misleads when the rate could be zero.
        var score = hourly is { } margin && Math.Abs(price.Hourly) > margin ? Margin(price.ComparativeScoreStandardError) : null;
        return new(hourly, Margin(price.EdgeStandardError), score);
    }

    public static string Money(double margin) => margin is > 0 and < .005 ? $"± <{.01:C2}" : $"± {margin:C2}";
    public static string Percent(double margin) => margin is > 0 and < .00005 ? $"± <{.0001:P2}" : $"± {margin:P2}";
    public static string Number(double margin) => margin is > 0 and < .005 ? $"± <{.01:N2}" : $"± {margin:N2}";
}
