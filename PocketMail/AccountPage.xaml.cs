using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;
using Windows.Security.Authentication.Web;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace PocketMail
{
    /// <summary>Item shown in the provider ComboBox on AccountPage.</summary>
    public sealed class PresetChoice
    {
        public string Key { get; set; }
        public string Title { get; set; }
    }

    /// <summary>Item shown in the saved accounts list.</summary>
    public sealed class AccountChoice
    {
        public string Email { get; set; }
        public string Label { get; set; }
    }

    /// <summary>
    /// Multi-account manager and account setup page. Validates settings by performing a real IMAP login + LIST
    /// (or a Microsoft OAuth authorization code + PKCE exchange for Outlook) before saving to AccountStore.
    /// </summary>
    public sealed partial class AccountPage : Page
    {
        private const string DefaultPasswordHint = "QQ、163、126 等邮箱请填写网页版设置中生成的「授权码」，而不是邮箱登录密码。";

        private readonly List<PresetChoice> _choices = new List<PresetChoice>();
        private readonly List<AccountChoice> _saved = new List<AccountChoice>();
        private List<MailAccount> _loaded = new List<MailAccount>();
        private bool _suppressEvents = true;
        private bool _manual;
        private bool _saving;
        private bool _loading;
        private string _editingOriginalEmail;
        private string _presetHint = string.Empty;
        private int _initGeneration;

        public AccountPage()
        {
            this.InitializeComponent();
            BuildChoices();
            AccountsList.ItemsSource = _saved;
        }

        private MailHub Hub { get { return ((App)Application.Current).Hub; } }

        private void BuildChoices()
        {
            _choices.Clear();
            _choices.Add(new PresetChoice { Key = ServerPresets.AutoKey, Title = "自动识别（根据邮箱域名）" });
            IList<MailServerPreset> presets = ServerPresets.All;
            for (int i = 0; i < presets.Count; i++)
            {
                _choices.Add(new PresetChoice { Key = presets[i].Key, Title = presets[i].Title });
            }
            _choices.Add(new PresetChoice { Key = ServerPresets.CustomKey, Title = "自定义 / 其他邮箱" });

            _suppressEvents = true;
            PresetBox.ItemsSource = _choices;
            PresetBox.SelectedIndex = 0;
            _suppressEvents = false;
        }

        // ---------------------------------------------------------------------
        // Navigation / initialization (first frame is never blocked by storage)
        // ---------------------------------------------------------------------

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            _saving = false;
            SetSavingUi(false, string.Empty);
            ShowError(null);
            UpdateBackButton();

            int gen = ++_initGeneration;
            // Let the page render its first frame before touching PasswordVault / LocalSettings data.
            await Task.Delay(40);
            if (gen != _initGeneration) return;
            await ReloadAccountsAsync(gen, true);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            _initGeneration++;
        }

        private async Task ReloadAccountsAsync(int gen, bool selectFirst)
        {
            _loading = true;
            try
            {
                List<MailAccount> list;
                try { list = await AccountStore.LoadAllAsync(); }
                catch (Exception ex)
                {
                    if (gen == _initGeneration) ShowError("读取已保存的账户失败：" + ex.Message);
                    return;
                }
                if (gen != _initGeneration) return;
                _loaded = list ?? new List<MailAccount>();
                _saved.Clear();
                for (int i = 0; i < _loaded.Count; i++)
                {
                    MailAccount a = _loaded[i];
                    string display = (a.DisplayName ?? string.Empty).Trim();
                    string label = display.Length > 0 ? (display + "  <" + a.Email + ">") : a.Email;
                    if (a.UsesOAuth) label += "  [OAuth]";
                    _saved.Add(new AccountChoice { Email = a.Email, Label = label });
                }
                RefreshAccountsListUi();

                if (_loaded.Count == 0)
                {
                    ClearFormForNew();
                }
                else if (selectFirst)
                {
                    _suppressEvents = true;
                    AccountsList.SelectedIndex = 0;
                    _suppressEvents = false;
                    FillFormFromAccount(_loaded[0]);
                }
            }
            finally
            {
                _loading = false;
                UpdateBackButton();
            }
        }

        private void RefreshAccountsListUi()
        {
            bool any = _saved.Count > 0;
            SavedAccountsPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            // ListView observes the same List<T> instance; force a visual refresh.
            try { AccountsList.ItemsSource = null; AccountsList.ItemsSource = _saved; } catch { }
        }

        private MailAccount FindAccount(string email)
        {
            if (string.IsNullOrEmpty(email)) return null;
            for (int i = 0; i < _loaded.Count; i++)
            {
                if (string.Equals(_loaded[i].Email, email, StringComparison.OrdinalIgnoreCase)) return _loaded[i];
            }
            return null;
        }

        // ---------------------------------------------------------------------
        // Form fill / reset
        // ---------------------------------------------------------------------

        private void FillFormFromAccount(MailAccount account)
        {
            if (account == null) return;
            _suppressEvents = true;
            try
            {
                _editingOriginalEmail = account.Email;
                EmailBox.Text = account.Email ?? string.Empty;
                DisplayNameBox.Text = account.DisplayName ?? string.Empty;
                PasswordInput.Password = account.Password ?? string.Empty;

                string presetKey = account.PresetKey ?? ServerPresets.CustomKey;
                bool isPreset = presetKey != ServerPresets.CustomKey && presetKey != ServerPresets.AutoKey && ServerPresets.FindByKey(presetKey) != null;
                _manual = !isPreset;
                PresetBox.SelectedIndex = isPreset ? FindChoiceIndex(presetKey) : FindChoiceIndex(ServerPresets.CustomKey);
                if (PresetBox.SelectedIndex < 0) PresetBox.SelectedIndex = 0;
                ManualCheckBox.IsChecked = _manual;
                ServerPanel.Visibility = _manual ? Visibility.Visible : Visibility.Collapsed;

                ImapHostBox.Text = account.ImapHost ?? string.Empty;
                ImapPortBox.Text = account.ImapPort.ToString(CultureInfo.InvariantCulture);
                ImapSecurityBox.SelectedIndex = SecurityToIndex(account.ImapSecurity);
                SmtpHostBox.Text = account.SmtpHost ?? string.Empty;
                SmtpPortBox.Text = account.SmtpPort.ToString(CultureInfo.InvariantCulture);
                SmtpSecurityBox.SelectedIndex = SecurityToIndex(account.SmtpSecurity);
                UserNameBox.Text = account.UserName ?? string.Empty;

                OAuthCheckBox.IsChecked = account.UsesOAuth;
            }
            finally
            {
                _suppressEvents = false;
            }
            RemoveButton.Visibility = Visibility.Visible;
            SaveButton.Content = "保存并登录";
            UpdatePresetHint();
            UpdateOAuthUi();
        }

        private void ClearFormForNew()
        {
            _suppressEvents = true;
            try
            {
                _editingOriginalEmail = null;
                _manual = false;
                EmailBox.Text = string.Empty;
                DisplayNameBox.Text = string.Empty;
                PasswordInput.Password = string.Empty;
                PresetBox.SelectedIndex = 0;
                ManualCheckBox.IsChecked = false;
                ServerPanel.Visibility = Visibility.Collapsed;
                ImapHostBox.Text = string.Empty;
                ImapPortBox.Text = "993";
                ImapSecurityBox.SelectedIndex = 0;
                SmtpHostBox.Text = string.Empty;
                SmtpPortBox.Text = "465";
                SmtpSecurityBox.SelectedIndex = 0;
                UserNameBox.Text = string.Empty;
                OAuthCheckBox.IsChecked = false;
            }
            finally
            {
                _suppressEvents = false;
            }
            RemoveButton.Visibility = Visibility.Collapsed;
            SaveButton.Content = "登录并保存";
            ShowError(null);
            UpdatePresetHint();
            UpdateOAuthUi();
        }

        private int FindChoiceIndex(string key)
        {
            for (int i = 0; i < _choices.Count; i++)
            {
                if (string.Equals(_choices[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private string GetSelectedKey()
        {
            PresetChoice choice = PresetBox.SelectedItem as PresetChoice;
            return choice != null ? (choice.Key ?? ServerPresets.AutoKey) : ServerPresets.AutoKey;
        }

        private static int SecurityToIndex(MailSecurity security)
        {
            switch (security)
            {
                case MailSecurity.SslTls: return 0;
                case MailSecurity.StartTls: return 1;
                default: return 2;
            }
        }

        private static MailSecurity IndexToSecurity(int index)
        {
            switch (index)
            {
                case 0: return MailSecurity.SslTls;
                case 1: return MailSecurity.StartTls;
                default: return MailSecurity.None;
            }
        }

        private bool IsOAuthChecked()
        {
            return OAuthCheckBox.Visibility == Visibility.Visible && OAuthCheckBox.IsChecked == true;
        }

        private void UpdatePresetHint()
        {
            string key = GetSelectedKey();
            MailServerPreset preset = ServerPresets.Resolve(key, EmailBox.Text);
            _presetHint = preset != null ? (preset.Hint ?? string.Empty) : string.Empty;
            if (IsOAuthChecked())
            {
                PasswordHintText.Text = "OAuth 授权登录不需要在下方填写密码或授权码。";
            }
            else
            {
                PasswordHintText.Text = _presetHint.Length > 0 ? (_presetHint + "\n" + DefaultPasswordHint) : DefaultPasswordHint;
            }
        }

        private void UpdateOAuthUi()
        {
            string key = GetSelectedKey();
            bool supported = ServerPresets.IsMicrosoftOAuthPreset(key);
            _suppressEvents = true;
            try
            {
                OAuthCheckBox.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
                if (!supported) OAuthCheckBox.IsChecked = false;
            }
            finally
            {
                _suppressEvents = false;
            }
            bool oauth = IsOAuthChecked();
            OAuthHintText.Visibility = oauth ? Visibility.Visible : Visibility.Collapsed;
            OAuthHintText.Text = OutlookOAuthSettings.IsConfigured
                ? "OAuth 会打开 Microsoft 登录页面完成授权，不需要填写密码或应用密码。授权使用系统浏览器组件，账号密码不会经过本应用。"
                : "当前版本未内置 Microsoft 应用 ClientId：请先按 README 在 Azure 中注册应用并填写 Services\\OutlookOAuthSettings.cs 中的 ClientId；也可以取消勾选并尝试用应用密码登录。";
            PasswordInput.IsEnabled = !_saving && !oauth;
            PasswordHintText.Opacity = oauth ? 0.6 : 1.0;
            UpdatePresetHint();
        }

        private void ApplyPresetFields(string key)
        {
            if (string.Equals(key, ServerPresets.CustomKey, StringComparison.OrdinalIgnoreCase)) return;
            MailServerPreset preset = ServerPresets.Resolve(key, EmailBox.Text);
            if (preset == null) return;
            ImapHostBox.Text = preset.ImapHost ?? string.Empty;
            ImapPortBox.Text = preset.ImapPort.ToString(CultureInfo.InvariantCulture);
            ImapSecurityBox.SelectedIndex = SecurityToIndex(preset.ImapSecurity);
            SmtpHostBox.Text = preset.SmtpHost ?? string.Empty;
            SmtpPortBox.Text = preset.SmtpPort.ToString(CultureInfo.InvariantCulture);
            SmtpSecurityBox.SelectedIndex = SecurityToIndex(preset.SmtpSecurity);
        }

        // ---------------------------------------------------------------------
        // Event handlers (form)
        // ---------------------------------------------------------------------

        private void OnAccountSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || _loading || _saving) return;
            AccountChoice choice = AccountsList.SelectedItem as AccountChoice;
            if (choice == null) return;
            MailAccount account = FindAccount(choice.Email);
            if (account == null) return;
            ShowError(null);
            FillFormFromAccount(account);
        }

        private void OnAddAccountClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            _suppressEvents = true;
            AccountsList.SelectedItem = null;
            _suppressEvents = false;
            ShowError(null);
            ClearFormForNew();
            UpdateBackButton();
        }

        private void OnEmailTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents) return;
            if (string.Equals(GetSelectedKey(), ServerPresets.AutoKey, StringComparison.OrdinalIgnoreCase))
            {
                ApplyPresetFields(ServerPresets.AutoKey);
            }
            UpdatePresetHint();
        }

        private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents) return;
            string key = GetSelectedKey();
            _suppressEvents = true;
            try
            {
                if (string.Equals(key, ServerPresets.CustomKey, StringComparison.OrdinalIgnoreCase))
                {
                    _manual = true;
                    ManualCheckBox.IsChecked = true;
                    ServerPanel.Visibility = Visibility.Visible;
                }
                else
                {
                    _manual = false;
                    ManualCheckBox.IsChecked = false;
                    ServerPanel.Visibility = Visibility.Collapsed;
                    ApplyPresetFields(key);
                }
            }
            finally
            {
                _suppressEvents = false;
            }
            UpdateOAuthUi();
        }

        private void OnManualChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            _manual = ManualCheckBox.IsChecked == true;
            ServerPanel.Visibility = _manual ? Visibility.Visible : Visibility.Collapsed;
            UpdateOAuthUi();
        }

        private void OnOAuthChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            UpdateOAuthUi();
        }

        // ---------------------------------------------------------------------
        // Save / remove
        // ---------------------------------------------------------------------

        private async void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            ShowError(null);

            bool oauth = IsOAuthChecked();
            string email = (EmailBox.Text ?? string.Empty).Trim();
            if (!TextUtil.IsValidEmailAddress(email))
            {
                ShowError("请输入有效的邮箱地址。");
                return;
            }
            string password = PasswordInput.Password ?? string.Empty;
            if (!oauth && password.Length == 0)
            {
                ShowError("请输入邮箱密码或授权码。");
                return;
            }

            string key = GetSelectedKey();
            MailAccount account = new MailAccount();
            account.Email = email;
            account.DisplayName = (DisplayNameBox.Text ?? string.Empty).Trim();
            account.AuthMode = MailAccount.AuthModePassword;
            account.OAuthTenant = OutlookOAuthSettings.Tenant;

            if (_manual)
            {
                string imapHost = (ImapHostBox.Text ?? string.Empty).Trim();
                string smtpHost = (SmtpHostBox.Text ?? string.Empty).Trim();
                int imapPort;
                int smtpPort;
                if (imapHost.Length == 0 || smtpHost.Length == 0)
                {
                    ShowError("手动配置时请填写 IMAP 和 SMTP 服务器地址。");
                    return;
                }
                if (!int.TryParse((ImapPortBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out imapPort) || imapPort < 1 || imapPort > 65535 ||
                    !int.TryParse((SmtpPortBox.Text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out smtpPort) || smtpPort < 1 || smtpPort > 65535)
                {
                    ShowError("端口必须是 1–65535 之间的数字。");
                    return;
                }
                account.ImapHost = imapHost;
                account.ImapPort = imapPort;
                account.ImapSecurity = IndexToSecurity(ImapSecurityBox.SelectedIndex);
                account.SmtpHost = smtpHost;
                account.SmtpPort = smtpPort;
                account.SmtpSecurity = IndexToSecurity(SmtpSecurityBox.SelectedIndex);
                account.UserName = (UserNameBox.Text ?? string.Empty).Trim();
                account.PresetKey = ServerPresets.CustomKey;
            }
            else
            {
                MailServerPreset preset = ServerPresets.Resolve(key, email);
                if (preset == null || string.IsNullOrEmpty(preset.ImapHost) || string.IsNullOrEmpty(preset.SmtpHost))
                {
                    ShowError("无法识别该邮箱的服务器设置，请手动配置服务器。");
                    return;
                }
                account.ImapHost = preset.ImapHost;
                account.ImapPort = preset.ImapPort;
                account.ImapSecurity = preset.ImapSecurity;
                account.SmtpHost = preset.SmtpHost;
                account.SmtpPort = preset.SmtpPort;
                account.SmtpSecurity = preset.SmtpSecurity;
                account.UserName = string.Empty;
                account.PresetKey = preset.Key;
            }

            if (oauth)
            {
                if (!ServerPresets.IsMicrosoftOAuthPreset(account.PresetKey))
                {
                    ShowError("OAuth 授权登录目前仅支持 Outlook / Hotmail 与 Office 365 / Microsoft 365 预设。");
                    return;
                }
                if (!OutlookOAuthSettings.IsConfigured)
                {
                    ShowError("尚未配置 Microsoft 应用 ClientId，无法使用 OAuth。请先按 README 在 Azure 注册应用，并将 ClientId 填入 Services\\OutlookOAuthSettings.cs；也可以取消勾选 OAuth，改用应用密码登录。");
                    return;
                }
                account.AuthMode = MailAccount.AuthModeOAuth;
                account.OAuthClientId = OutlookOAuthSettings.ClientId;
                account.OAuthTenant = OutlookOAuthSettings.Tenant;

                SetSavingUi(true, "正在打开 Microsoft 登录页面…");
                try
                {
                    OAuthTokenResult token = await AuthorizeOutlookAsync(account);
                    account.AccessToken = token.AccessToken;
                    account.RefreshToken = token.RefreshToken;
                    account.TokenExpiresAtUtc = token.ExpiresAtUtc;
                    ProgressText.Text = "正在登录邮箱…";
                    await Hub.LoginAsync(account, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    SetSavingUi(false, string.Empty);
                    ShowError(ErrorText.For(ex));
                    return;
                }
            }
            else
            {
                account.Password = password;
                SetSavingUi(true, "正在登录邮箱…");
                try
                {
                    await Hub.LoginAsync(account, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    SetSavingUi(false, string.Empty);
                    ShowError(ErrorText.For(ex));
                    return;
                }
            }

            // Login succeeded: persist and, for an edited account whose address changed, remove the old entry.
            try
            {
                string oldEmail = _editingOriginalEmail;
                await AccountStore.SaveAsync(account);
                if (!string.IsNullOrEmpty(oldEmail) && !string.Equals(oldEmail, account.Email, StringComparison.OrdinalIgnoreCase))
                {
                    try { await Hub.RemoveAsync(oldEmail, CancellationToken.None); } catch { }
                    await AccountStore.RemoveAsync(oldEmail);
                }
            }
            catch (Exception ex)
            {
                SetSavingUi(false, string.Empty);
                ShowError("账户已验证，但保存到本地失败：" + ErrorText.For(ex));
                return;
            }

            SetSavingUi(false, string.Empty);
            LeavePage();
        }

        private async Task<OAuthTokenResult> AuthorizeOutlookAsync(MailAccount account)
        {
            OAuthConfig config = account.ToOAuthConfig();
            string verifier = OAuth2.CreateCodeVerifier();
            string challenge = OAuth2.ComputeCodeChallenge(verifier);
            string state = OAuth2.CreateState();
            string url = OAuth2.BuildAuthorizeUrl(config, state, challenge, account.Email);

            WebAuthenticationResult result = await WebAuthenticationBroker.AuthenticateAsync(
                WebAuthenticationOptions.None,
                new Uri(url),
                new Uri(config.EffectiveRedirectUri));

            if (result.ResponseStatus == WebAuthenticationStatus.UserCancel)
                throw new MailAuthenticationException("已取消 Microsoft 登录授权。");
            if (result.ResponseStatus != WebAuthenticationStatus.Success)
                throw new MailAuthenticationException("Microsoft 登录授权失败：" + result.ResponseStatus.ToString());

            string code;
            string error;
            if (!OAuth2.TryParseAuthorizationCode(result.ResponseData, state, out code, out error))
                throw new MailAuthenticationException(string.IsNullOrEmpty(error) ? "Microsoft 登录未返回授权码。" : error);

            using (var oauth = new OAuthClient())
            {
                return await oauth.ExchangeCodeAsync(config, code, verifier, CancellationToken.None);
            }
        }

        private async void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            string email = _editingOriginalEmail;
            if (string.IsNullOrEmpty(email))
            {
                AccountChoice choice = AccountsList.SelectedItem as AccountChoice;
                if (choice != null) email = choice.Email;
            }
            if (string.IsNullOrEmpty(email)) return;

            var dialog = new ContentDialog
            {
                Title = "移除账户",
                Content = "确定要移除账户 " + email + " 吗？本地保存的密码和登录令牌也会一并删除。",
                PrimaryButtonText = "移除",
                SecondaryButtonText = "取消"
            };
            ContentDialogResult confirm = await dialog.ShowAsync();
            if (confirm != ContentDialogResult.Primary) return;

            ShowError(null);
            SetSavingUi(true, "正在移除账户…");
            try
            {
                try { await Hub.RemoveAsync(email, CancellationToken.None); } catch { }
                await AccountStore.RemoveAsync(email);
                _editingOriginalEmail = null;
            }
            catch (Exception ex)
            {
                SetSavingUi(false, string.Empty);
                ShowError("移除账户失败：" + ErrorText.For(ex));
                return;
            }
            SetSavingUi(false, string.Empty);

            int gen = _initGeneration;
            await ReloadAccountsAsync(gen, true);
            UpdateBackButton();
        }

        // ---------------------------------------------------------------------
        // UI state helpers
        // ---------------------------------------------------------------------

        private void SetSavingUi(bool saving, string progressText)
        {
            _saving = saving;
            ProgressPanel.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;
            SaveProgressRing.IsActive = saving;
            ProgressText.Text = progressText ?? string.Empty;
            SaveButton.IsEnabled = !saving;
            RemoveButton.IsEnabled = !saving;
            AccountsList.IsEnabled = !saving;
            AddAccountButton.IsEnabled = !saving;
            EmailBox.IsEnabled = !saving;
            DisplayNameBox.IsEnabled = !saving;
            PresetBox.IsEnabled = !saving;
            ManualCheckBox.IsEnabled = !saving;
            OAuthCheckBox.IsEnabled = !saving;
            ImapHostBox.IsEnabled = !saving;
            ImapPortBox.IsEnabled = !saving;
            ImapSecurityBox.IsEnabled = !saving;
            SmtpHostBox.IsEnabled = !saving;
            SmtpPortBox.IsEnabled = !saving;
            SmtpSecurityBox.IsEnabled = !saving;
            UserNameBox.IsEnabled = !saving;
            PasswordInput.IsEnabled = !saving && !IsOAuthChecked();
        }

        private void ShowError(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                ErrorTextBlock.Text = string.Empty;
                ErrorPanel.Visibility = Visibility.Collapsed;
                return;
            }
            ErrorTextBlock.Text = message;
            ErrorPanel.Visibility = Visibility.Visible;
            try { FormScroll.ChangeView(null, 0, null); } catch { }
        }

        private bool CanLeavePage()
        {
            return Hub.HasSessions || AccountStore.HasAccounts;
        }

        private void UpdateBackButton()
        {
            BackButton.Visibility = CanLeavePage() ? Visibility.Visible : Visibility.Collapsed;
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility =
                CanLeavePage() ? AppViewBackButtonVisibility.Visible : AppViewBackButtonVisibility.Collapsed;
        }

        private void LeavePage()
        {
            if (!CanLeavePage()) return;
            if (Frame.CanGoBack)
            {
                Frame.GoBack();
            }
            else
            {
                Frame.Navigate(typeof(MainPage));
                Frame.BackStack.Clear();
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            LeavePage();
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (_saving) { e.Handled = true; return; }
            if (CanLeavePage())
            {
                e.Handled = true;
                LeavePage();
            }
        }
    }
}
