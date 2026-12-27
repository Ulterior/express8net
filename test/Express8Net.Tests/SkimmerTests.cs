// Part of express8net. License: GPL-3.0-only, see LICENSE; credits and additional terms: see NOTICE.
using KiwiSdrSkimmer;

namespace Express8Net.Tests;

/// <summary>What kiwi-sdr-skimmer does without a receiver.</summary>
public class SkimmerTests
{
    [Theory]
    [InlineData("sa4bna.hopto.org:8073", "sa4bna.hopto.org", 8073, false)]
    [InlineData("sa4bna.hopto.org", "sa4bna.hopto.org", 8073, false)]
    [InlineData("http://sa4bna.hopto.org", "sa4bna.hopto.org", 80, false)]
    [InlineData(" http://10.0.0.1:8074/?f=14074usb ", "10.0.0.1", 8074, false)]
    [InlineData("https://dm0ess.de", "dm0ess.de", 443, true)]
    [InlineData("wss://dm0ess.de:8073/x", "dm0ess.de", 8073, true)]
    public void Address(string text, string host, int port, bool secure)
    {
        Receiver? receiver = Receiver.Parse(text);
        Assert.Equal((host, port, secure), (receiver?.Host, receiver?.Port, receiver?.Secure));
    }

    [Theory]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("host:0")]
    [InlineData("host:70000")]
    [InlineData("host:80x")]
    [InlineData("http://")]
    public void NoAddress(string text) => Assert.Null(Receiver.Parse(text));

    [Fact]
    public void TheListHasOnlyAddresses()
    {
        string[] lines = [.. File.ReadLines(Path.Combine(AppContext.BaseDirectory, "kiwi_receivers.txt")).Where(line => !line.StartsWith('#'))];
        Assert.True(lines.Length > 800);
        Assert.All(lines, line => Assert.NotNull(Receiver.Parse(line)));
        Assert.Equal(lines.Length, lines.Select(line => Receiver.Parse(line)!.Label).Distinct().Count());
    }

    [Fact]
    public void Delay()
    {
        var finder = new DelayFinder();
        Assert.Null(finder.Add("a", 0, [0.9, 1.0]));                            // too few
        Assert.Equal(1.0, finder.Add("a", 0, [1.1, 1.0, 3])!.Value, 0.001);     // the median: one station is wrong
        Assert.Null(finder.Add("a", 1, [0.02, -0.03, 0]));                      // corrected
        Assert.Null(finder.Add("b", 0, []));                                    // another receiver, without messages
        Assert.Equal(2.5, finder.Add("b", 0, []));                              // so it may be very late
        Assert.Null(finder.Add("b", 2.5, []));
        Assert.Equal(0, finder.Add("b", 2.5, []));                              // it was not
    }
}
