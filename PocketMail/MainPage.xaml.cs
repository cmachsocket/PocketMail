using System;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Services;
using PocketMail.ViewModels;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace PocketMail
{
    /// <summary>Message list page: folder pane (SplitView) + inbox style list + overlays for loading/empty/errors.</summary>
    public sealed partial class MainPage : Page
    {
        private bool _suppressFolderSelection;
        private bool _navigatingToAccount;

        public MainViewModel ViewModel { get; private set; }

        public MainPage()
        {
            ViewModel = new MainViewModel(((App)Application.Current).Session);
            this.InitializeComponent();
        }

        private App AppHost { get { return (App)Application.Current; } }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _navigatingToAccount = false;
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            await InitializePageAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
        }

        private async Task InitializePageAsync()
        {
            // Fallback: the account was removed while this (cached) page was alive.
            if (!AccountStore.HasAccount)
            {
                await RedirectToAccountPageAsync();
                return;
            }
            MailAccount account = AccountStore.Load();
            if (account == null || string.IsNullOrEmpty(account.Email) || string.IsNullOrEmpty(account.Password))
            {
                await RedirectToAccountPageAsync();
                return;
            }

            // Apply a deletion reported by MessagePage before refreshing the list.
            bool refreshAfterSend = App.PendingListRefresh;
            App.PendingListRefresh = false;

            await ViewModel.LoadAccountAsync(account);
            ApplyPendingDeletion();
            SyncFolderSelection();

            if (refreshAfterSend && ViewModel.SelectedFolder != null && !ViewModel.IsBusy)
            {
                await ViewModel.RefreshAsync();
                SyncFolderSelection();
            }
        }

        private void ApplyPendingDeletion()
        {
            if (!App.PendingDeletedUid.HasValue) return;
            uint uid = App.PendingDeletedUid.Value;
            MailFolder folder = App.PendingDeletedFolder;
            App.PendingDeletedUid = null;
            App.PendingDeletedFolder = null;
            if (folder != null && ViewModel.SelectedFolder != null &&
                string.Equals(folder.FullName, ViewModel.SelectedFolder.FullName, StringComparison.OrdinalIgnoreCase))
            {
                ViewModel.RemoveMessageFromServer(uid);
            }
        }

        /// <summary>
        /// Redirects to the account page when no account is configured. The navigation is deferred to the
        /// next UI tick: Frame.Navigate is ignored while the Frame is still completing the navigation that
        /// led to this page (which is exactly the situation inside OnNavigatedTo).
        /// </summary>
        private async Task RedirectToAccountPageAsync()
        {
            if (_navigatingToAccount) return;
            _navigatingToAccount = true;
            await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, delegate { Frame.Navigate(typeof(AccountPage)); });
        }

        /// <summary>Keeps the ListView selection in sync with the folder that is actually loaded.</summary>
        private void SyncFolderSelection()
        {
            _suppressFolderSelection = true;
            try
            {
                MailFolder selected = ViewModel.SelectedFolder;
                if (selected == null)
                {
                    FolderList.SelectedItem = null;
                    return;
                }
                FolderItem match = null;
                for (int i = 0; i < ViewModel.Folders.Count; i++)
                {
                    if (string.Equals(ViewModel.Folders[i].Folder.FullName, selected.FullName, StringComparison.OrdinalIgnoreCase))
                    {
                        match = ViewModel.Folders[i];
                        break;
                    }
                }
                FolderList.SelectedItem = match;
            }
            finally
            {
                _suppressFolderSelection = false;
            }
        }

        // ---------------------------------------------------------------------
        // Event handlers
        // ---------------------------------------------------------------------

        private async void OnFolderSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressFolderSelection) return;
            FolderItem item = FolderList.SelectedItem as FolderItem;
            if (item == null) return;
            FolderSplitView.IsPaneOpen = false;
            MailFolder folder = item.Folder;
            if (ViewModel.SelectedFolder != null &&
                string.Equals(ViewModel.SelectedFolder.FullName, folder.FullName, StringComparison.OrdinalIgnoreCase))
                return;
            await ViewModel.SelectFolderAsync(folder);
            SyncFolderSelection();
        }

        private void OnMenuClick(object sender, RoutedEventArgs e)
        {
            FolderSplitView.IsPaneOpen = !FolderSplitView.IsPaneOpen;
        }

        private async void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            await ViewModel.RefreshAsync();
            SyncFolderSelection();
        }

        private async void OnRetryClick(object sender, RoutedEventArgs e)
        {
            await ViewModel.RefreshAsync();
            SyncFolderSelection();
        }

        private async void OnComposeClick(object sender, RoutedEventArgs e)
        {
            if (AppHost.Session.Account == null)
            {
                await RedirectToAccountPageAsync();
                return;
            }
            Frame.Navigate(typeof(ComposePage));
        }

        private void OnMessageClick(object sender, ItemClickEventArgs e)
        {
            MailListItem item = e.ClickedItem as MailListItem;
            MailFolder folder = ViewModel.SelectedFolder;
            if (item == null || folder == null) return;
            Frame.Navigate(typeof(MessagePage), new MessagePageArgs { Item = item, Folder = folder });
        }

        private async void OnLoadMoreClick(object sender, RoutedEventArgs e)
        {
            await ViewModel.LoadMoreAsync();
        }

        private void OnAccountClick(object sender, RoutedEventArgs e)
        {
            FolderSplitView.IsPaneOpen = false;
            Frame.Navigate(typeof(AccountPage));
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (FolderSplitView.IsPaneOpen)
            {
                FolderSplitView.IsPaneOpen = false;
                e.Handled = true;
            }
        }
    }
}
