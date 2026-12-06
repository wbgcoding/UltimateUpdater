using System.IO;
using System.Text;
using UltimateUpdater.Services.BackgroundService;

namespace UltimateUpdater.Tests;

/// <summary>Both ends of the control pipe read a line the same bounded way, so a peer that never ends one cannot grow the reader.</summary>
public sealed class ServiceControlLineReaderTests
{
    private static Task<string?> Read(string text) =>
        ServiceControlProtocol.ReadLineAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)), CancellationToken.None);

    [Fact]
    public async Task A_line_within_the_limit_is_returned_without_its_terminator()
    {
        Assert.Equal("""{"ok":true}""", await Read("{\"ok\":true}\r\nrest"));
    }

    [Fact]
    public async Task A_line_past_the_limit_is_refused_even_when_it_never_ends()
    {
        Assert.Null(await Read(new string('a', ServiceControlProtocol.MaxLineBytes + 600)));
        Assert.Null(await Read(new string('a', ServiceControlProtocol.MaxLineBytes + 600) + "\n"));
    }

    [Fact]
    public async Task An_empty_line_and_a_closed_pipe_give_nothing()
    {
        Assert.Null(await Read("\n"));
        Assert.Null(await Read(string.Empty));
        Assert.Null(await Read("no terminator"));
    }

    [Fact]
    public async Task A_line_of_exactly_the_limit_is_accepted()
    {
        var line = new string('a', ServiceControlProtocol.MaxLineBytes);

        Assert.Equal(line, await Read(line + "\n"));
    }
}
