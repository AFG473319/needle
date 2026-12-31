using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PopupPlacement = System.Windows.Controls.Primitives.CustomPopupPlacement;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using PopupPrimaryAxis = System.Windows.Controls.Primitives.PopupPrimaryAxis;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The bar under every page: what is playing, transport, seek, queue, sleep timer and volume.</summary>
    public partial class PlayerBarView : UserControl
    {
        private MainViewModel? _vm;
        private MainViewModel? Vm => _vm;

        public PlayerBarView()
        {
            Needle.App.Trace("PlayerBarView start");
            InitializeComponent();
            Needle.App.Trace("PlayerBarView end");
            QueuePopup.CustomPopupPlacementCallback = PlaceQueuePopup;
            AppMenus.WireQueueRemoveOnClick(QueueList, () => Vm);
            DataContextChanged += OnDataContextChanged;
        }

        private void SongInfo_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            if (Vm?.CurrentTrack == null) return;
            var menu = AppMenus.CurrentTrackMenu(Vm);
            menu.PlacementTarget = SongInfoGroup;
            menu.IsOpen = true;
        }

        private void OnDataContextChanged(object sender, System.Windows.DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null)
                _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = e.NewValue as MainViewModel;
            if (_vm != null)
                _vm.PropertyChanged += OnVmPropertyChanged;
        }

        private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(MainViewModel.CurrentQueueIndex) || _vm == null)
                return;
            AppMenus.ScrollQueueToIndex(QueueList, _vm.CurrentQueueIndex);
        }

        #region Seek

        private void SeekSlider_DragStarted(object sender, RoutedEventArgs e)
            => Vm?.BeginUserSeek();

        private void SeekSlider_DragCompleted(object sender, RoutedEventArgs e)
            => Vm?.EndUserSeek(SeekSlider.Value);

        #endregion

        #region Popups above the bar

        // The press registers before an open popup's outside-click close, so the state captured
        // here is the one the following Click must invert (otherwise the click reopens it).
        private bool _queueOpenAtPress;
        private bool _sleepOpenAtPress;
        private bool _queueMousePressed;
        private bool _sleepMousePressed;

        private void QueueButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Vm is MainViewModel vm)
            {
                _queueOpenAtPress = vm.IsQueueOpen;
                _queueMousePressed = true;
            }
        }

        private void QueueButton_Click(object sender, RoutedEventArgs e)
        {
            if (Vm is not MainViewModel vm)
                return;
            // Keyboard activation raises Click without a preceding mouse press; use the live
            // state then so Enter/Space can toggle the popup closed too.
            var wasOpen = _queueMousePressed ? _queueOpenAtPress : vm.IsQueueOpen;
            _queueMousePressed = false;
            vm.IsQueueOpen = !wasOpen;
        }

        private void SleepButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _sleepOpenAtPress = SleepMenu.IsOpen;
            _sleepMousePressed = true;
        }

        private void SleepButton_Click(object sender, RoutedEventArgs e)
        {
            var wasOpen = _sleepMousePressed ? _sleepOpenAtPress : SleepMenu.IsOpen;
            _sleepMousePressed = false;
            if (wasOpen)
            {
                SleepMenu.IsOpen = false;
                return;
            }
            SleepMenu.PlacementTarget = this;
            SleepMenu.Placement = PlacementMode.Custom;
            SleepMenu.CustomPopupPlacementCallback = PlaceSleepMenu;
            SleepMenu.IsOpen = true;
        }

        private PopupPlacement[] PlaceSleepMenu(Size popupSize, Size targetSize, Point offset)
        {
            var right = SleepButton.TransformToVisual(this).Transform(new Point(SleepButton.ActualWidth, 0)).X;
            return new[] { new PopupPlacement(new Point(right - popupSize.Width, -popupSize.Height - 8), PopupPrimaryAxis.Vertical) };
        }

        private PopupPlacement[] PlaceQueuePopup(Size popupSize, Size targetSize, Point offset)
            => new[] { new PopupPlacement(new Point(targetSize.Width - popupSize.Width - 12, -popupSize.Height - 8), PopupPrimaryAxis.Vertical) };

        #endregion

        #region Queue

        private void QueueList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var container = AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (container?.DataContext is not Track)
                return;

            e.Handled = true;
            // Resolve the row actually clicked, not the track's first position: the same Track
            // instance can appear at more than one spot in the queue (see AppMenus.QueueMenu).
            var index = QueueList.ItemContainerGenerator.IndexFromContainer(container);
            if (index >= 0)
                Vm?.PlayQueueTrackAt(index);
        }

        private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (Vm is MainViewModel vm && AppMenus.TryRemoveQueueRow(e.OriginalSource as DependencyObject, QueueList, vm))
                e.Handled = true;
        }

        private void QueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            e.Handled = true;
            var container = AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (container?.DataContext is not Track track)
                return;

            if (!QueueList.SelectedItems.Contains(track))
                QueueList.SelectedItem = track;

            var tracks = QueueList.SelectedItems.Cast<Track>().ToList();

            if (Vm is not MainViewModel vm)
                return;
            var clickedIndex = QueueList.ItemContainerGenerator.IndexFromContainer(container);
            var menu = AppMenus.QueueMenu(vm, tracks, track, QueueList, clickedIndex);
            menu.PlacementTarget = QueueList;
            menu.IsOpen = true;
        }

        #endregion
    }
}
