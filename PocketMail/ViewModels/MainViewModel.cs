using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Services;
using Windows.UI.Xaml;

namespace PocketMail.ViewModels
{
    /// <summary>
    /// Drives MainPage: logs in every saved account, shows the aggregated inbox (optionally including Junk)
    /// or a single folder of one account, and handles paging / refresh / optimistic deletion.
    /// </summary>
    public sealed class MainViewModel : ObservableObject
    {
        private const int PageSize = 25;

        private readonly MailHub _hub;
        private readonly List<MailAccount> _accounts = new List<MailAccount>();
        private readonly List<MailAccount> _activeAccounts = new List<MailAccount>();

        private bool _isBusy;
        private string _loadingText = "正在加载…";
        private string _errorMessage = string.Empty;
        private string _folderTitle = "收件箱";
        private string _accountTitle = string.Empty;
        private string _emptyText = "这里还没有邮件";
        private bool _hasMore;
        private bool _isAggregate;
        private MailFolder _selectedFolder;
        private string _selectedAccountEmail = string.Empty;
        private bool _needsReload = true;
        private int _loadGeneration;
        private int _nextOffset;
        private bool _includeJunk;

        public ObservableCollection<MailListItem> Messages { get; private set; }
        public ObservableCollection<FolderItem> Folders { get; private set; }

        public MainViewModel(MailHub hub)
        {
            if (hub == null) throw new ArgumentNullException("hub");
            _hub = hub;
            Messages = new ObservableCollection<MailListItem>();
            Folders = new ObservableCollection<FolderItem>();
            _includeJunk = AccountStore.IncludeJunkInAggregate;
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            private set { if (!SetProperty(ref _isBusy, value)) return; RaiseDerived(); }
        }

        public string LoadingText
        {
            get { return _loadingText; }
            private set { if (SetProperty(ref _loadingText, value)) RaiseDerived(); }
        }

        public string ErrorMessage
        {
            get { return _errorMessage; }
            set { if (SetProperty(ref _errorMessage, value)) RaiseDerived(); }
        }

        public string FolderTitle
        {
            get { return _folderTitle; }
            private set { if (SetProperty(ref _folderTitle, value)) { } }
        }

        public string AccountTitle
        {
            get { return _accountTitle; }
            private set { if (SetProperty(ref _accountTitle, value)) { } }
        }

        public string EmptyText
        {
            get { return _emptyText; }
            private set { if (SetProperty(ref _emptyText, value)) RaiseDerived(); }
        }

        public bool HasMore
        {
            get { return _hasMore; }
            private set { if (SetProperty(ref _hasMore, value)) RaiseDerived(); }
        }

        public MailFolder SelectedFolder { get { return _selectedFolder; } }
        public string SelectedAccountEmail { get { return _selectedAccountEmail; } }
        public bool IsAggregateMode { get { return _isAggregate; } }

        public bool IncludeJunk
        {
            get { return _includeJunk; }
            set { _includeJunk = value; }
        }

