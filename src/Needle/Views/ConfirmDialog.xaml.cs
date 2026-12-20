using System.Windows;
using System.Windows.Media;

namespace Needle.Views
{
    /// <summary>A short question with two answers, in the app's own styling.</summary>
    public partial class ConfirmDialog : Window
    {
        public ConfirmDialog(string heading, string message, string okLabel, bool danger = false)
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            HeadingText.Text = heading;
            MessageText.Text = message;
            OkButton.Content = okLabel;
            if (danger)
                OkButton.Background = (Brush)FindResource("DangerBrush");
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
