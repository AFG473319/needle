using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>The artist grid.</summary>
    public partial class ArtistsPage : UserControl
    {
        public ArtistsPage()
        {
            InitializeComponent();
        }

        // Right-clicking a tile offers playback and the artist picture commands.
        private void Artists_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            var artist = AppMenus.FindDataContext<ArtistGroup>(e.OriginalSource as DependencyObject);
            if (artist == null)
                return;
            var vm = (MainViewModel)DataContext;
            var menu = AppMenus.ArtistMenu(vm, artist);
            menu.PlacementTarget = e.OriginalSource as UIElement ?? this;
            menu.IsOpen = true;
        }
    }
}
