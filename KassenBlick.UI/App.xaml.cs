using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace KassenBlick.UI;


public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        var deCulture = new CultureInfo("de-DE");
        CultureInfo.DefaultThreadCurrentCulture = deCulture;
        CultureInfo.DefaultThreadCurrentUICulture = deCulture;

        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(
                XmlLanguage.GetLanguage(deCulture.IetfLanguageTag)));

        base.OnStartup(e);

        // Globaler Klick-Handler für alle TextBoxen mit ClearableTextBoxStyle in der gesamten Anwendung
        EventManager.RegisterClassHandler(
            typeof(TextBox),
            System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
            new RoutedEventHandler((sender, e) =>
            {
                if (sender is TextBox tb && e.OriginalSource is Button { Name: "PART_ClearBtn" })
                {
                    tb.Clear();
                    tb.Focus();
                    e.Handled = true;
                }
            }));

        // Gespeichertes Theme laden, andernfalls Modern Blue verwenden
        var themeId = AppSession.Config?.ColorTheme
                      ?? ThemeManager.DefaultThemeId;

        ThemeManager.ApplyTheme(themeId);

        _ = UpdateService.CheckForUpdatesAsync(silentIfUpToDate: true);
    }
}
