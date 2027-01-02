using System;
using System.Collections.Generic;
using System.Threading;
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
    /// <summary>Message list page: account/folder pane (SplitView) + aggregated or per-folder message list.</summary>
    public sealed partial class MainPage : Page
    {
        private bool _suppressFolderSelection;
        private bool _navigatingToAccount;
        private bool _firstFramePending = true;
        private bool _suppressJunkToggle;
        private int _initGeneration;

        public MainViewModel ViewModel { get; private set; }

        public MainPage()
        {
            ViewModel = new MainViewModel(((App)Application.Current).Hub);
            this.InitializeComponent();
        }

        private App AppHost { get { return (App)Application.Current; } }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _navigatingToAccount = false;
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;

            // Important for Windows 10 Mobile startup: let this page render its first frame before doing
            // any storage (PasswordVault) or network work. Previously OnNavigatedTo synchronously read
            // PasswordVault / built the busy state before the first frame, which could leave the splash
            // screen frozen on slow devices.
            if (_firstFramePending)
            {
                _firstFramePending = false;
                await Task.Delay(40);
            }
            await InitializePageAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            _initGeneration++;
        }

        private async Task InitializePageAsync()
        {
            int gen = ++_initGeneration;

            // Fallback: the account was removed while this (cached) page was alive.
            if (!AccountStore.HasAccounts)
            {
                await RedirectToAccountPageAsync();
                return;
            }

            // Read saved accounts on a worker thread: PasswordVault calls are synchronous and must not block
            // the UI thread (also keeps the first screen responsive if the vault service is slow).
            List<MailAccount> accounts;
            try
            {
                accounts = await AccountStore.LoadAllAsync();
            }
            catch (Exception ex)
            {
                if (gen != _initGeneration) return;
                ViewModel.ErrorMessage = "读取已保存的账户失败：" + ex.Message;
                return;
            }
            if (gen != _initGeneration) return;
            if (accounts == null || accounts.Count == 0)
            {
                await RedirectToAccountPageAsync();
                return;
            }

            _suppressJunkToggle = true;
            IncludeJunkCheckBox.IsChecked = AccountStore.IncludeJunkInAggregate;
            _suppressJunkToggle = false;
            ViewModel.IncludeJunk = AccountStore.IncludeJunkInAggregate;

            // Apply a deletion reported by MessagePage before refreshing the list.
            bool refreshAfterSend = App.PendingListRefresh;
            App.PendingListRefresh = false;

            // Always consume pending deletion state even if its account is gone.
            string pendingAccount = App.PendingDeletedAccount;
            MailFolder pendingFolder = App.PendingDeletedFolder;
            uint? pendingUid = App.PendingDeletedUid;
            App.PendingDeletedAccount = null;
            App.PendingDeletedFolder = null;
            App.PendingDeletedUid = null;

            await ViewModel.LoadAccountsAsync(accounts, CancellationToken.None);
            if (gen != _initGeneration) return;

            if (pendingUid.HasValue && pendingFolder != null)
            {
                ViewModel.RemoveMessageFromServer(pendingAccount, pendingFolder, pendingUid.Value);
            }
            SyncFolderSelection();

            if (refreshAfterSend && !ViewModel.IsBusy && (ViewModel.IsAggregateMode || ViewModel.SelectedFolder != null))
            {
                await ViewModel.RefreshAsync();
                if (gen != _initGeneration) return;
                SyncFolderSelection();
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

        /// <summary>Keeps the ListView selection in sync with the view that is actually loaded.</summary>
        private void SyncFolderSelection()
        {
            _suppressFolderSelection = true;
            try
            {
                FolderItem match = null;
                if (ViewModel.IsAggregateMode)
                {
                    for (int i = 0; i < ViewModel.Folders.Count; i++)
                    {
                        if (ViewModel.Folders[i].IsAggregate) { match = ViewModel.Folders[i]; break; }
                    }
                }
                else
                {
                    MailFolder selected = ViewModel.SelectedFolder;
                    if (selected != null)
                    {
                        for (int i = 0; i < ViewModel.Folders.Count; i++)
                        {
                            FolderItem item = ViewModel.Folders[i];
                            if (item.Kind != FolderItemKind.Folder) continue;
                            if (!string.Equals(item.AccountEmail, ViewModel.SelectedAccountEmail, StringComparison.OrdinalIgnoreCase)) continue;
                            if (string.Equals(item.Folder.FullName, selected.FullName, StringComparison.OrdinalIgnoreCase))
                            {
                                match = item;
                                break;
                            }
                        }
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
            if (!item.IsSelectable)
            {
                // Account headers are not selectable views; restore the current selection.
                SyncFolderSelection();
                return;
            }
            FolderSplitView.IsPaneOpen = false;
            if (item.IsAggregate)
            {
                if (ViewModel.IsAggregateMode) return;
                await ViewModel.SelectAggregateAsync();
                SyncFolderSelection();
                return;
            }
            if (item.Folder == null) return;
            if (!ViewModel.IsAggregateMode &&
                string.Equals(ViewModel.SelectedAccountEmail, item.AccountEmail, StringComparison.OrdinalIgnoreCase) &&
                ViewModel.SelectedFolder != null &&
                string.Equals(ViewModel.SelectedFolder.FullName, item.Folder.FullName, StringComparison.OrdinalIgnoreCase))
                return;
            await ViewModel.SelectFolderAsync(item.AccountEmail, item.Folder);
            SyncFolderSelection();
        }

        private async void OnIncludeJunkClick(object sender, RoutedEventArgs e)
        {
            if (_suppressJunkToggle) return;
            bool include = IncludeJunkCheckBox.IsChecked == true;
            if (AccountStore.IncludeJunkInAggregate == include) return;
            AccountStore.IncludeJunkInAggregate = include;
            ViewModel.IncludeJunk = include;
            if (ViewModel.IsAggregateMode && !ViewModel.IsBusy)
            {
                await ViewModel.RefreshAsync();
                SyncFolderSelection();
            }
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
            if (!AppHost.Hub.HasSessions)
            {
                await RedirectToAccountPageAsync();
                return;
            }
            Frame.Navigate(typeof(ComposePage));
        }

        private void OnMessageClick(object sender, ItemClickEventArgs e)
        {
            MailListItem item = e.ClickedItem as MailListItem;
            if (item == null) return;
            MailFolder folder = item.Folder ?? ViewModel.SelectedFolder;
            if (folder == null) return;
            Frame.Navigate(typeof(MessagePage), new MessagePageArgs
            {
                Item = item,
                Folder = folder,
                AccountEmail = string.IsNullOrEmpty(item.AccountEmail) ? ViewModel.SelectedAccountEmail : item.AccountEmail
            });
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

        private void OnDavImportClick(object sender, RoutedEventArgs e)
        {
            FolderSplitView.IsPaneOpen = false;
            Frame.Navigate(typeof(DavImportPage));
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
