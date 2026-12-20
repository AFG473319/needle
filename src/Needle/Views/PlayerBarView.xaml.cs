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
        private MainViewModel Vm => (MainViewModel)DataContext;

        public PlayerBarView()
        {
            InitializeComponent();
            QueuePopup.CustomPopupPlacementCallback = PlaceQueuePopup;
        }

        #region Seek

        private void SeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            => Vm.BeginUserSeek();

        private void SeekSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => Vm.EndUserSeek(SeekSlider.Value);

        #endregion

        #region Popups above the bar

        private void SleepButton_Click(object sender, RoutedEventArgs e)
        {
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
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is Track track)
            {
                e.Handled = true;
                Vm.PlayQueueTrackCommand.Execute(track);
            }
        }

        private void QueueList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (AppMenus.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is not Track track)
                return;

            var tracks = QueueList.SelectedItems.Cast<Track>().ToList();
            if (tracks.Count == 0)
                tracks.Add(track);

            QueueList.ContextMenu = AppMenus.QueueMenu(Vm, tracks, track);
        }

        #endregion
    }
}
