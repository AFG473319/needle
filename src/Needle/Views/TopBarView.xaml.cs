using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The bar above the pages: back, library search and the sort order.</summary>
    public partial class TopBarView : UserControl
    {
        public TopBarView()
        {
            Needle.App.Trace("TopBarView start");
            InitializeComponent();
            Needle.App.Trace("TopBarView end");
        }

        /// <summary>Puts the caret in the search box; false when the box is not on screen.</summary>
        public bool FocusSearch()
        {
            if (!SearchBox.IsVisible)
                return false;

            SearchBox.Focus();
            SearchBox.SelectAll();
            return true;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var empty = SearchBox.Text.Length == 0;
            SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            SearchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SearchBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
            => SearchPill.BorderBrush = (Brush)FindResource(SearchBox.IsKeyboardFocused ? "TextTertiary" : "BorderHairline");

        private void Shortcuts_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is MainWindow main)
                main.OpenShortcuts();
        }
    }
}
