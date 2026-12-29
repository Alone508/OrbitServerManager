using Orbit.Desktop;
using Orbit.Contracts;
using Xunit;

namespace Orbit.Tests;

public class ConsoleTests
{
    [Fact]
    public void FilterRetainsSourceAndSearchAcrossBatches()
    {
        var buffer = new ConsoleBuffer();
        buffer.Append([new(5, "stdout", "[Server thread/WARN] Foo"), new(6, "MCDR", "[MCDR] ready"),
            new(7, "stderr", "Failed")], true);
        Assert.Equal(4, buffer.Visible.Count);
        buffer.Filter = 1;
        Assert.Equal(2, buffer.Visible.Count);
        buffer.Query = "foo";
        Assert.Equal("stdout", Assert.Single(buffer.Visible).Source);
        buffer.Query = "";
        buffer.Filter = 2;
        Assert.Equal("[MCDR] ready", Assert.Single(buffer.Visible).Display);
        buffer.Filter = 3;
        Assert.Contains("过期", Assert.Single(buffer.Visible).Text);
        buffer.Clear();
        buffer.Filter = 0;
        Assert.Empty(buffer.Visible);
    }

    [Theory]
    [InlineData(16, 1000)]
    [InlineData(4096, 128)]
    public void RollingWindowEvictsFilteredRows(int length, int expected)
    {
        var buffer = new ConsoleBuffer { Filter = 2 };
        for (int batch = 0; batch < 250; batch++)
            buffer.Append(Enumerable.Range(batch * 40, 40).Select(i =>
                new LogEntry(i, i % 2 == 0 ? "MCDR" : "stdout", i.ToString().PadRight(length))).ToArray(), false);
        Assert.Equal(expected / 2, buffer.Visible.Count);
        buffer.Filter = 0;
        Assert.Equal(expected, buffer.Visible.Count);
        Assert.Equal((10000 - expected).ToString(), buffer.Visible[0].Text.Trim());
        Assert.Equal("9999", buffer.Visible[^1].Text.Trim());
    }
}
