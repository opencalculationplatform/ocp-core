using OCP.Core.Documents;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

public class ResultDefaultsTests
{
    [Fact]
    public void A_new_worksheet_starts_with_the_format_last_chosen()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-results-").FullName;
        try
        {
            var path = Path.Combine(folder, "results.json");
            Assert.Equal(DocumentSettings.Default, new ResultDefaultsFile(path).NewSettings());   // nothing chosen yet

            var chosen = DocumentSettings.Default.WithStyle(ResultStyle.Decimal) with { DecimalPlaces = 2, TrailingZeros = true, ShowValues = true, ZeroThreshold = 9 };
            new ResultDefaultsFile(path).Save(ResultDefaults.Of(chosen));

            var settings = new ResultDefaultsFile(path).NewSettings();
            Assert.Equal(ResultStyle.Decimal, settings.Style);
            Assert.Equal(2, settings.DecimalPlaces);
            Assert.True(settings.TrailingZeros);
            Assert.True(settings.ShowValues);
            Assert.Equal(9, settings.ZeroThreshold);
            Assert.Equal(DocumentSettings.Default.UnitPreset, settings.UnitPreset);   // units are not the format's
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_damaged_or_out_of_range_file_gives_settings_a_worksheet_allows()
    {
        var folder = Directory.CreateTempSubdirectory("engcal-results-").FullName;
        try
        {
            var path = Path.Combine(folder, "results.json");
            File.WriteAllText(path, "{ not json");
            Assert.Equal(DocumentSettings.Default, new ResultDefaultsFile(path).NewSettings());

            File.WriteAllText(path, """{ "significantDigits": 99, "decimalPlaces": -4, "decimalStyle": 0, "exponentialThreshold": 500 }""");
            var settings = new ResultDefaultsFile(path).NewSettings();
            Assert.Equal(15, settings.SignificantDigits);
            Assert.Equal(0, settings.DecimalPlaces);
            Assert.Equal(ResultStyle.Decimal, settings.Style);
            Assert.Equal(DocumentSettings.MaxExponentialThreshold, settings.ExponentialThreshold);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
