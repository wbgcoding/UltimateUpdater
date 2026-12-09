using System.IO;
using System.Text;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The startup measurement reader: the hand-written sample follows the shape documented on the parser (not yet checked
/// against a real file on the lab VM) and every hostile input is refused without throwing.
/// </summary>
public class StartupInfoParserTests
{
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string OtherSid = "S-1-5-21-1111111111-2222222222-3333333333-1002";

    private const string Sample = """
        <?xml version="1.0" encoding="utf-8"?>
        <StartupInfo>
          <Process ImageName="C:\Program Files\Chat\Chat.exe" CpuTime="1200" DiskUsage="4194304" />
          <Process ImageName="C:\Program Files\Chat\Chat.exe" CpuTime="300" DiskUsage="0" />
          <Process ImageName="C:\Tools\sync.exe" CpuTime="40" DiskUsage="1024" />
          <Process ImageName="\\server\share\x.exe" CpuTime="9" DiskUsage="9" />
          <Process ImageName="relative.exe" CpuTime="9" DiskUsage="9" />
          <Process CpuTime="9" DiskUsage="9" />
        </StartupInfo>
        """;

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void The_sample_yields_the_local_programs_only_with_lower_cased_paths()
    {
        var found = StartupInfoParser.Parse(Bytes(Sample))!;

        Assert.Equal(3, found.Count);
        Assert.Contains(new StartupInfoParser.Measured(@"c:\tools\sync.exe", 40, 1024), found);
        Assert.DoesNotContain(found, m => m.Path.StartsWith(@"\\", StringComparison.Ordinal) || m.Path == "relative.exe");
    }

    [Fact]
    public void Child_elements_are_read_like_attributes()
    {
        var xml = """
            <Root><Process><Image>C:\A\a.exe</Image><CpuTime>500</CpuTime><DiskUsage>2048</DiskUsage><Extra><x/></Extra></Process>
            <Process><ImageName>C:\B\b.exe</ImageName></Process></Root>
            """;

        var found = StartupInfoParser.Parse(Bytes(xml))!;

        Assert.Equal([new(@"c:\a\a.exe", 500, 2048), new(@"c:\b\b.exe", 0, 0)], found);
    }

    [Theory]
    [InlineData("""<Root><Process><Image>C:\A\a.exe</Image><CpuTime>1</CpuTime><CpuTime>2</CpuTime><DiskUsage>5</DiskUsage></Process></Root>""", 1, 5)]
    [InlineData("""<Root><Process ImageName="C:\A\a.exe" CpuTime="7"><ImageName>C:\B\b.exe</ImageName><Cpu>9</Cpu><DiskUsage>3</DiskUsage></Process></Root>""", 7, 3)]
    [InlineData("""<Root><Process><Path>C:\A\a.exe</Path><Image>C:\B\b.exe</Image><Path>C:\C\c.exe</Path><DiskUsage>1</DiskUsage><DiskUsage>2</DiskUsage></Process></Root>""", 0, 1)]
    public void A_repeated_field_or_an_attribute_plus_a_child_of_one_name_ends_and_keeps_the_first_value(string xml, long cpu, long disk)
    {
        // A regression here spins forever, so the read runs on its own task with a deadline.
        var read = Task.Run(() => StartupInfoParser.Parse(Bytes(xml)));
        Assert.True(read.Wait(TimeSpan.FromSeconds(10)), "the parser did not finish");

        var found = Assert.Single(read.Result!);
        Assert.Equal(cpu, found.CpuMs);
        Assert.Equal(disk, found.DiskBytes);
        Assert.StartsWith(@"c:\a\a.exe", found.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_shape_is_an_empty_result_not_an_error()
    {
        Assert.Empty(StartupInfoParser.Parse(Bytes("<Root><Thing Name=\"x\"/></Root>"))!);
    }

    [Fact]
    public void A_document_with_a_dtd_is_refused_whole()
    {
        var xml = """
            <?xml version="1.0"?>
            <!DOCTYPE Root [<!ENTITY boom "bang">]>
            <Root><Process ImageName="C:\A\a.exe" CpuTime="1" DiskUsage="1"/></Root>
            """;

        Assert.Null(StartupInfoParser.Parse(Bytes(xml)));
    }

    [Fact]
    public void A_file_over_two_megabytes_is_refused_and_so_is_text_that_is_not_xml()
    {
        var padding = new string(' ', 3 * 1024 * 1024);

        Assert.Null(StartupInfoParser.Parse(Bytes("<Root>" + padding + "</Root>")));
        Assert.Null(StartupInfoParser.Parse(Bytes("this is not xml")));
        Assert.Null(StartupInfoParser.Parse([]));
    }

    [Fact]
    public void The_average_is_per_program_over_the_files_that_measured_it()
    {
        var first = StartupInfoParser.Parse(Bytes(Sample))!;
        var second = StartupInfoParser.Parse(Bytes(
            """<Root><Process ImageName="C:\Program Files\Chat\Chat.exe" CpuTime="500" DiskUsage="1000"/></Root>"""))!;

        var average = StartupInfoParser.Average([first, second]);

        var chat = average.Single(i => i.Path == @"c:\program files\chat\chat.exe");
        Assert.Equal(1000, chat.CpuMs);          // (1200 + 300 summed in the first file, then 500) / 2
        Assert.Equal(2_097_652, chat.DiskBytes); // (4194304 + 1000) / 2
        Assert.Equal(40, average.Single(i => i.Path == @"c:\tools\sync.exe").CpuMs);
        Assert.Equal(chat.Path, average[0].Path);
    }

    [Fact]
    public void The_result_is_capped_at_two_thousand_programs()
    {
        var many = Enumerable.Range(0, 2500).Select(i => new StartupInfoParser.Measured($@"c:\p\{i}.exe", i, i)).ToList();

        Assert.Equal(StartupInfoParser.MaxItems, StartupInfoParser.Average([many]).Count);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1001_StartupInfo3.xml", "S-1-5-21-1-2-3-1001")]
    [InlineData("s-1-5-21-1-2-3-1001_startupinfo12.XML", "s-1-5-21-1-2-3-1001")]
    [InlineData("S-1-5-21-1-2-3-1001_StartupInfo.xml", null)]
    [InlineData("..\\S-1-5-21-1-2-3-1001_StartupInfo3.xml", null)]
    [InlineData("S-1-5-21-1-2-3-1001_StartupInfo3.xml.bak", null)]
    [InlineData("notes.xml", null)]
    public void The_account_of_a_file_comes_from_its_name_only(string name, string? sid)
    {
        Assert.Equal(sid, StartupInfoParser.SidOfFileName(name));
    }

    [Fact]
    public void Only_the_newest_five_files_of_one_account_are_chosen_and_another_accounts_are_ignored()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var files = Enumerable.Range(1, 8).Select(i => ($"{UserSid}_StartupInfo{i}.xml", start.AddDays(i)))
            .Append(($"{OtherSid}_StartupInfo1.xml", start.AddDays(100)))
            .ToList();

        var chosen = StartupInfoParser.NewestFilesOf(files, UserSid);

        Assert.Equal(5, chosen.Count);
        Assert.Equal($"{UserSid}_StartupInfo8.xml", chosen[0]);
        Assert.DoesNotContain(chosen, name => name.StartsWith(OtherSid, StringComparison.Ordinal));
    }

    [Fact]
    public void Reading_a_folder_uses_only_the_callers_files_and_skips_an_oversized_one()
    {
        var folder = Path.Combine(Path.GetTempPath(), "uu-startupinfo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, $"{UserSid}_StartupInfo1.xml"),
                """<Root><Process ImageName="C:\Mine\mine.exe" CpuTime="100" DiskUsage="10"/></Root>""");
            File.WriteAllText(Path.Combine(folder, $"{OtherSid}_StartupInfo1.xml"),
                """<Root><Process ImageName="C:\Theirs\theirs.exe" CpuTime="999" DiskUsage="99"/></Root>""");
            File.WriteAllText(Path.Combine(folder, $"{UserSid}_StartupInfo2.xml"),
                "<Root>" + new string(' ', 3 * 1024 * 1024) + "</Root>");

            var snapshot = StartupImpactReader.ReadFolder(folder, UserSid);

            var item = Assert.Single(snapshot.Items);
            Assert.Equal(@"c:\mine\mine.exe", item.Path);
            Assert.Equal(100, item.CpuMs);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_missing_folder_reads_as_nothing_measured()
    {
        var snapshot = StartupImpactReader.ReadFolder(Path.Combine(Path.GetTempPath(), "uu-missing-" + Guid.NewGuid().ToString("N")), UserSid);

        Assert.Empty(snapshot.Items);
        Assert.Null(snapshot.LastBootMs);
    }

    [Theory]
    [InlineData("<Event><EventData><Data Name=\"BootTime\">48215</Data></EventData></Event>", 48215)]
    [InlineData("<Event><EventData><Data Name=\"BootTime\">-5</Data></EventData></Event>", -1)]
    [InlineData("<Event><EventData><Data Name=\"BootTime\">999999999999</Data></EventData></Event>", -1)]
    [InlineData("<Event><EventData><Data Name=\"Other\">1</Data></EventData></Event>", -1)]
    [InlineData("<!DOCTYPE e [<!ENTITY x 'y'>]><Event/>", -1)]
    [InlineData("not xml", -1)]
    public void The_boot_time_is_read_from_the_event_data_and_nothing_else(string xml, long expected)
    {
        Assert.Equal(expected < 0 ? null : expected, StartupImpactReader.BootTimeOf(xml));
    }

    [Theory]
    [InlineData(1500, 0, StartupImpact.High)]
    [InlineData(0, 4 * 1024 * 1024, StartupImpact.High)]
    [InlineData(500, 0, StartupImpact.Medium)]
    [InlineData(10, 1024, StartupImpact.Low)]
    public void The_task_manager_thresholds_apply_to_the_averages(long cpu, long disk, StartupImpact expected)
    {
        Assert.Equal(expected, StartupImpactCalculator.Calculate(new StartupImpactAverage(cpu, disk)));
    }
}
