using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PopupPlacement = System.Windows.Controls.Primitives.CustomPopupPlacement;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using PopupPrimaryAxis = System.Windows.Controls.Primitives.PopupPrimaryAxis;
using Needle.ViewModels;

namespace Needle.Views
{
    /// <summary>The bar under every page: what is playing, transport, seek, sleep timer, volume and panel toggles.</summary>
    public partial class PlayerBarView : UserControl
    {
        private MainViewModel? _vm;
        private MainViewModel? Vm => _vm;

        public PlayerBarView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
            => _vm = e.NewValue as MainViewModel;

        #region Seek

        private void SeekSlider_DragStarted(object sender, RoutedEventArgs e)
            => Vm?.BeginUserSeek();

        private void SeekSlider_DragCompleted(object sender, RoutedEventArgs e)
            => Vm?.EndUserSeek(SeekSlider.Value);

        #endregion

        #region Sleep timer

        private bool _sleepOpenAtPress;
        private bool _sleepMousePressed;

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

        #endregion
    }
}
