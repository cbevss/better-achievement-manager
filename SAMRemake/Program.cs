using System;
using System.Globalization;
using System.IO;
using System.Windows;

namespace SAMRemake
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--worker")
            {
                if (long.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var appId) == false)
                {
                    return 2;
                }
                return Worker.WorkerHost.Run(appId);
            }

            // Handles the installer's install/update/uninstall hooks (those runs exit here)
            // and applies an update that was downloaded last session. Workers skip this on purpose.
            Velopack.VelopackApp.Build().Run();

            var steamPath = SAM.API.Steam.GetInstallPath();
            if (string.IsNullOrEmpty(steamPath) == false &&
                string.Equals(
                    Path.GetFullPath(steamPath).TrimEnd('\\'),
                    Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    "Move Achievement Manager out of the Steam folder, then open it again.",
                    "Achievement Manager",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return 1;
            }

            var app = new App();
            app.InitializeComponent();
            return app.Run(new MainWindow());
        }
    }
}
