using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>the artist grid.</summary>
    public partial class ArtistsPage : UserControl
    {
        public ArtistsPage()
        {
            InitializeComponent();
        }

        // Right-clicking a tile offers the artist picture commands.
        private void Artists_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            if (e.OriginalSource is not FrameworkElement source || source.DataContext is not ArtistGroup artist)
                return;
            var vm = (MainViewModel)DataContext;
            var menu = new ContextMenu { PlacementTarget = source };
            menu.Items.Add(AppMenus.Item("Choose image…", "I.Image", () => vm.ChooseArtistImageCommand.Execute(artist)));
            if (artist.HasImage)
                menu.Items.Add(AppMenus.Item("Reset image", "I.Undo", () => vm.ResetArtistImageCommand.Execute(artist)));
            menu.IsOpen = true;
        }
    }
}
