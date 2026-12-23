using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SteamPluginManager.Models;
using SteamPluginManager.Services.API;
using SteamPluginManager;

namespace SteamPluginManager.Views.BigPicture
{
    public partial class BigPictureToolsView : UserControl
    {
        private List<DiscordForumPost> _posts = new();
        private DiscordForumPost? _selectedPost;
        private bool _isLoading;

        public BigPictureToolsView()
        {
            InitializeComponent();
            Loaded += BigPictureToolsView_Loaded;
        }

        private async void BigPictureToolsView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_posts.Count == 0 && !_isLoading)
                await LoadPostsAsync();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
            => _ = LoadPostsAsync();

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
        }

        private async Task LoadPostsAsync()
        {
            if (_isLoading) return;
            _isLoading = true;
            RefreshButton.IsEnabled = false;
            LoadingPanel.Visibility = Visibility.Visible;
            EmptyPostsText.Visibility = Visibility.Collapsed;
            PostsListItems.ItemsSource = null;

            try
            {
                _posts = await DiscordForumService.GetPostsAsync();
                ApplyFilter();
                if (_posts.Count > 0 && _selectedPost == null)
                    SelectPost(_posts[0]);
            }
            catch (Exception ex)
            {
                EmptyPostsText.Text = $"Could not load tools: {ex.Message}";
                EmptyPostsText.Visibility = Visibility.Visible;
                PostsCountText.Text = "Failed to load posts";
            }
            finally
            {
                LoadingPanel.Visibility = Visibility.Collapsed;
                RefreshButton.IsEnabled = true;
                _isLoading = false;
            }
        }

        private void ApplyFilter()
        {
            string query = SearchBox.Text?.Trim() ?? string.Empty;
            var filtered = string.IsNullOrWhiteSpace(query)
                ? _posts
                : _posts.Where(p => p.MatchesSearch(query)).ToList();

            PostsListItems.ItemsSource = filtered;
            PostsCountText.Text = filtered.Count == 1 ? "1 forum thread" : $"{filtered.Count} forum threads";
            EmptyPostsText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PostCard_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is DiscordForumPost post)
                SelectPost(post);
        }

        private void SelectPost(DiscordForumPost post)
        {
            _selectedPost = post;
            SelectPromptText.Visibility = Visibility.Collapsed;
            ReaderScrollViewer.Visibility = Visibility.Visible;
            ReaderTitleText.Text = post.Title;
            ReaderAuthorText.Text = string.IsNullOrWhiteSpace(post.Author) ? "Community" : post.Author;
            ReaderDateText.Text = post.CreatedAtText;
            OpenThreadUrlButton.Visibility = Uri.TryCreate(post.Url, UriKind.Absolute, out _) ? Visibility.Visible : Visibility.Collapsed;

            ToolsPostDetailView.PopulateFormattedLinks(ReaderContentText, post.DisplayContent, OnLinkClicked);
            BuildAttachmentsList(post);
            RepliesItemsControl.ItemsSource = post.Replies;

            if (post.RepliesLoaded)
            {
                RepliesStatusText.Text = string.IsNullOrWhiteSpace(post.RepliesStatus) ? $"{post.Replies.Count} replies" : post.RepliesStatus;
                LoadEarlierRepliesButton.Visibility = post.HasMoreReplies ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                _ = LoadRepliesAsync(post, loadOlder: false);
            }

            ReaderScrollViewer.ScrollToTop();
        }

        private static void OnLinkClicked(Uri uri)
        {
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { }
        }

        private void OpenThreadUrlButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPost != null && Uri.TryCreate(_selectedPost.Url, UriKind.Absolute, out var uri))
                OnLinkClicked(uri);
        }

        private void BuildAttachmentsList(DiscordForumPost post)
        {
            AttachmentsListPanel.Children.Clear();
            if (post.Attachments == null || post.Attachments.Count == 0)
            {
                AttachmentsSection.Visibility = Visibility.Collapsed;
                return;
            }

            AttachmentsSection.Visibility = Visibility.Visible;
            foreach (var attachment in post.Attachments)
            {
                var row = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x12, 0x15, 0x1C)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                meta.Children.Add(new TextBlock
                {
                    Text = attachment.FileName,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                meta.Children.Add(new TextBlock
                {
                    Text = attachment.SizeText,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8))
                });
                Grid.SetColumn(meta, 0);
                grid.Children.Add(meta);

                var dlBtn = new Button
                {
                    Content = "Download",
                    Style = (Style)FindResource("BpToolsPillButton"),
                    Height = 36,
                    Padding = new Thickness(16, 0, 16, 0),
                    FontSize = 12.5
                };
                dlBtn.Click += async (_, _) => await DownloadAttachmentInlineAsync(attachment, dlBtn);
                Grid.SetColumn(dlBtn, 1);
                grid.Children.Add(dlBtn);

                row.Child = grid;
                AttachmentsListPanel.Children.Add(row);
            }
        }

        private async Task DownloadAttachmentInlineAsync(DiscordForumAttachment attachment, Button trigger)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save Attachment",
                FileName = attachment.FileName
            };

            if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FileName))
                return;

            trigger.IsEnabled = false;
            AttachmentProgressPanel.Visibility = Visibility.Visible;
            AttachmentProgressBar.IsIndeterminate = true;
            AttachmentStatusText.Text = $"Downloading {attachment.FileName}...";

            try
            {
                await DiscordForumService.DownloadAttachmentAsync(attachment, dlg.FileName);
                AttachmentStatusText.Text = $"Saved {attachment.FileName}";
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast($"Downloaded {attachment.FileName}");
            }
            catch (Exception ex)
            {
                AttachmentStatusText.Text = $"Download failed: {ex.Message}";
                WindowNavigator.GetBigPicture()?.ShowBigPictureToast("Attachment download failed");
            }
            finally
            {
                trigger.IsEnabled = true;
                AttachmentProgressBar.IsIndeterminate = false;
                AttachmentProgressBar.Value = 100;
            }
        }

        private void LoadEarlierRepliesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedPost != null)
                _ = LoadRepliesAsync(_selectedPost, loadOlder: true);
        }

        private async Task LoadRepliesAsync(DiscordForumPost post, bool loadOlder)
        {
            if (post.IsLoadingReplies) return;
            post.IsLoadingReplies = true;
            LoadEarlierRepliesButton.IsEnabled = false;
            RepliesStatusText.Text = "Loading replies...";

            try
            {
                var page = await DiscordForumService.GetRepliesAsync(post.Id, loadOlder ? post.BeforeReplyId : null);
                if (!loadOlder)
                    post.Replies.Clear();

                int insertIdx = 0;
                foreach (var reply in page.Replies)
                {
                    if (loadOlder)
                        post.Replies.Insert(insertIdx++, reply);
                    else
                        post.Replies.Add(reply);
                }

                post.RepliesLoaded = true;
                post.HasMoreReplies = page.HasMore;
                post.BeforeReplyId = page.BeforeMessageId;
                post.RepliesStatus = post.Replies.Count == 0 ? "No replies yet." : $"{post.Replies.Count} replies loaded";

                if (_selectedPost == post)
                {
                    RepliesStatusText.Text = post.RepliesStatus;
                    LoadEarlierRepliesButton.Visibility = post.HasMoreReplies ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                if (_selectedPost == post)
                    RepliesStatusText.Text = $"Could not load replies: {ex.Message}";
            }
            finally
            {
                post.IsLoadingReplies = false;
                LoadEarlierRepliesButton.IsEnabled = true;
            }
        }
    }
}
