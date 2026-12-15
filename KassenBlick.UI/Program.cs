using System;
using Velopack;

namespace KassenBlick.UI;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack-Lifecycle-Hooks (Installation, Desktop-Verknüpfung, Update-Neustart, Deinstallation)
        VelopackApp.Build().Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}