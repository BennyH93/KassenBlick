using System.Globalization;
using System.Windows;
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
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(deCulture.IetfLanguageTag)));

        base.OnStartup(e);
        ThemeManager.ApplyTheme(AppSession.Config?.ColorTheme);
        _ = UpdateService.CheckForUpdatesAsync(silentIfUpToDate: true);
    }
}
