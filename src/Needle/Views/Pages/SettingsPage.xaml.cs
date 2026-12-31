using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Needle.Views.Pages
{
    /// <summary>Library, sound, online, appearance, window, keyboard and about settings.</summary>
    public partial class SettingsPage : UserControl
    {
        public sealed record Shortcut(string Keys, string Action);

        public SettingsPage()
        {
            InitializeComponent();
            ShortcutList.ItemsSource = new[]
            {
                new Shortcut("Space", "Play or pause"),
                new Shortcut("\u2190  \u2192", "Seek 5 seconds"),
                new Shortcut("Ctrl \u2190  \u2192", "Previous or next track"),
                new Shortcut("\u2191  \u2193", "Volume up or down"),
                new Shortcut("M", "Mute"),
                new Shortcut("F", "Favorite current song"),
                new Shortcut("S", "Shuffle on or off"),
                new Shortcut("R", "Repeat off, all, one"),
                new Shortcut("Enter", "Play the selected tracks"),
                new Shortcut("F2", "Rename the selected file (or edit multiple songs)"),
                new Shortcut("Ctrl E", "Edit the selected songs' info & cover"),
                new Shortcut("Ctrl F", "Search your library"),
                new Shortcut("Esc", "Close the open panel")
            };
            ShowSection("library");
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            // Checked fires while the first item is parsed, before the section panels exist.
            if (SectionLibrary == null || sender is not RadioButton { CommandParameter: string key })
                return;
            ShowSection(key);
        }

        private void ShowSection(string key)
        {
            var sections = new (string Key, FrameworkElement Panel)[]
            {
                ("library", SectionLibrary),
                ("metadata", SectionMetadata),
                ("sound", SectionSound),
                ("online", SectionOnline),
                ("appearance", SectionAppearance),
                ("window", SectionWindow),
                ("shortcuts", SectionShortcuts),
                ("about", SectionAbout)
            };

            foreach (var (sectionKey, panel) in sections)
            {
                if (sectionKey == key)
                {
                    if (panel.Visibility != Visibility.Visible)
                    {
                        panel.Visibility = Visibility.Visible;
                        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
                    }
                }
                else
                {
                    panel.Visibility = Visibility.Collapsed;
                    panel.BeginAnimation(OpacityProperty, null);
                    panel.Opacity = 1;
                }
            }

            SettingsScroll.ScrollToTop();
        }
    }
}
