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

        private MainViewModel? Vm => DataContext as MainViewModel;

        public DetailPanelView()
        {
            InitializeComponent();
            AppMenus.WireQueueRemoveOnClick(PanelQueueList, () => Vm);
            DataContextChanged += OnDataContextChanged;
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (Vm == null) return;
            var menu = AppMenus.CurrentTrackMenu(Vm);
            menu.PlacementTarget = (Button)sender;
            menu.IsOpen = true;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null)
            {
                _vm.ActiveLyricChanged -= OnActiveLyricChanged;
                _vm.PropertyChanged -= OnVmPropertyChanged;
            }

            _vm = e.NewValue as MainViewModel;
            if (_vm != null)
            {
                _vm.ActiveLyricChanged += OnActiveLyricChanged;
                _vm.PropertyChanged += OnVmPropertyChanged;
            }
        }

        private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(MainViewModel.CurrentQueueIndex) || _vm == null)
                return;
            AppMenus.ScrollQueueToIndex(PanelQueueList, _vm.CurrentQueueIndex);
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

                // The callback runs at Background priority: the view may have been unloaded or
                // replaced by then, and TransformToVisual throws without a shared ancestor.
                if (!PanelLyricsScroller.IsLoaded || !IsAncestorOf(PanelLyricsScroller, line))
                    return;

                // The preview window follows the active line on its own; it never moves
                // the panel itself, so browsing artwork or Up Next is unaffected.
                var top = line.TransformToVisual(PanelLyricsScroller).Transform(new Point(0, 0)).Y + PanelLyricsScroller.VerticalOffset;
                PanelLyricsScroller.ScrollToVerticalOffset(top - PanelLyricsScroller.ViewportHeight / 2 + line.ActualHeight / 2);
            }), DispatcherPriority.Background);
        }

        private static bool IsAncestorOf(DependencyObject ancestor, DependencyObject node)
        {
            while (System.Windows.Media.VisualTreeHelper.GetParent(node) is DependencyObject parent)
            {
                if (ReferenceEquals(parent, ancestor)) return true;
                node = parent;
            }
            return false;
        }

        // The panel lyrics are a preview window, not a second full lyrics view:
        // wheel scrolling must not let the user walk through the whole text here.
        private void PanelLyricsScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
            => e.Handled = true;

        private void PanelQueueList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var container = AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (container?.DataContext is not Track)
                return;

            e.Handled = true;
            var index = PanelQueueList.ItemContainerGenerator.IndexFromContainer(container);
            if (index >= 0)
                Vm?.PlayQueueTrackAt(index);
        }

        private void PanelQueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Vm is MainViewModel vm && AppMenus.TryRemoveQueueRow(e.OriginalSource as DependencyObject, PanelQueueList, vm))
                e.Handled = true;
        }

        private void PanelQueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            var container = AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (container?.DataContext is not Track track)
                return;

            if (!PanelQueueList.SelectedItems.Contains(track))
                PanelQueueList.SelectedItem = track;

            var tracks = PanelQueueList.SelectedItems.Cast<Track>().ToList();

            if (Vm is not MainViewModel vm)
                return;
            var clickedIndex = PanelQueueList.ItemContainerGenerator.IndexFromContainer(container);
            var menu = AppMenus.QueueMenu(vm, tracks, track, PanelQueueList, clickedIndex);
            menu.PlacementTarget = PanelQueueList;
            menu.IsOpen = true;
        }
    }
}
