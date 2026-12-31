using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;
using Windows.UI.Xaml;

namespace PocketMail.ViewModels
{
    /// <summary>
    /// State and commands behind MainPage: account login, folder list, paged message list,
    /// refresh / load-more and error reporting. All members are touched on the UI thread only.
    /// </summary>
    public sealed class MainViewModel : ObservableObject
    {
        private const int PageSize = 25;

        private readonly MailSession _session;

        private bool _isBusy;
        private string _loadingText = string.Empty;
        private string _errorMessage = string.Empty;
        private string _folderTitle = "收件箱";
        private string _accountTitle = string.Empty;
        private string _emptyText = "这里还没有邮件";
        private bool _hasMore;
        private MailFolder _selectedFolder;
        private MailAccount _account;
        private bool _needsReload = true;
        private int _loadGeneration;
        private int _nextOffset;

        public ObservableCollection<MailListItem> Messages { get; private set; }
        public ObservableCollection<FolderItem> Folders { get; private set; }

        public MainViewModel(MailSession session)
        {
            if (session == null) throw new ArgumentNullException("session");
            _session = session;
            Messages = new ObservableCollection<MailListItem>();
            Folders = new ObservableCollection<FolderItem>();
        }

        // ---------------------------------------------------------------------
        // Bindable properties
        // ---------------------------------------------------------------------

        public bool IsBusy
        {
            get { return _isBusy; }
            private set
            {
                if (SetProperty(ref _isBusy, value)) RaiseDerived();
            }
        }

        public string LoadingText
        {
            get { return _loadingText; }
            private set { SetProperty(ref _loadingText, value); }
        }

        public string ErrorMessage
        {
            get { return _errorMessage; }
            private set
            {
                if (SetProperty(ref _errorMessage, value)) RaiseDerived();
            }
        }

        public string FolderTitle
        {
            get { return _folderTitle; }
            private set { SetProperty(ref _folderTitle, value); }
        }

        public string AccountTitle
        {
            get { return _accountTitle; }
            private set { SetProperty(ref _accountTitle, value); }
        }

        public string EmptyText
        {
            get { return _emptyText; }
            private set { SetProperty(ref _emptyText, value); }
        }

        public MailFolder SelectedFolder { get { return _selectedFolder; } }

        public bool NeedsReload { get { return _needsReload; } }

