using System.Windows;
using System.Windows.Controls;
using Needle.Models;
using Needle.ViewModels;

namespace Needle.Views.Pages
{
    /// <summary>Wrapped: the listening review for a month or a year.</summary>
    public partial class WrappedPage : UserControl
    {
        private MainViewModel Vm => (MainViewModel)DataContext;

        public WrappedPage()
        {
            InitializeComponent();
        }

        private void WrappedMonthly_Click(object sender, RoutedEventArgs e) => Vm.WrappedRangeType = WrappedRangeType.Month;

        private void WrappedYearly_Click(object sender, RoutedEventArgs e) => Vm.WrappedRangeType = WrappedRangeType.Year;
    }
}
