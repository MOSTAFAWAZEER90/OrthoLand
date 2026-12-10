using OrthoFlowAI.Web.Localization;

namespace OrthoFlowAI.Tests;

/// <summary>Dates are written in the page's language whatever the server's own language is.</summary>
public class LanguageCultureTests
{
    private static readonly DateTime Day = new(2026, 11, 10, 14, 5, 0);

    [Theory]
    [InlineData("en", "10 Nov 2026")]
    [InlineData("ar", "10 نوفمبر 2026")]
    [InlineData(null, "10 نوفمبر 2026")] // first visit: Arabic
    [InlineData("anything", "10 نوفمبر 2026")]
    public void Months_follow_the_page(string? cookie, string expected) =>
        Assert.Equal(expected, Day.ToString("d MMM yyyy", Lang.CultureFor(cookie)));

    [Theory]
    [InlineData("en", "02:05 PM")]
    [InlineData("ar", "02:05 م")]
    public void Times_follow_the_page(string cookie, string expected) =>
        Assert.Equal(expected, Day.ToString("hh:mm tt", Lang.CultureFor(cookie)));

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void Numbers_are_the_same_in_both(string cookie) // also used inside CSS widths
    {
        Assert.Equal("12,345.50", 12345.5m.ToString("N2", Lang.CultureFor(cookie)));
        Assert.Equal("33.3", 33.3.ToString(Lang.CultureFor(cookie)));
    }
}
