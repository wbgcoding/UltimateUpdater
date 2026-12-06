using UltimateUpdater.Models;
using System.Text;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.Tests;

/// <summary>The table as copied text and as a CSV file.</summary>
[Trait("Layer", "UI")]
public class UpdateListExportTests
{
    private static UpdateRowViewModel Row(string id, string name, string installed = "1.0", string available = "2.0",
        string sourceId = "winget", bool critical = false) =>
        new(new UpdateItem
        {
            Id = id,
            SourceId = sourceId,
            Category = UpdateCategory.Software,
            Name = name,
            InstalledVersion = installed,
            AvailableVersion = available,
            IsCritical = critical,
        });

    private static string[] Lines(string text) => text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Csv_quotes_commas_and_quotes()
    {
        WpfHarness.OnUiThread(() =>
        {
            var csv = UpdateListExport.ToCsv([Row("Vendor.App", "Big, \"Fancy\" App")]);

            var lines = Lines(csv);
            Assert.Equal("Name,Id,Installed,Available,Source,Category,Critical", lines[0]);
            Assert.Equal("\"Big, \"\"Fancy\"\" App\",Vendor.App,1.0,2.0,winget,Software,false", lines[1]);
        });
    }

    [Fact]
    public void Csv_neutralises_formula_cells()
    {
        WpfHarness.OnUiThread(() =>
        {
            var csv = UpdateListExport.ToCsv([
                Row("a", "=HYPERLINK(\"x\")"),
                Row("b", "+cmd"),
                Row("c", "-1"),
                Row("d", "@SUM(A1)"),
                Row("e", "Plain")]);

            var lines = Lines(csv);
            Assert.StartsWith("\"'=HYPERLINK(", lines[1]);
            Assert.StartsWith("'+cmd,", lines[2]);
            Assert.StartsWith("'-1,", lines[3]);
            Assert.StartsWith("'@SUM(A1),", lines[4]);
            Assert.StartsWith("Plain,", lines[5]);
        });
    }

    [Fact]
    public void Csv_has_a_bom_and_invariant_numbers()
    {
        WpfHarness.OnUiThread(() =>
        {
            var previous = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            try
            {
                var bytes = UpdateListExport.ToCsvBytes([Row("m", "Müller Übung", installed: "1.5", available: "1.10", critical: true)]);

                Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3).ToArray());
                var text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
                Assert.Contains("Müller Übung,m,1.5,1.10,winget,Software,true", text);
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        });
    }
}
