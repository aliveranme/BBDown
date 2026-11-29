namespace BBDown.Tests;

public sealed class ArchiveLookupTests
{
    [Theory]
    [InlineData("12|123|7", "7", true)]
    [InlineData("12|123|7", "23", false)]
    [InlineData("12|123|7|", "12", true)]
    [InlineData("12|123|7|", "1", false)]
    [InlineData("12|123|7", "12|123", false)]
    [InlineData("", "7", false)]
    [InlineData("", "", true)]
    public async Task MatchesWholeArchiveEntry(string contents, string aid, bool expected)
    {
        using var reader = new StringReader(contents);

        Assert.Equal(expected, await Program.ContainsArchiveAidAsync(reader, aid, CancellationToken.None));
    }

    [Theory]
    [InlineData("12345", true)]
    [InlineData("1234", false)]
    [InlineData("123457", false)]
    [InlineData("17", true)]
    public async Task PreservesEntryBoundariesAcrossReadBuffers(string aid, bool expected)
    {
        string padding = new('9', Program.ArchiveReadBufferSize - 3);
        using var reader = new StringReader(padding + "|12345|17");

        Assert.Equal(expected, await Program.ContainsArchiveAidAsync(reader, aid, CancellationToken.None));
    }

    [Fact]
    public async Task StopsReadingAfterMatch()
    {
        using var reader = new OneReadArchive();

        Assert.True(await Program.ContainsArchiveAidAsync(reader, "12", CancellationToken.None));
        Assert.Equal(1, reader.Reads);
    }

    private sealed class OneReadArchive : StringReader
    {
        public int Reads { get; private set; }

        public OneReadArchive() : base("5|12|123") { }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            Reads++;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
