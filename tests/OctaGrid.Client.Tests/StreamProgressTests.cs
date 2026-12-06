using OctaGrid.Client.Services;

namespace OctaGrid.Client.Tests;

public class StreamProgressTests
{
    [Fact]
    public async Task Copying_a_stream_of_known_length_reports_the_share_copied_up_to_one()
    {
        var content = new byte[200_000];
        var reports = new List<double?>();

        using var target = new MemoryStream();
        await new MemoryStream(content).CopyToAsync(target, new ListProgress(reports), CancellationToken.None);

        Assert.Equal(content.Length, target.Length);
        Assert.Equal(0, reports[0]);
        Assert.Equal(1, reports[^1]);
        Assert.Equal(reports.OrderBy(r => r), reports);
    }

    [Fact]
    public async Task Copying_a_stream_of_unknown_length_reports_no_share()
    {
        var reports = new List<double?>();

        using var target = new MemoryStream();
        await new UnseekableStream(new byte[1000]).CopyToAsync(target, new ListProgress(reports), CancellationToken.None);

        Assert.Equal(1000, target.Length);
        Assert.All(reports, r => Assert.Null(r));
    }

    [Fact]
    public async Task Reading_a_stream_reports_the_share_read_and_leaves_the_inner_stream_open_when_asked()
    {
        var reports = new List<double?>();
        var inner = new MemoryStream(new byte[1000]);

        await using (var stream = new ProgressReadStream(inner, reports.Add, leaveOpen: true))
        {
            var buffer = new byte[400];
            await stream.ReadExactlyAsync(buffer, TestContext.Current.CancellationToken);
            Assert.Equal(0.4, reports[^1]);
            await stream.ReadAtLeastAsync(new byte[600], 600, cancellationToken: TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, reports[^1]);
        Assert.True(inner.CanRead);
    }

    private sealed class ListProgress : IProgress<double?>
    {
        private readonly List<double?> _reports;

        public ListProgress(List<double?> reports)
        {
            _reports = reports;
        }

        public void Report(double? value) => _reports.Add(value);
    }

    private sealed class UnseekableStream : MemoryStream
    {
        public UnseekableStream(byte[] content) : base(content)
        {
        }

        public override bool CanSeek => false;
    }
}
