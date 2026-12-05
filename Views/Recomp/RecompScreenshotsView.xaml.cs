using System.Windows;
using System.Windows.Controls;
using SteamPluginManager.Services.API;

namespace SteamPluginManager.Views.Recomp
{
    public partial class RecompScreenshotsView : Grid
    {
        public RecompScreenshotsView()
        {
            InitializeComponent();
        }

        internal void Refresh()
        {
            var list = RecompService.LoadLocalScreenshots();
            ScreenshotsItemsControl.ItemsSource = list;
            ScreenshotsEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OpenScreenshotsFolder_Click(object sender, RoutedEventArgs e)
            => RecompView.OpenScreenshotsFolder();
    }
}
