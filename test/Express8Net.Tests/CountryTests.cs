// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
namespace Express8Net.Tests;

/// <summary>The country of the station that sends a message.</summary>
public class CountryTests
{
    private static readonly Countries _countries = new(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cty.dat")));

    [Theory]
    [InlineData("CQ LY1H KO24", "LY1H")]
    [InlineData("CQ DX LY1H KO24", "LY1H")]
    [InlineData("CQ 123 LY1H KO24", "LY1H")]
    [InlineData("LY1H DL1ABC -12", "DL1ABC")]
    [InlineData("<...> I8OHQ +03", "I8OHQ")]
    [InlineData("OH2BH <PJ4/K1ABC> 73", "PJ4/K1ABC")]
    [InlineData("K1ABC RR73; W9XYZ <KH1/KH7Z> -08", "KH1/KH7Z")]
    [InlineData("TU; W9XYZ G1ABC R 579 MA", "G1ABC")]
    [InlineData("DE LY1H KO24", "LY1H")]
    [InlineData("CQ <...> KO24", null)]
    [InlineData("LY1H <...> RR73", null)]
    [InlineData("TNX BOB 73 GL", null)]
    [InlineData("", null)]
    public void Sender(string message, string? sender) => Assert.Equal(sender, Countries.SenderOf(message));

    [Theory]
    [InlineData("LY1H/P", "Lithuania")]
    [InlineData("KH6/LY1H", "Hawaii")]
    [InlineData("LY1H/QRP", "Lithuania")]
    [InlineData("W1MA/1MA", "United States")]
    [InlineData("UA9ABC", "Asiatic Russia")]
    [InlineData("IT9ABC", "Sicily")]
    [InlineData("KG4AA", "Guantanamo Bay")]
    [InlineData("KG4ABC", "United States")]
    [InlineData("4U1UN", "United Nations HQ")]
    [InlineData("LY1H/MM", null)]
    [InlineData("Q1ABC", null)]
    public void CountryOf(string callsign, string? country) => Assert.Equal(country, _countries.Find(callsign)?.Name);

    [Fact]
    public void PrefixesThatDifferFromTheirCountry()
    {
        var small = new Countries("Somewhere:  15:  29:  EU:   10.50:   20.25:    3.5:  *S1:\n    S1,=S1ABC(7)[8]<-1.5/-30.0>{NA}~-2.0~,S2[50];\n");
        var usual = new Country("Somewhere", "S1", "EU", 15, 29, 10.5, -20.25, -3.5, true);
        Assert.Equal(usual, small.Find("S1AB"));
        Assert.Equal(usual with { ItuZone = 50 }, small.Find("S2AB"));
        Assert.Equal(usual with { Continent = "NA", CqZone = 7, ItuZone = 8, Latitude = -1.5, Longitude = 30, UtcOffset = 2 }, small.Find("S1ABC"));
        Assert.Throws<InvalidDataException>(() => new Countries("some other text"));
    }
}
