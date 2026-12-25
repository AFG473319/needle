using System.Windows;
using System.Windows.Input;

namespace Needle.Views
{
    /// <summary>A quick reference for every keyboard shortcut, opened with the ? key.</summary>
    public partial class ShortcutsDialog : Window
    {
        public ShortcutsDialog()
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }
    }
}