        public Visibility LoadingVisibility
        {
            get { return (_isBusy && Messages.Count == 0 && string.IsNullOrEmpty(_errorMessage)) ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility BusyBarVisibility
        {
            get { return (_isBusy && Messages.Count > 0) ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility EmptyVisibility
        {
            get { return (!_isBusy && string.IsNullOrEmpty(_errorMessage) && Messages.Count == 0) ? Visibility.Visible : Visibility.Collapsed; }
        }

        public Visibility ErrorVisibility
        {
            get { return string.IsNullOrEmpty(_errorMessage) ? Visibility.Collapsed : Visibility.Visible; }
        }

        public Visibility LoadMoreVisibility
        {
            get { return (_hasMore && !_isBusy && Messages.Count > 0) ? Visibility.Visible : Visibility.Collapsed; }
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
        // Account loading
        // ---------------------------------------------------------------------

        /// <summary>Logs in (if needed) all saved accounts and shows the aggregate inbox or a single inbox.</summary>
        public async Task LoadAccountsAsync(IList<MailAccount> accounts, CancellationToken ct)
        {
            var list = new List<MailAccount>();
            if (accounts != null)
            {
                for (int i = 0; i < accounts.Count; i++)
                {
                    if (accounts[i] != null && !string.IsNullOrEmpty(accounts[i].Email)) list.Add(accounts[i]);
                }
            }

            if (list.Count > 0 && SameAccounts(list) && !_needsReload && _activeAccounts.Count > 0 && AreActiveSessionsReady())
                return;

            await LoginAndLoadAsync(list, ct);
        }

        private bool SameAccounts(IList<MailAccount> list)
        {
            if (list.Count != _accounts.Count) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (!string.Equals(list[i].Email, _accounts[i].Email, StringComparison.OrdinalIgnoreCase)) return false;
                MailSession session = _hub.FindSession(list[i].Email);
                if (session == null || session.Account == null || !session.IsSameAccount(list[i])) return false;
            }
            return true;
        }

        private bool AreActiveSessionsReady()
        {
            for (int i = 0; i < _activeAccounts.Count; i++)
            {
                MailSession session = _hub.FindSession(_activeAccounts[i].Email);
                if (session == null || session.Account == null) return false;
            }
            return true;
        }

        private async Task LoginAndLoadAsync(IList<MailAccount> accounts, CancellationToken ct)
        {
            bool hadSelection = _isAggregate || _selectedFolder != null;
            bool prevAggregate = _isAggregate;
            string prevEmail = _selectedAccountEmail;
            MailFolder prevFolder = _selectedFolder;
            int prevAccountCount = _accounts.Count;

            int gen = ++_loadGeneration;
            ResetData();
            _accounts.Clear();
            if (accounts != null) _accounts.AddRange(accounts);

            if (_accounts.Count == 0)
            {
                _needsReload = true;
                _errorMessage = "尚未添加邮箱账户，请先在账户设置中添加。";
                OnPropertyChanged("ErrorMessage");
                RaiseDerived();
                return;
            }

            IsBusy = true;
            ErrorMessage = string.Empty;
            LoadingText = "正在登录邮箱…";

            var ok = new List<MailAccount>();
            var errors = new List<string>();
            for (int i = 0; i < _accounts.Count; i++)
            {
                if (gen != _loadGeneration) return;
                MailAccount account = _accounts[i];
                string label = LabelOf(account);
                LoadingText = _accounts.Count > 1
                    ? ("正在登录 " + (i + 1) + "/" + _accounts.Count + "：" + label + "…")
                    : "正在登录邮箱…";
                try
                {
                    MailSession existing = _hub.FindSession(account.Email);
                    if (existing != null && existing.Account != null && existing.IsSameAccount(account))
                    {
                        ok.Add(account);
                    }
                    else
                    {
                        await _hub.LoginAsync(account, ct);
                        ok.Add(account);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) { IsBusy = false; return; }
                    errors.Add(label + "：操作已取消");
                }
                catch (Exception ex)
                {
                    errors.Add(label + "：" + ErrorText.For(ex));
                }
            }

            if (gen != _loadGeneration) return;

            _activeAccounts.Clear();
            _activeAccounts.AddRange(ok);
            AccountTitle = ok.Count > 1 ? (ok.Count + " 个账户") : (ok.Count == 1 ? DisplayOf(ok[0]) : string.Empty);
            PopulatePane(ok);

            if (errors.Count > 0) ErrorMessage = string.Join("\n", errors);

            if (ok.Count == 0)
            {
                _needsReload = true;
                IsBusy = false;
                RaiseDerived();
                return;
            }

            bool accountsChanged = prevAccountCount != ok.Count;
            bool loaded = false;
            try
            {
                if (accountsChanged || !hadSelection)
                {
                    if (ok.Count > 1) { SetSelectionState(true, null, null); await ApplyAggregateAsync(gen, true); loaded = true; }
                    else
                    {
                        MailAccount first = ok[0];
                        MailSession s = _hub.FindSession(first.Email);
                        MailFolder inbox = s != null ? (s.Inbox ?? (s.Folders.Count > 0 ? s.Folders[0] : null)) : null;
                        if (inbox != null) { SetSelectionState(false, first, inbox); loaded = await ApplyFolderAsync(gen, first, inbox, true); }
                    }
                }
                else if (prevAggregate)
                {
                    SetSelectionState(true, null, null);
                    loaded = await ApplyAggregateAsync(gen, true);
                }
                else if (prevFolder != null)
                {
                    MailAccount owner = FindAccount(ok, prevEmail);
                    MailSession s = owner != null ? _hub.FindSession(owner.Email) : null;
                    MailFolder folder = s != null ? FindFolder(s, prevEmail, prevFolder.FullName) : null;
                    if (owner != null && folder != null)
                    {
                        SetSelectionState(false, owner, folder);
                        loaded = await ApplyFolderAsync(gen, owner, folder, true);
                    }
                }

                if (!loaded)
                {
                    if (ok.Count > 1) { SetSelectionState(true, null, null); loaded = await ApplyAggregateAsync(gen, true); }
                    else
                    {
                        MailAccount first = ok[0];
                        MailSession s = _hub.FindSession(first.Email);
                        MailFolder inbox = s != null ? (s.Inbox ?? (s.Folders.Count > 0 ? s.Folders[0] : null)) : null;
                        if (inbox != null) { SetSelectionState(false, first, inbox); loaded = await ApplyFolderAsync(gen, first, inbox, true); }
                    }
                }
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }

            if (gen != _loadGeneration) return;
            _needsReload = !loaded;
            IsBusy = false;
            RaiseDerived();
        }

        private static MailAccount FindAccount(IList<MailAccount> accounts, string email)
        {
            for (int i = 0; i < accounts.Count; i++)
            {
                if (string.Equals(accounts[i].Email, email, StringComparison.OrdinalIgnoreCase)) return accounts[i];
            }
            return null;
        }

        private static MailFolder FindFolder(MailSession session, string email, string fullName)
        {
            if (session == null || string.IsNullOrEmpty(fullName)) return null;
            for (int i = 0; i < session.Folders.Count; i++)
            {
                if (string.Equals(session.Folders[i].FullName, fullName, StringComparison.OrdinalIgnoreCase)) return session.Folders[i];
            }
            return null;
        }

        /// <summary>Makes the selection state (and the bound title) match the view that is about to be loaded.</summary>
        private void SetSelectionState(bool aggregate, MailAccount account, MailFolder folder)
        {
            _isAggregate = aggregate;
            _selectedAccountEmail = account != null ? (account.Email ?? string.Empty) : string.Empty;
            _selectedFolder = folder;
            _folderTitle = aggregate ? "聚合收件箱" : (folder != null ? folder.DisplayName : "收件箱");
            OnPropertyChanged("FolderTitle");
            OnPropertyChanged("SelectedFolder");
            OnPropertyChanged("SelectedAccountEmail");
            OnPropertyChanged("IsAggregateMode");
        }

        private void ResetData()
        {
            _activeAccounts.Clear();
            Messages.Clear();
            Folders.Clear();
            _isAggregate = false;
            _selectedFolder = null;
            _selectedAccountEmail = string.Empty;
            _folderTitle = "收件箱";
            OnPropertyChanged("FolderTitle");
            _emptyText = "这里还没有邮件";
            OnPropertyChanged("EmptyText");
            _hasMore = false;
            _nextOffset = 0;
            _errorMessage = string.Empty;
            OnPropertyChanged("ErrorMessage");
            _loadingText = "正在加载…";
            OnPropertyChanged("LoadingText");
            _needsReload = true;
            OnPropertyChanged("SelectedFolder");
            OnPropertyChanged("SelectedAccountEmail");
            OnPropertyChanged("IsAggregateMode");
            RaiseDerived();
        }

        private static string LabelOf(MailAccount account)
        {
            if (account == null) return string.Empty;
            string display = (account.DisplayName ?? string.Empty).Trim();
            return display.Length > 0 ? display : (account.Email ?? string.Empty);
        }

        private static string DisplayOf(MailAccount account)
        {
            if (account == null) return string.Empty;
            string display = (account.DisplayName ?? string.Empty).Trim();
            string email = (account.Email ?? string.Empty).Trim();
            return display.Length > 0 && !string.Equals(display, email, StringComparison.OrdinalIgnoreCase)
                ? (display + " · " + email)
                : email;
        }

        private void PopulatePane(IList<MailAccount> ok)
        {
            Folders.Clear();
            Folders.Add(FolderItem.CreateAggregate("聚合收件箱"));
            for (int i = 0; i < ok.Count; i++)
            {
                MailAccount account = ok[i];
                string label = LabelOf(account);
                Folders.Add(FolderItem.CreateHeader(account.Email, label));
                MailSession session = _hub.FindSession(account.Email);
                if (session == null) continue;
                for (int k = 0; k < session.Folders.Count; k++)
                {
                    Folders.Add(FolderItem.CreateFolder(account.Email, label, session.Folders[k]));
                }
            }
        }

        // ---------------------------------------------------------------------
        // Selection & loading
        // ---------------------------------------------------------------------

        public async Task SelectAggregateAsync()
        {
            if (IsBusy || _activeAccounts.Count == 0) return;
            int gen = ++_loadGeneration;
            SetSelectionState(true, null, null);
            Messages.Clear();
            _hasMore = false;
            _nextOffset = 0;
            ErrorMessage = string.Empty;
            EmptyText = string.Empty;
            IsBusy = true;
            LoadingText = "正在加载聚合收件箱…";
            try
            {
                await ApplyAggregateAsync(gen, true);
                if (gen == _loadGeneration) _needsReload = false;
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }
            finally
            {
                if (gen == _loadGeneration) { IsBusy = false; RaiseDerived(); }
            }
        }

        public async Task SelectFolderAsync(string accountEmail, MailFolder folder)
        {
            if (folder == null) throw new ArgumentNullException("folder");
            if (IsBusy) return;
            MailAccount account = FindAccount(_activeAccounts, accountEmail);
            if (account == null) return;
            int gen = ++_loadGeneration;
            SetSelectionState(false, account, folder);
            Messages.Clear();
            _hasMore = false;
            _nextOffset = 0;
            ErrorMessage = string.Empty;
            EmptyText = string.Empty;
            IsBusy = true;
            LoadingText = "正在加载邮件…";
            try
            {
                await ApplyFolderAsync(gen, account, folder, true);
                if (gen == _loadGeneration) _needsReload = false;
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }
            finally
            {
                if (gen == _loadGeneration) { IsBusy = false; RaiseDerived(); }
            }
        }

        /// <summary>Retries failed logins / reloads the current selection. Safe to call from the error banner.</summary>
        public async Task RefreshAsync()
        {
            if (_accounts.Count == 0 && _activeAccounts.Count == 0) return;
            if (_needsReload || _activeAccounts.Count == 0)
            {
                await LoginAndLoadAsync(new List<MailAccount>(_accounts), CancellationToken.None);
                return;
            }
            if (IsBusy) return;

            int gen = ++_loadGeneration;
            IsBusy = true;
            LoadingText = "正在刷新…";
            ErrorMessage = string.Empty;
            try
            {
                int wanted = Math.Max(PageSize, Messages.Count);
                bool stillValid;
                if (_isAggregate) stillValid = await ApplyAggregateAsync(gen, true, wanted);
                else
                {
                    MailAccount account = FindAccount(_activeAccounts, _selectedAccountEmail);
                    stillValid = account != null && _selectedFolder != null && await ApplyFolderAsync(gen, account, _selectedFolder, true, wanted);
                }
                if (gen == _loadGeneration && !stillValid) ErrorMessage = "当前视图已失效，请重新选择文件夹。";
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }
            finally
            {
                if (gen == _loadGeneration) { IsBusy = false; RaiseDerived(); }
            }
        }

        public async Task LoadMoreAsync()
        {
            if (IsBusy || !_hasMore) return;
            int gen = _loadGeneration;
            IsBusy = true;
            try
            {
                bool stillValid;
                if (_isAggregate) stillValid = await ApplyAggregateAsync(gen, false);
                else
                {
                    MailAccount account = FindAccount(_activeAccounts, _selectedAccountEmail);
                    stillValid = account != null && _selectedFolder != null && await ApplyFolderAsync(gen, account, _selectedFolder, false);
                }
                if (gen == _loadGeneration && !stillValid) HasMore = false;
            }
            catch (Exception ex)
            {
                if (gen == _loadGeneration) ErrorMessage = ErrorText.For(ex);
            }
            finally
            {
                if (gen == _loadGeneration) { IsBusy = false; RaiseDerived(); }
            }
        }

        private async Task<bool> ApplyAggregateAsync(int gen, bool replace, int count = PageSize)
        {
            var sessions = new List<MailSession>();
            for (int i = 0; i < _activeAccounts.Count; i++)
            {
                MailSession s = _hub.FindSession(_activeAccounts[i].Email);
                if (s != null && s.Account != null) sessions.Add(s);
            }
            int offset = replace ? 0 : _nextOffset;
            AggregatePage page = await AggregateInboxService.LoadAsync(sessions, _includeJunk, offset, count, CancellationToken.None);
            if (gen != _loadGeneration) return false;

            if (replace) { Messages.Clear(); _nextOffset = 0; }
            int added = 0;
            for (int i = 0; i < page.Messages.Count; i++)
            {
                AggregatedMessage msg = page.Messages[i];
                string label = LabelOf(msg.Account);
                MailListItem item = MailListItem.Create(msg.Summary, msg.Account.Email, label, msg.Folder, true);
                if (AppendIfNew(item)) added++;
            }
            _nextOffset = offset + page.Messages.Count;
            _hasMore = page.HasMore;
            if (replace) EmptyText = Messages.Count == 0 ? "聚合收件箱里还没有邮件" : string.Empty;
            if (page.Errors.Count > 0)
            {
                var parts = new List<string>();
                for (int i = 0; i < page.Errors.Count; i++)
                {
                    parts.Add(LabelOf(page.Errors[i].Account) + "：" + page.Errors[i].Error);
                }
                ErrorMessage = string.Join("\n", parts);
            }
            else if (replace)
            {
                ErrorMessage = string.Empty;
            }
            RaiseDerived();
            return true;
        }

        private async Task<bool> ApplyFolderAsync(int gen, MailAccount account, MailFolder folder, bool replace, int count = PageSize)
        {
            MailSession session = _hub.FindSession(account.Email);
            if (session == null || session.Account == null)
            {
                if (gen == _loadGeneration) ErrorMessage = "账户会话已失效，请刷新或重新登录。";
                return false;
            }
            int offset = replace ? 0 : _nextOffset;
            MailPage page = await session.LoadMessagesAsync(folder, offset, count, CancellationToken.None);
            if (gen != _loadGeneration) return false;

            if (replace) { Messages.Clear(); _nextOffset = 0; }
            string label = LabelOf(account);
            for (int i = 0; i < page.Messages.Count; i++)
            {
                MailListItem item = MailListItem.Create(page.Messages[i], account.Email, label, folder, false);
                AppendIfNew(item);
            }
            _nextOffset = offset + page.Messages.Count;
            _hasMore = page.HasMore;
            if (replace)
            {
                EmptyText = Messages.Count == 0 ? "这个文件夹里还没有邮件" : string.Empty;
                ErrorMessage = string.Empty;
            }
            RaiseDerived();
            return true;
        }

        private bool AppendIfNew(MailListItem item)
        {
            for (int i = 0; i < Messages.Count; i++)
            {
                MailListItem existing = Messages[i];
                if (existing.Uid == item.Uid &&
                    string.Equals(existing.AccountEmail ?? string.Empty, item.AccountEmail ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.Folder != null ? existing.Folder.FullName : string.Empty,
                                  item.Folder != null ? item.Folder.FullName : string.Empty, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            Messages.Add(item);
            return true;
        }

        /// <summary>Removes a message that MessagePage deleted on the server.</summary>
        public void RemoveMessageFromServer(string accountEmail, MailFolder folder, uint uid)
        {
            for (int i = Messages.Count - 1; i >= 0; i--)
            {
                MailListItem item = Messages[i];
                if (item.Uid != uid) continue;
                if (!string.Equals(item.AccountEmail ?? string.Empty, accountEmail ?? string.Empty, StringComparison.OrdinalIgnoreCase)) continue;
                if (folder != null && item.Folder != null &&
                    !string.Equals(item.Folder.FullName, folder.FullName, StringComparison.OrdinalIgnoreCase)) continue;
                Messages.RemoveAt(i);
                _nextOffset = Math.Max(0, _nextOffset - 1);
            }
            if (Messages.Count == 0) EmptyText = _isAggregate ? "聚合收件箱里还没有邮件" : "这个文件夹里还没有邮件";
            RaiseDerived();
        }
    }
}
