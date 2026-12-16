using System.Globalization;
using Monica.App.Controls;

namespace Monica.Tests;

public sealed class LocalTimeConverterTests
{
    [Fact]
    public void Formats_using_the_selected_ui_culture_not_the_binding_culture()
    {
        var previousUiCulture = CultureInfo.CurrentUICulture;
        var uiCulture = CultureInfo.GetCultureInfo("fr-FR");
        var bindingCulture = CultureInfo.GetCultureInfo("en-US");
        var timestamp = new DateTime(2026, 12, 16, 17, 42, 0, DateTimeKind.Local);

        try
        {
            CultureInfo.CurrentUICulture = uiCulture;

            var result = LocalTimeConverter.General.Convert(timestamp, typeof(string), null, bindingCulture);

            Assert.Equal(timestamp.ToString("g", uiCulture), result);
            Assert.NotEqual(timestamp.ToString("g", bindingCulture), result);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
