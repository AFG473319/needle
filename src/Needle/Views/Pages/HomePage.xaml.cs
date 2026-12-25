using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>The greeting and the shelves.</summary>
    public partial class HomePage : UserControl
    {
        public HomePage()
        {
            InitializeComponent();
        }

        private void Home_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            var item = AppMenus.FindDataContext<ShelfItem>(e.OriginalSource as DependencyObject);
            if (item == null)
                return;
            var vm = (MainViewModel)DataContext;
            var menu = AppMenus.ShelfItemMenu(vm, item);
            menu.PlacementTarget = e.OriginalSource as UIElement ?? this;
            menu.IsOpen = true;
        }
    }
}
