using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;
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

    /// <summary>
    /// Account setup / edit page. Validates the entered settings by performing a real IMAP login + LIST
    /// before saving the account to <see cref="AccountStore"/>.
    /// </summary>
    public sealed partial class AccountPage : Page
    {
        private readonly List<PresetChoice> _choices = new List<PresetChoice>();
        private bool _suppressEvents = true;
        private bool _manual;
        private bool _saving;

        public AccountPage()
        {
            this.InitializeComponent();
            BuildChoices();
        }

        private MailSession Session { get { return ((App)Application.Current).Session; } }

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

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager nav = SystemNavigationManager.GetForCurrentView();
            nav.BackRequested += OnBackRequested;
            nav.AppViewBackButtonVisibility = CanLeavePage() ? AppViewBackButtonVisibility.Visible : AppViewBackButtonVisibility.Collapsed;

            _saving = false;
            ErrorPanel.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Collapsed;
            SaveProgressRing.IsActive = false;
            SaveButton.IsEnabled = true;
            SaveButton.Content = "登录并保存";
            BackButton.Visibility = CanLeavePage() ? Visibility.Visible : Visibility.Collapsed;
            RemoveButton.IsEnabled = true;

            MailAccount existing = AccountStore.Load();
            _suppressEvents = true;
            try
            {
                if (existing != null && !string.IsNullOrEmpty(existing.Email))
                {
                    EmailBox.Text = existing.Email;
                    DisplayNameBox.Text = existing.DisplayName ?? string.Empty;
                    PasswordInput.Password = existing.Password ?? string.Empty;
                    UserNameBox.Text = existing.UserName ?? string.Empty;
                    ImapHostBox.Text = existing.ImapHost ?? string.Empty;
                    SmtpHostBox.Text = existing.SmtpHost ?? string.Empty;
                    ImapPortBox.Text = existing.ImapPort.ToString(CultureInfo.InvariantCulture);
                    SmtpPortBox.Text = existing.SmtpPort.ToString(CultureInfo.InvariantCulture);
                    ImapSecurityBox.SelectedIndex = SecurityToIndex(existing.ImapSecurity);
                    SmtpSecurityBox.SelectedIndex = SecurityToIndex(existing.SmtpSecurity);

                    _manual = !string.Equals(existing.PresetKey, ServerPresets.AutoKey, StringComparison.OrdinalIgnoreCase) &&
                              ServerPresets.FindByKey(existing.PresetKey) == null;
                    ManualCheckBox.IsChecked = _manual;
                    ServerPanel.Visibility = _manual ? Visibility.Visible : Visibility.Collapsed;
                    PresetBox.SelectedIndex = FindChoiceIndex(_manual ? ServerPresets.CustomKey : existing.PresetKey);
                    RemoveButton.Visibility = Visibility.Visible;
                    UpdateHint(_manual ? ServerPresets.CustomKey : GetSelectedKey(), existing.Email);
                }
                else
                {
                    EmailBox.Text = string.Empty;
                    DisplayNameBox.Text = string.Empty;
                    PasswordInput.Password = string.Empty;
                    UserNameBox.Text = string.Empty;
                    ImapHostBox.Text = string.Empty;
                    SmtpHostBox.Text = string.Empty;
                    ImapPortBox.Text = string.Empty;
                    SmtpPortBox.Text = string.Empty;
                    ImapSecurityBox.SelectedIndex = 0;
                    SmtpSecurityBox.SelectedIndex = 0;
                    _manual = false;
                    ManualCheckBox.IsChecked = false;
                    ServerPanel.Visibility = Visibility.Collapsed;
                    PresetBox.SelectedIndex = 0;
                    RemoveButton.Visibility = Visibility.Collapsed;
                    PasswordHintText.Text = "QQ、163、126 等邮箱请填写网页版设置中生成的「授权码」，而不是邮箱登录密码。";
                }
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
        }

        // ---------------------------------------------------------------------
        // Preset / manual configuration
        // ---------------------------------------------------------------------

        private string GetSelectedKey()
        {
            PresetChoice choice = PresetBox.SelectedItem as PresetChoice;
            return choice != null && !string.IsNullOrEmpty(choice.Key) ? choice.Key : ServerPresets.AutoKey;
        }

        private int FindChoiceIndex(string key)
        {
            for (int i = 0; i < _choices.Count; i++)
            {
                if (string.Equals(_choices[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return 0;
        }

        private static int SecurityToIndex(MailSecurity security)
        {
            if (security == MailSecurity.StartTls) return 1;
            if (security == MailSecurity.None) return 2;
            return 0;
        }

        private static MailSecurity IndexToSecurity(int index)
        {
            if (index == 1) return MailSecurity.StartTls;
            if (index == 2) return MailSecurity.None;
            return MailSecurity.SslTls;
        }

        private void UpdateHint(string key, string email)
        {
            MailServerPreset preset = ServerPresets.Resolve(key, email);
            if (preset != null && !string.IsNullOrEmpty(preset.Hint)) PasswordHintText.Text = preset.Hint;
        }

        private void ApplyPresetFields(string key)
        {
            MailServerPreset preset = ServerPresets.Resolve(key, EmailBox.Text);
            if (preset == null) return;
            ImapHostBox.Text = preset.ImapHost ?? string.Empty;
            ImapPortBox.Text = preset.ImapPort.ToString(CultureInfo.InvariantCulture);
            ImapSecurityBox.SelectedIndex = SecurityToIndex(preset.ImapSecurity);
            SmtpHostBox.Text = preset.SmtpHost ?? string.Empty;
            SmtpPortBox.Text = preset.SmtpPort.ToString(CultureInfo.InvariantCulture);
            SmtpSecurityBox.SelectedIndex = SecurityToIndex(preset.SmtpSecurity);
            if (!string.IsNullOrEmpty(preset.Hint)) PasswordHintText.Text = preset.Hint;
        }

        private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents) return;
            string key = GetSelectedKey();
            if (key == ServerPresets.CustomKey)
            {
                _manual = true;
                _suppressEvents = true;
                ManualCheckBox.IsChecked = true;
                _suppressEvents = false;
                ServerPanel.Visibility = Visibility.Visible;
                UpdateHint(key, EmailBox.Text);
                return;
            }

            _manual = false;
            _suppressEvents = true;
            ManualCheckBox.IsChecked = false;
            _suppressEvents = false;
            ServerPanel.Visibility = Visibility.Collapsed;
            ApplyPresetFields(key);
        }

        private void OnManualChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            _manual = ManualCheckBox.IsChecked == true;
            ServerPanel.Visibility = _manual ? Visibility.Visible : Visibility.Collapsed;
            if (_manual)
            {
                UpdateHint(ServerPresets.CustomKey, EmailBox.Text);
            }
            else
            {
                string key = GetSelectedKey();
                if (key == ServerPresets.CustomKey)
                {
                    _suppressEvents = true;
                    PresetBox.SelectedIndex = 0;
                    _suppressEvents = false;
                    key = ServerPresets.AutoKey;
                }
                ApplyPresetFields(key);
            }
        }

        private void OnEmailTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents || _manual) return;
            string key = GetSelectedKey();
            if (key == ServerPresets.AutoKey) ApplyPresetFields(key);
            else UpdateHint(key, EmailBox.Text);
        }

        // ---------------------------------------------------------------------
        // Save / remove / navigation
        // ---------------------------------------------------------------------

        private async void OnSaveClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            HideError();

            string email = (EmailBox.Text ?? string.Empty).Trim();
            if (!TextUtil.IsValidEmailAddress(email))
            {
                ShowError("请输入有效的邮箱地址，例如 name@example.com。");
                return;
            }
            string password = PasswordInput.Password ?? string.Empty;
            if (password.Length == 0)
            {
                ShowError("请输入邮箱密码或授权码。");
                return;
            }

            var account = new MailAccount();
            account.Email = email;
            account.DisplayName = (DisplayNameBox.Text ?? string.Empty).Trim();
            account.Password = password;

            if (_manual)
            {
                string imapHost = (ImapHostBox.Text ?? string.Empty).Trim();
                string smtpHost = (SmtpHostBox.Text ?? string.Empty).Trim();
                if (imapHost.Length == 0 || smtpHost.Length == 0)
                {
                    ShowError("请填写 IMAP 和 SMTP 服务器地址，或取消勾选「手动配置服务器」。");
                    return;
                }
                int imapPort;
                int smtpPort;
                if (!int.TryParse((ImapPortBox.Text ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out imapPort) ||
                    imapPort < 1 || imapPort > 65535)
                {
                    ShowError("IMAP 端口无效，请输入 1–65535 之间的数字（SSL/TLS 通常为 993）。");
                    return;
                }
                if (!int.TryParse((SmtpPortBox.Text ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out smtpPort) ||
                    smtpPort < 1 || smtpPort > 65535)
                {
                    ShowError("SMTP 端口无效，请输入 1–65535 之间的数字（SSL/TLS 通常为 465，STARTTLS 通常为 587）。");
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
                MailServerPreset preset = ServerPresets.Resolve(GetSelectedKey(), email);
                if (preset == null)
                {
                    ShowError("无法确定服务器设置，请选择邮箱服务商或勾选「手动配置服务器」。");
                    return;
                }
                account.ImapHost = preset.ImapHost;
                account.ImapPort = preset.ImapPort;
                account.ImapSecurity = preset.ImapSecurity;
                account.SmtpHost = preset.SmtpHost;
                account.SmtpPort = preset.SmtpPort;
                account.SmtpSecurity = preset.SmtpSecurity;
                account.UserName = string.Empty; // use the e-mail address as login name
                account.PresetKey = preset.Key;
            }

            SetSaving(true, "正在连接邮箱服务器并验证账户…");
            try
            {
                // LoginAsync opens a new IMAP connection and lists folders; the old session stays intact on failure.
                await Session.LoginAsync(account, CancellationToken.None);
                AccountStore.Save(account);
                SetSaving(false, string.Empty);
                LeavePage();
            }
            catch (Exception ex)
            {
                SetSaving(false, string.Empty);
                ShowError(ErrorText.For(ex));
            }
        }

        private async void OnRemoveClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            var dialog = new ContentDialog();
            dialog.Title = "移除账户";
            dialog.Content = "移除后将清除本机保存的邮箱账户、密码（授权码）和服务器配置，需要重新填写才能收发邮件。";
            dialog.PrimaryButtonText = "移除";
            dialog.SecondaryButtonText = "取消";

            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            catch { return; }
            if (result != ContentDialogResult.Primary) return;

            AccountStore.Clear();
            Session.Logout();
            App.PendingDeletedUid = null;
            App.PendingDeletedFolder = null;
            App.PendingListRefresh = false;

            _suppressEvents = true;
            try
            {
                EmailBox.Text = string.Empty;
                DisplayNameBox.Text = string.Empty;
                PasswordInput.Password = string.Empty;
                UserNameBox.Text = string.Empty;
                ImapHostBox.Text = string.Empty;
                SmtpHostBox.Text = string.Empty;
                ImapPortBox.Text = string.Empty;
                SmtpPortBox.Text = string.Empty;
                ImapSecurityBox.SelectedIndex = 0;
                SmtpSecurityBox.SelectedIndex = 0;
                PresetBox.SelectedIndex = 0;
                ManualCheckBox.IsChecked = false;
                _manual = false;
                ServerPanel.Visibility = Visibility.Collapsed;
            }
            finally
            {
                _suppressEvents = false;
            }
            PasswordHintText.Text = "QQ、163、126 等邮箱请填写网页版设置中生成的「授权码」，而不是邮箱登录密码。";
            RemoveButton.Visibility = Visibility.Collapsed;
            BackButton.Visibility = Visibility.Collapsed;
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
            HideError();
        }

        private bool CanLeavePage()
        {
            return Session.Account != null || AccountStore.HasAccount;
        }

        private void LeavePage()
        {
            if (Frame.CanGoBack) Frame.GoBack();
            else Frame.Navigate(typeof(MainPage));
            try { if (Frame.CanGoBack) Frame.BackStack.Clear(); } catch { }
        }

        private void SetSaving(bool saving, string text)
        {
            _saving = saving;
            ProgressPanel.Visibility = saving ? Visibility.Visible : Visibility.Collapsed;
            ProgressText.Text = text ?? string.Empty;
            SaveProgressRing.IsActive = saving;
            SaveButton.IsEnabled = !saving;
            SaveButton.Content = saving ? "正在验证…" : "登录并保存";
            BackButton.IsEnabled = !saving;
            RemoveButton.IsEnabled = !saving;
            EmailBox.IsEnabled = !saving;
            DisplayNameBox.IsEnabled = !saving;
            PasswordInput.IsEnabled = !saving;
            PresetBox.IsEnabled = !saving;
            ManualCheckBox.IsEnabled = !saving;
            ImapHostBox.IsEnabled = !saving;
            ImapPortBox.IsEnabled = !saving;
            ImapSecurityBox.IsEnabled = !saving;
            SmtpHostBox.IsEnabled = !saving;
            SmtpPortBox.IsEnabled = !saving;
            SmtpSecurityBox.IsEnabled = !saving;
            UserNameBox.IsEnabled = !saving;
        }

        private void ShowError(string message)
        {
            ErrorTextBlock.Text = message ?? string.Empty;
            ErrorPanel.Visibility = Visibility.Visible;
            try { FormScroll.ChangeView(null, 0, null); } catch { }
        }

        private void HideError()
        {
            ErrorPanel.Visibility = Visibility.Collapsed;
            ErrorTextBlock.Text = string.Empty;
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            if (_saving) return;
            if (CanLeavePage()) LeavePage();
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (_saving)
            {
                e.Handled = true;
                return;
            }
            if (CanLeavePage() && Frame.CanGoBack)
            {
                e.Handled = true;
                LeavePage();
            }
        }
    }
}
