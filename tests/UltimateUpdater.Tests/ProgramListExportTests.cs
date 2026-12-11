using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The programs list as clipboard text and as a CSV file: what it carries and how a spreadsheet reads it.</summary>
public class ProgramListExportTests
{
    private static ProgramListItem Item(
        string name, string publisher = "Acme", string version = "1.0", long? size = null, string wingetId = "") =>
        new(name, publisher, version, size, null, null, UninstallEntryKind.Program, wingetId);

    [Fact]
    public void Text_has_one_line_per_program_with_version_and_publisher()
    {
        var text = ProgramListExport.BuildText(
        [
            Item("Alpha", "Acme", "1.2"),
            Item("Beta", "", "2.0"),
            Item("Gamma", "Acme", ""),
            Item("Delta", "", ""),
        ]);

        Assert.Equal(
            string.Join(Environment.NewLine, "Alpha (1.2), Acme", "Beta (2.0)", "Gamma, Acme", "Delta"),
            text);
    }

    [Fact]
    public void Csv_quotes_commas_and_doubles_quotes()
    {
        var csv = ProgramListExport.BuildCsv([Item("Tool, \"Pro\"", "A;B", "1.0", 2048)], ",");
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("Name,Publisher,Version,Size (bytes),Installed,Last used,Kind,Winget id", lines[0]);
        Assert.Equal("\"Tool, \"\"Pro\"\"\",\"A;B\",1.0,2048,,,Program,", lines[1]);
    }

    [Fact]
    public void Csv_separates_with_the_list_separator_of_the_current_culture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var lines = ProgramListExport.BuildCsv([Item("Tool", "Acme", "1.0", 2048)]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

            Assert.Equal("Name;Publisher;Version;Size (bytes);Installed;Last used;Kind;Winget id", lines[0]);
            Assert.Equal("Tool;Acme;1.0;2048;;;Program;", lines[1]);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Csv_neutralises_a_leading_equals_sign()
    {
        var csv = ProgramListExport.BuildCsv([Item("=HYPERLINK(\"http://x\")", "+cmd", "-1", null), Item("@SUM(A1)")], ",");

        Assert.DoesNotContain("\r\n=", csv);
        Assert.Contains("'=HYPERLINK", csv);
        Assert.Contains("'+cmd", csv);
        Assert.Contains("'-1", csv);
        Assert.Contains("'@SUM(A1)", csv);
        Assert.Equal("'=a", CsvWriter.Row(["=a"]));
    }

    [Theory]
    [InlineData("a;=1+1", "\"a;'=1+1\"")]
    [InlineData("a,=1+1", "\"a,'=1+1\"")]
    [InlineData("a; =HYPERLINK(\"x\")", "\"a; '=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("a;\"-2\"", "\"a;\"\"'-2\"\"\"")]
    public void Csv_neutralises_a_formula_after_a_separator_in_any_column(string value, string expected)
    {
        Assert.Equal("x," + expected, CsvWriter.Row(["x", value], ","));
    }

    [Theory]
    [InlineData("Tool - Pro")]
    [InlineData("A+B Suite")]
    [InlineData("mail@host")]
    [InlineData("a=b")]
    public void Csv_leaves_a_normal_name_with_inner_operators_unchanged(string value)
    {
        Assert.Equal("x," + value, CsvWriter.Row(["x", value], ","));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "'=HYPERLINK(\"x\")")]
    [InlineData("+cmd", "'+cmd")]
    [InlineData("-1", "'-1")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("Tool - Pro", "Tool - Pro")]
    public void Text_neutralises_a_line_that_starts_like_a_formula(string name, string expectedLine)
    {
        Assert.Equal(expectedLine, ProgramListExport.BuildText([Item(name, "", "")]));
    }

    [Theory]
    [InlineData("Tool\t=1+1", "", "", "Tool =1+1")]
    [InlineData("Tool\n=1+1", "", "", "Tool =1+1")]
    [InlineData("Tool\r\n@SUM(A1)", "", "", "Tool  @SUM(A1)")]
    [InlineData("Tool", "1.0\t=cmd", "", "Tool (1.0 =cmd)")]
    [InlineData("Tool", "", "Acme\n+cmd", "Tool, Acme +cmd")]
    [InlineData("\t=1+1", "", "", "'=1+1")]
    public void Text_replaces_control_characters_so_no_pasted_cell_or_line_starts_like_a_formula(
        string name, string version, string publisher, string expectedLine)
    {
        var text = ProgramListExport.BuildText([Item(name, publisher, version)]);

        Assert.Equal(expectedLine, text);
        Assert.DoesNotContain(text, char.IsControl);
    }

    [Fact]
    public void Csv_never_contains_the_folder_or_the_command()
    {
        var entry = new InstalledProgramEntry
        {
            Key = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Secretive",
            Name = "Secretive",
            Publisher = "Acme",
            Version = "3.1",
            InstallLocation = @"C:\Program Files\SecretFolder",
            UninstallString = @"C:\Program Files\SecretFolder\remove-me.exe /S",
            QuietUninstallString = @"C:\Program Files\SecretFolder\remove-me.exe /VERYSILENT",
        };

        var item = ProgramListItem.From(entry, null);
        var csv = ProgramListExport.BuildCsv([item], ",");
        var text = ProgramListExport.BuildText([item]);

        foreach (var output in new[] { csv, text })
        {
            Assert.Contains("Secretive", output);
            Assert.DoesNotContain("SecretFolder", output);
            Assert.DoesNotContain("remove-me", output);
            Assert.DoesNotContain("VERYSILENT", output);
            Assert.DoesNotContain("HKLM", output);
        }
    }

    [Fact]
    public void The_default_file_name_carries_the_date()
    {
        Assert.Equal("programs-2026-12-06.csv", ProgramListExport.DefaultFileName(new DateOnly(2026, 12, 6)));
    }
}