        public Visibility LoadingVisibility
        {
            get { return _isBusy && Messages.Count == 0 && string.IsNullOrEmpty(_errorMessage) ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility BusyBarVisibility
        {
            get { return _isBusy && Messages.Count > 0 ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility EmptyVisibility
        {
            get { return !_isBusy && string.IsNullOrEmpty(_errorMessage) && Messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility ErrorVisibility
        {
            get { return string.IsNullOrEmpty(_errorMessage) ? Visibility.Collapsed : Visibility.Visible; }
        }

        public Visibility LoadMoreVisibility
        {
            get { return !_isBusy && _hasMore && Messages.Count > 0 ? Visibility.Visible : Visibility.Collapsed; }
        }

        private void RaiseDerived()
        {
            OnPropertyChanged("LoadingVisibility");
            OnPropertyChanged("BusyBarVisibility");
            OnPropertyChanged("EmptyVisibility");
            OnPropertyChanged("ErrorVisibility");
            OnPropertyChanged("LoadMoreVisibility");
        }

        // ---------------------------------------------------------------------
        // Account / initial loading
        // ---------------------------------------------------------------------

        /// <summary>
        /// Called every time MainPage becomes visible. Logs in again only when the account changed or a
        /// previous load failed; otherwise it returns immediately and keeps the current list state.
        /// </summary>
        public async Task LoadAccountAsync(MailAccount account)
        {
            if (account == null) return;
            _account = account;
            AccountTitle = string.IsNullOrEmpty(account.DisplayName) ? account.Email : account.DisplayName + " · " + account.Email;

            if (_session.IsSameAccount(account))
            {
                if (!_needsReload) return;
                await InitialLoginAndLoadAsync(account);
                return;
            }

            ResetData();
            await InitialLoginAndLoadAsync(account);
        }

        private async Task InitialLoginAndLoadAsync(MailAccount account)
        {
            int generation = ++_loadGeneration;
            ErrorMessage = string.Empty;
            EmptyText = string.Empty;
            IsBusy = true;
            LoadingText = "正在登录邮箱…";
            try
            {
                if (!_session.IsSameAccount(account) || _session.Account == null || !_session.IsConnected)
                    await _session.LoginAsync(account, CancellationToken.None);

                if (generation != _loadGeneration) return;

                PopulateFolders(_session.Folders);
                MailFolder first = _session.Inbox ?? (_session.Folders.Count > 0 ? _session.Folders[0] : null);
                if (first == null)
                {
                    _needsReload = true;
                    IsBusy = false;
                    EmptyText = "邮箱里没有可用的文件夹";
                    RaiseDerived();
                    return;
                }
                await SelectFolderCoreAsync(first, generation);
            }
            catch (Exception ex)
            {
                if (generation != _loadGeneration) return;
                _needsReload = true;
                IsBusy = false;
                ErrorMessage = ErrorText.For(ex);
                RaiseDerived();
            }
        }

        private void ResetData()
        {
            _loadGeneration++;
            _needsReload = true;
            _selectedFolder = null;
            _hasMore = false;
            _nextOffset = 0;
            Messages.Clear();
            Folders.Clear();
            ErrorMessage = string.Empty;
            EmptyText = "这里还没有邮件";
            FolderTitle = "收件箱";
            IsBusy = false;
            RaiseDerived();
        }

        private void PopulateFolders(System.Collections.Generic.IList<MailFolder> folders)
        {
            Folders.Clear();
            if (folders != null)
            {
                for (int i = 0; i < folders.Count; i++) Folders.Add(new FolderItem(folders[i]));
            }
            RaiseDerived();
        }

        // ---------------------------------------------------------------------
        // Folder selection / refresh / paging
        // ---------------------------------------------------------------------

        public async Task SelectFolderAsync(MailFolder folder)
        {
            if (folder == null || _isBusy) return;
            if (_selectedFolder != null && string.Equals(_selectedFolder.FullName, folder.FullName, StringComparison.OrdinalIgnoreCase)) return;
            int generation = ++_loadGeneration;
            await SelectFolderCoreAsync(folder, generation);
        }

        private async Task<bool> SelectFolderCoreAsync(MailFolder folder, int generation)
        {
            _selectedFolder = folder;
            FolderTitle = folder.DisplayName;
            Messages.Clear();
            _hasMore = false;
            _nextOffset = 0;
            ErrorMessage = string.Empty;
            IsBusy = true;
            LoadingText = "正在加载邮件…";
            RaiseDerived();
            try
            {
                MailPage page = await _session.LoadMessagesAsync(folder, 0, PageSize, CancellationToken.None);
                if (generation != _loadGeneration) return false;

                AppendSummaries(page.Messages);
                _nextOffset = page.Messages.Count;
                _hasMore = page.HasMore;
                EmptyText = Messages.Count == 0 ? "这个文件夹里还没有邮件" : string.Empty;
                _needsReload = false;
                return true;
            }
            catch (Exception ex)
            {
                if (generation != _loadGeneration) return false;
                _needsReload = true;
                ErrorMessage = ErrorText.For(ex);
                return false;
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    IsBusy = false;
                    RaiseDerived();
                }
            }
        }

        /// <summary>Re-reads the current folder (or retries the initial login when it failed).</summary>
        public async Task RefreshAsync()
        {
            if (_needsReload || _selectedFolder == null)
            {
                if (_account != null) await InitialLoginAndLoadAsync(_account);
                return;
            }

            MailFolder folder = _selectedFolder;
            int generation = ++_loadGeneration;
            int count = Math.Max(PageSize, Messages.Count);
            ErrorMessage = string.Empty;
            IsBusy = true;
            LoadingText = "正在刷新…";
            RaiseDerived();
            try
            {
                MailPage page = await _session.LoadMessagesAsync(folder, 0, count, CancellationToken.None);
                if (generation != _loadGeneration) return;

                Messages.Clear();
                AppendSummaries(page.Messages);
                _nextOffset = page.Messages.Count;
                _hasMore = page.HasMore;
                EmptyText = Messages.Count == 0 ? "这个文件夹里还没有邮件" : string.Empty;
            }
            catch (Exception ex)
            {
                if (generation == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    IsBusy = false;
                    RaiseDerived();
                }
            }
        }

        public async Task LoadMoreAsync()
        {
            if (_isBusy || !_hasMore || _selectedFolder == null) return;

            MailFolder folder = _selectedFolder;
            int generation = _loadGeneration;
            int offset = _nextOffset;
            ErrorMessage = string.Empty;
            IsBusy = true;
            LoadingText = "正在加载更多…";
            RaiseDerived();
            try
            {
                MailPage page = await _session.LoadMessagesAsync(folder, offset, PageSize, CancellationToken.None);
                if (generation != _loadGeneration) return;

                AppendSummaries(page.Messages);
                _nextOffset = offset + page.Messages.Count;
                _hasMore = page.HasMore;
            }
            catch (Exception ex)
            {
                if (generation == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    IsBusy = false;
                    RaiseDerived();
                }
            }
        }

        /// <summary>Removes a message that was just deleted in MessagePage and adjusts the server offset.</summary>
        public void RemoveMessageFromServer(uint uid)
        {
            for (int i = 0; i < Messages.Count; i++)
            {
                if (Messages[i].Uid == uid)
                {
                    Messages.RemoveAt(i);
                    if (_nextOffset > 0) _nextOffset--;
                    break;
                }
            }
            if (Messages.Count == 0) EmptyText = "这个文件夹里还没有邮件";
            RaiseDerived();
        }

        private void AppendSummaries(System.Collections.Generic.IList<MailSummary> summaries)
        {
            if (summaries == null) return;
            for (int i = 0; i < summaries.Count; i++)
            {
                MailSummary summary = summaries[i];
                if (summary == null) continue;
                bool exists = false;
                for (int k = 0; k < Messages.Count; k++)
                {
                    if (Messages[k].Uid == summary.Uid) { exists = true; break; }
                }
                if (!exists) Messages.Add(MailListItem.FromSummary(summary));
            }
        }
    }
}
