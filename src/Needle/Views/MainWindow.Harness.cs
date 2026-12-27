using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>Starts the off-screen JSON-lines test driver when Needle is launched with --harness.</summary>
    public partial class MainWindow
    {
        internal void StartHarness() => new HarnessDriver(this, _vm).Start();
    }
}
