using System.Windows;
using System.Windows.Input;

namespace Needle.Views
{
    public partial class PromptDialog : Window
    {
        public string? ResponseText { get; private set; }

        public PromptDialog(string title, string label, string defaultValue, string confirmText = "Save")
        {
            InitializeComponent();
            DarkTitleBar.Apply(this);
            Title = title;
            PromptLabel.Text = label;
            OkButton.Content = confirmText;
            InputBox.Text = defaultValue;
            Loaded += (_, _) =>
            {
                InputBox.Focus();
                InputBox.SelectAll();
            };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            ResponseText = InputBox.Text.Trim();
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
            }
        }
    }
}
