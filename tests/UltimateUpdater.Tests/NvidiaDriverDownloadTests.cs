using System.IO;
using System.Net;
using System.Net.Http;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// The driver download has no total deadline: a slow but live line must finish, and only silence ends it.
/// </summary>
public class NvidiaDriverDownloadTests
{
    private const string DriverUrl = "https://us.download.nvidia.com/Windows/driver.exe";

    /// <summary>A body that hands out one chunk per <c>gap</c>, then either ends or goes silent for good.</summary>
    private sealed class PacedStream(int chunks, TimeSpan gap, bool goSilentAtEnd) : Stream
    {
        private int _sent;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= chunks)
            {
                if (goSilentAtEnd)
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }

            await Task.Delay(gap, cancellationToken);
            _sent++;
            buffer.Span[..1024].Fill(0x42);
            return 1024;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StreamHandler(Func<Stream> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(body()),
                RequestMessage = request,
            });
    }

    private static NvidiaDriverSource Source(Func<Stream> body, TimeSpan stall) =>
        new(new LoggingService(), new HttpClient(new StreamHandler(body)), () => [], stall);

    private static async Task<long> Download(NvidiaDriverSource source, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(Path.GetTempPath(), "uu-nvidia-dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var target = Path.Combine(folder, "driver.exe");
            await source.DownloadAsync(DriverUrl, target, new Progress<InstallProgress>(), "driver", cancellationToken);
            return new FileInfo(target).Length;
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task A_slow_but_steady_download_outlasts_the_stall_window_and_finishes()
    {
        // 30 chunks, one per 100 ms: three seconds in all, twice the 1.5 s stall window, never silent for it.
        var source = Source(() => new PacedStream(30, TimeSpan.FromMilliseconds(100), goSilentAtEnd: false), TimeSpan.FromMilliseconds(1500));

        var size = await Download(source, CancellationToken.None);

        Assert.Equal(30 * 1024, size);
    }

    [Fact]
    public async Task A_download_that_goes_silent_fails_as_a_timeout_naming_the_silence()
    {
        var source = Source(() => new PacedStream(2, TimeSpan.FromMilliseconds(10), goSilentAtEnd: true), TimeSpan.FromMilliseconds(400));

        var error = await Assert.ThrowsAsync<TimeoutException>(() => Download(source, CancellationToken.None));

        Assert.Contains("timed out", error.Message);
        Assert.Contains("no data", error.Message);
    }

    [Fact]
    public async Task A_stop_by_the_caller_stays_a_cancellation_and_not_a_timeout()
    {
        var source = Source(() => new PacedStream(1, TimeSpan.FromMilliseconds(10), goSilentAtEnd: true), TimeSpan.FromSeconds(30));
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Download(source, stop.Token));
    }
}
