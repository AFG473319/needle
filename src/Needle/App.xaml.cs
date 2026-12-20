using System;
using System.Linq;
using System.Windows;

namespace Needle
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var window = new Views.MainWindow();
            MainWindow = window;

            // --minimized opens straight in the tray, for starting with Windows
            if (!e.Args.Contains("--minimized", StringComparer.OrdinalIgnoreCase))
                window.Show();
        }
    }
}
