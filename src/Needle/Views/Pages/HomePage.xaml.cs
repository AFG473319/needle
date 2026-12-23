using System.Windows;
using System.Windows.Controls;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>the greeting and the shelves.</summary>
    public partial class HomePage : UserControl
    {
        public HomePage()
        {
            InitializeComponent();
        }

        private void Shelf_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (DataContext is not MainViewModel vm || sender is not ItemsControl)
                return;
            if (e.OriginalSource is not FrameworkElement source || source.DataContext is not ShelfItem item)
                return;

            // Open manually so the first right-click never gets swallowed (see ListPage).
            e.Handled = true;
            var menu = AppMenus.ShelfMenu(vm, item);
            menu.PlacementTarget = source;
            menu.IsOpen = true;
        }
    }
}
