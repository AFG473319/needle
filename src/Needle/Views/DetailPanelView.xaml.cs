using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The right-hand panel (like Spotify's): current track, its lyrics and what is up next.</summary>
    public partial class DetailPanelView : UserControl
    {
        private MainViewModel? _vm;

        private MainViewModel Vm => (MainViewModel)DataContext;

        public DetailPanelView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null)
                _vm.ActiveLyricChanged -= OnActiveLyricChanged;

            _vm = e.NewValue as MainViewModel;
            if (_vm != null)
                _vm.ActiveLyricChanged += OnActiveLyricChanged;
        }

        private void OnActiveLyricChanged(object? sender, int index)
        {
            if (index < 0 || index >= PanelLyricsList.Items.Count)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                PanelLyricsList.UpdateLayout();
                if (PanelLyricsList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement line)
                    return;

                // The preview window follows the active line on its own; it never moves
                // the panel itself, so browsing artwork or Up Next is unaffected.
                var top = line.TransformToVisual(PanelLyricsScroller).Transform(new Point(0, 0)).Y + PanelLyricsScroller.VerticalOffset;
                PanelLyricsScroller.ScrollToVerticalOffset(top - PanelLyricsScroller.ViewportHeight / 2 + line.ActualHeight / 2);
            }), DispatcherPriority.Background);
        }

        // The panel lyrics are a preview window, not a second full lyrics view:
        // wheel scrolling must not let the user walk through the whole text here.
        private void PanelLyricsScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
            => e.Handled = true;

        private void PanelQueueList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is Track track)
            {
                e.Handled = true;
                Vm.PlayQueueTrackCommand.Execute(track);
            }
        }

        private void PanelQueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return;

            var tracks = PanelQueueList.SelectedItems.Cast<Track>().ToList();
            if (tracks.Count == 0)
                tracks.Add(track);

            var menu = AppMenus.QueueMenu(Vm, tracks, track);
            menu.PlacementTarget = PanelQueueList;
            menu.IsOpen = true;
        }
    }
}
