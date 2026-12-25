using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Needle.Models;
using Needle.Services;

namespace Needle.ViewModels
{
    public sealed partial class MainViewModel
    {

        // Wrapped: the listening review
        private WrappedRangeType _wrappedRangeType = WrappedRangeType.Month;
        private int _wrappedYear = DateTime.Now.Year;
        private int _wrappedMonth = DateTime.Now.Month;
        private WrappedReport? _wrappedReport;
        public string[] MonthNames { get; } =
        {
            "January", "February", "March", "April", "May", "June",
            "July", "August", "September", "October", "November", "December"
        };
        public WrappedRangeType WrappedRangeType
        {
            get => _wrappedRangeType;
            set
            {
                if (SetProperty(ref _wrappedRangeType, value))
                {
                    OnPropertyChanged(nameof(IsWrappedMonth));
                    RefreshWrapped();
                }
            }
        }

        public bool IsWrappedMonth => WrappedRangeType == WrappedRangeType.Month;

        public int WrappedYear
        {
            get => _wrappedYear;
            set
            {
                if (SetProperty(ref _wrappedYear, value))
                    RefreshWrapped();
            }
        }

        public int WrappedMonthIndex
        {
            get => Math.Clamp(_wrappedMonth - 1, 0, 11);
            set
            {
                var m = Math.Clamp(value + 1, 1, 12);
                if (_wrappedMonth != m)
                {
                    _wrappedMonth = m;
                    OnPropertyChanged();
                    RefreshWrapped();
                }
            }
        }

        public WrappedReport? WrappedReport
        {
            get => _wrappedReport;
            private set
            {
                if (SetProperty(ref _wrappedReport, value))
                {
                    ExportWrappedPngCommand?.RaiseCanExecuteChanged();
                    OpenWrappedStoriesCommand?.RaiseCanExecuteChanged();
                }
            }
        }
        private void RefreshWrappedYears()
        {
            AvailableYears.Clear();
            foreach (var y in _wrappedService.GetAvailableYears())
                AvailableYears.Add(y);
            if (AvailableYears.Count == 0)
                return;
            if (!AvailableYears.Contains(_wrappedYear))
                WrappedYear = AvailableYears[0];
            else
                // The combo may have failed its selection while the list was still empty; re-push the value.
                OnPropertyChanged(nameof(WrappedYear));
        }

        public void RefreshWrapped()
        {
            WrappedReport = _wrappedService.BuildReport(_wrappedRangeType, _wrappedYear, _wrappedMonth, path =>
            {
                var t = _allTracks.FirstOrDefault(x => x.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase));
                return t == null ? (null!, null!, null!) : (t.Title, t.Artist, t.Album);
            });

            // Pictures for the story pages
            if (WrappedReport != null)
            {
                foreach (var item in WrappedReport.TopArtists)
                    item.Image = Artists.FirstOrDefault(a => a.Artist.Equals(item.Title, StringComparison.OrdinalIgnoreCase))?.Image;
                foreach (var item in WrappedReport.TopAlbums)
                {
                    var lead = Models.ArtistNames.Lead(item.Subtitle ?? string.Empty);
                    item.Image = Albums.FirstOrDefault(a => a.Album.Equals(item.Title, StringComparison.OrdinalIgnoreCase)
                                                        && a.Artist.Equals(lead, StringComparison.OrdinalIgnoreCase))?.CoverImage
                        ?? Albums.FirstOrDefault(a => a.Album.Equals(item.Title, StringComparison.OrdinalIgnoreCase))?.CoverImage;
                }
                foreach (var item in WrappedReport.TopTracks)
                {
                    var path = _allTracks.FirstOrDefault(t => t.Title.Equals(item.Title, StringComparison.OrdinalIgnoreCase) && t.Artist.Equals(item.Subtitle, StringComparison.OrdinalIgnoreCase))?.FilePath;
                    item.Image = Albums.FirstOrDefault(a => a.Tracks.Any(t => t.FilePath == path))?.CoverImage;
                }
            }
        }

        private void OpenWrappedStories()
        {
            if (WrappedReport == null || !WrappedReport.HasData)
            {
                StatusMessage = "Listen to a few tracks before opening Wrapped stories.";
                return;
            }
            var mainWindow = Application.Current?.MainWindow;
            var story = new Views.WrappedStoryWindow(WrappedReport, mainWindow);
            story.ShowDialog();
        }

        private void ExportWrappedPng()
        {
            if (WrappedReport == null || !WrappedReport.HasData)
            {
                StatusMessage = "Listen to a few tracks before exporting Wrapped.";
                return;
            }

            var safeLabel = WrappedReport.PeriodLabel.Replace(" ", "-").ToLowerInvariant();
            var dialog = new SaveFileDialog
            {
                Title = "Export Wrapped summary card",
                Filter = "PNG Image (*.png)|*.png",
                FileName = $"needle-wrapped-{safeLabel}.png"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    WrappedExportService.ExportToPng(WrappedReport, dialog.FileName);
                    StatusMessage = $"Exported Wrapped card to {Path.GetFileName(dialog.FileName)}";
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Export failed: {ex.Message}";
                }
            }
        }

    }
}
