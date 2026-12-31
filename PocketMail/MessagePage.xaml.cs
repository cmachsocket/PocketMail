using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace PocketMail
{
    /// <summary>Reads one message, renders its HTML/text body in a WebView and offers reply/forward/delete/flag actions.</summary>
    public sealed partial class MessagePage : Page
    {
        private const int MaxHtmlLength = 1500000; // NavigateToString has a size limit; huge mails fall back to text.

        private MailListItem _item;
        private MailFolder _folder;
        private MimeMessage _message;
        private bool _loading;
        private string _accountEmail;
        private MailSession _session;

        public MessagePage()
        {
            this.InitializeComponent();
        }

        private MailHub Hub { get { return ((App)Application.Current).Hub; } }

        private async Task<MailSession> EnsureSessionAsync()
        {
            if (_session != null && _session.Account != null &&
                (string.IsNullOrEmpty(_accountEmail) || string.Equals(_session.Account.Email, _accountEmail, StringComparison.OrdinalIgnoreCase)))
                return _session;

            string wanted = _accountEmail;
            if (string.IsNullOrEmpty(wanted)) wanted = _item != null ? _item.AccountEmail : null;
            MailAccount target = null;
            try
            {
                List<MailAccount> accounts = await AccountStore.LoadAllAsync();
                for (int i = 0; i < accounts.Count; i++)
                {
                    if (!string.IsNullOrEmpty(wanted) && string.Equals(accounts[i].Email, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        target = accounts[i];
                        break;
                    }
                }
                if (target == null && string.IsNullOrEmpty(wanted) && accounts.Count > 0) target = accounts[0];
            }
            catch { }
            if (target == null) throw new MailConnectionException("尚未登录邮箱账户，无法读取这封邮件。");

            _accountEmail = target.Email;
            MailSession session = Hub.FindSession(target.Email);
            if (session != null && session.Account != null && session.IsSameAccount(target))
            {
                _session = session;
                return _session;
            }
            _session = await Hub.LoginAsync(target, CancellationToken.None);
            return _session;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager nav = SystemNavigationManager.GetForCurrentView();
            nav.BackRequested += OnBackRequested;
            nav.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Visible;

            MessagePageArgs args = e.Parameter as MessagePageArgs;
            if (args == null || args.Item == null || args.Folder == null)
            {
                GoBack();
                return;
            }

            _item = args.Item;
            _folder = args.Folder;
            _accountEmail = !string.IsNullOrEmpty(args.AccountEmail) ? args.AccountEmail : (_item.AccountEmail ?? string.Empty);
            if (!string.IsNullOrEmpty(_accountEmail))
            {
                MailSession existing = Hub.FindSession(_accountEmail);
                if (existing != null && existing.Account != null) _session = existing;
            }

            // Fill what we already know from the list (shown while the full message downloads).
            SubjectText.Text = string.IsNullOrEmpty(_item.Subject) ? "(无主题)" : _item.Subject;
            SenderNameText.Text = _item.SenderName;
            SenderAddressText.Text = _item.SenderAddress;
            AvatarText.Text = _item.Initial;
            DateText.Text = _item.FullDateText;
            RecipientsText.Text = string.Empty;
            UpdateStarGlyph();

            await LoadMessageAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager nav = SystemNavigationManager.GetForCurrentView();
            nav.BackRequested -= OnBackRequested;
            nav.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
        }

        private async Task LoadMessageAsync()
        {
            if (_item == null || _folder == null || _loading) return;
            _loading = true;
            _message = null;
            ErrorPanel.Visibility = Visibility.Collapsed;
            ContentPanel.Visibility = Visibility.Collapsed;
            LoadingPanel.Visibility = Visibility.Visible;
            LoadingRing.IsActive = true;
            BusyBar.Visibility = Visibility.Visible;
            SetActionsEnabled(false);
            StarButton.IsEnabled = false;

            try
            {
                MailSession session = await EnsureSessionAsync();
                MimeMessage message = await session.GetMessageAsync(_folder, _item.Uid, CancellationToken.None);
                _message = message;
                ApplyMessage(message);
                ContentPanel.Visibility = Visibility.Visible;
                SetActionsEnabled(true);
                StarButton.IsEnabled = true;
                UpdateStarGlyph();

                if (!_item.IsRead)
                {
                    // Mark as read optimistically; a failure here must not disturb reading the mail.
                    _item.IsRead = true;
                    try { await session.SetSeenAsync(_folder, _item.Uid, true, CancellationToken.None); }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                ErrorTextBlock.Text = ErrorText.For(ex);
                ErrorPanel.Visibility = Visibility.Visible;
            }
            finally
            {
                _loading = false;
                LoadingRing.IsActive = false;
                LoadingPanel.Visibility = Visibility.Collapsed;
                BusyBar.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyMessage(MimeMessage message)
        {
            SubjectText.Text = string.IsNullOrEmpty(message.Subject) ? "(无主题)" : message.Subject;

            if (message.From.Count > 0)
            {
                MailAddressInfo from = message.From[0];
                string name = string.IsNullOrEmpty(from.DisplayName) ? from.Address : from.DisplayName;
                SenderNameText.Text = name;
                SenderAddressText.Text = string.IsNullOrEmpty(from.DisplayName) ? string.Empty : from.Address;
                AvatarText.Text = UiFormat.InitialOf(name);
            }

            DateTimeOffset date = message.Date != DateTimeOffset.MinValue ? message.Date : _item.Date;
            if (date != DateTimeOffset.MinValue) DateText.Text = date.ToLocalTime().ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture);

            string recipients = "收件人：" + UiFormat.JoinAddresses(message.To);
            if (message.Cc.Count > 0) recipients += "；抄送：" + UiFormat.JoinAddresses(message.Cc);
            RecipientsText.Text = recipients;

            BuildAttachments(message);
            RenderBody(message);
        }

        private void RenderBody(MimeMessage message)
        {
            string html;
            if (!string.IsNullOrEmpty(message.HtmlBody))
            {
                if (message.HtmlBody.Length > MaxHtmlLength)
                {
                    string fallback = !string.IsNullOrEmpty(message.TextBody) ? message.TextBody : TextUtil.HtmlToText(message.HtmlBody);
                    html = TextUtil.BuildTextHtml(fallback);
                }
                else
                {
                    html = TextUtil.WrapHtmlForDisplay(message.HtmlBody);
                }
            }
            else
            {
                html = TextUtil.BuildTextHtml(message.TextBody ?? string.Empty);
            }
            BodyWebView.NavigateToString(html);
        }

        private void BuildAttachments(MimeMessage message)
        {
            AttachmentPanel.Children.Clear();
            if (message.Attachments == null || message.Attachments.Count == 0)
            {
                AttachmentSection.Visibility = Visibility.Collapsed;
                return;
            }

            AttachmentSection.Visibility = Visibility.Visible;
            for (int i = 0; i < message.Attachments.Count; i++)
            {
                MimeAttachment attachment = message.Attachments[i];
                if (attachment == null) continue;

                var button = new Button();
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Background = new SolidColorBrush(Colors.Transparent);
                button.BorderThickness = new Thickness(0);
                button.Padding = new Thickness(6, 6, 6, 6);
                button.Margin = new Thickness(0, 1, 0, 1);
                button.Tag = attachment;

                var panel = new StackPanel();
                panel.Orientation = Orientation.Horizontal;

                var icon = new FontIcon();
                icon.Glyph = "\uE723";
                icon.FontSize = 15;
                panel.Children.Add(icon);

                var text = new TextBlock();
                text.Text = (string.IsNullOrEmpty(attachment.FileName) ? "附件" : attachment.FileName) + "  (" + UiFormat.FileSize(attachment.Size) + ")";
                text.Margin = new Thickness(8, 0, 0, 0);
                text.VerticalAlignment = VerticalAlignment.Center;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.TextWrapping = TextWrapping.NoWrap;
                panel.Children.Add(text);

                button.Content = panel;
                button.Click += OnAttachmentClick;
                AttachmentPanel.Children.Add(button);
            }
        }

        private void UpdateStarGlyph()
        {
            if (_item == null) return;
            StarGlyph.Glyph = _item.IsFlagged ? "\uE735" : "\uE734";
        }

        private void SetActionsEnabled(bool enabled)
        {
            ReplyButton.IsEnabled = enabled;
            ReplyAllButton.IsEnabled = enabled;
            ForwardButton.IsEnabled = enabled;
            DeleteButton.IsEnabled = enabled;
        }

        private void GoBack()
        {
            if (Frame.CanGoBack) Frame.GoBack();
            else Frame.Navigate(typeof(MainPage));
        }

        private async Task ShowDialogAsync(string message, string title)
        {
            var dialog = new ContentDialog();
            dialog.Title = title;
            dialog.Content = message;
            // Windows 10 SDK 14393 (VS2015) does not expose ContentDialog.CloseButtonText yet;
            // PrimaryButtonText / SecondaryButtonText are available since the first UWP SDK.
            dialog.PrimaryButtonText = "确定";
            try { await dialog.ShowAsync(); } catch { }
        }

        // ---------------------------------------------------------------------
        // Event handlers
        // ---------------------------------------------------------------------

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            GoBack();
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (Frame.CanGoBack)
            {
                e.Handled = true;
                Frame.GoBack();
            }
        }

        private async void OnRetryClick(object sender, RoutedEventArgs e)
        {
            await LoadMessageAsync();
        }

        private async void OnAttachmentClick(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            MimeAttachment attachment = button != null ? button.Tag as MimeAttachment : null;
            if (attachment == null || attachment.Data == null) return;

            try
            {
                string safeName = UiFormat.SafeFileName(attachment.FileName, "附件");
                string extension = UiFormat.GetExtension(safeName);
                string baseName = System.IO.Path.GetFileNameWithoutExtension(safeName);
                if (string.IsNullOrEmpty(baseName)) baseName = "附件";

                var picker = new FileSavePicker();
                picker.SuggestedStartLocation = PickerLocationId.Downloads;
                picker.SuggestedFileName = baseName;
                picker.FileTypeChoices.Add("文件", new List<string> { extension });

                StorageFile file = await picker.PickSaveFileAsync();
                if (file == null) return; // cancelled

                await FileIO.WriteBytesAsync(file, attachment.Data);
                await ShowDialogAsync("附件已保存为：" + file.Name, "保存附件");
            }
            catch (Exception ex)
            {
                await ShowDialogAsync("保存附件失败：" + ex.Message, "保存附件");
            }
        }

        private async void OnStarClick(object sender, RoutedEventArgs e)
        {
            if (_item == null || _loading) return;
            bool target = !_item.IsFlagged;
            StarButton.IsEnabled = false;
            try
            {
                MailSession session = await EnsureSessionAsync();
                await session.SetFlaggedAsync(_folder, _item.Uid, target, CancellationToken.None);
                _item.IsFlagged = target;
                UpdateStarGlyph();
            }
            catch (Exception ex)
            {
                await ShowDialogAsync("标记邮件失败：" + ErrorText.For(ex), "星标");
            }
            finally
            {
                StarButton.IsEnabled = true;
            }
        }

        private async void OnDeleteClick(object sender, RoutedEventArgs e)
        {
            if (_item == null || _loading) return;
            bool permanent = _folder.Kind == MailFolderKind.Trash;
            var dialog = new ContentDialog();
            dialog.Title = "删除邮件";
            dialog.Content = permanent ? "这封邮件将被永久删除，无法恢复。" : "这封邮件将被移到「已删除」，之后可以在「已删除」中永久删除。";
            dialog.PrimaryButtonText = "删除";
            dialog.SecondaryButtonText = "取消";

            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            catch { return; }
            if (result != ContentDialogResult.Primary) return;

            SetActionsEnabled(false);
            StarButton.IsEnabled = false;
            BusyBar.Visibility = Visibility.Visible;
            try
            {
                MailSession session = await EnsureSessionAsync();
                if (string.IsNullOrEmpty(_accountEmail)) _accountEmail = session.Account != null ? session.Account.Email : string.Empty;
                await session.DeleteMessageAsync(_folder, _item.Uid, CancellationToken.None);
                App.PendingDeletedUid = _item.Uid;
                App.PendingDeletedFolder = _folder;
                App.PendingDeletedAccount = _accountEmail;
                GoBack();
            }
            catch (Exception ex)
            {
                BusyBar.Visibility = Visibility.Collapsed;
                SetActionsEnabled(true);
                StarButton.IsEnabled = true;
                await ShowDialogAsync("删除邮件失败：" + ErrorText.For(ex), "删除邮件");
            }
        }

        private void OnReplyClick(object sender, RoutedEventArgs e)
        {
            NavigateToCompose(ComposeMode.Reply);
        }

        private void OnReplyAllClick(object sender, RoutedEventArgs e)
        {
            NavigateToCompose(ComposeMode.ReplyAll);
        }

        private void OnForwardClick(object sender, RoutedEventArgs e)
        {
            NavigateToCompose(ComposeMode.Forward);
        }

        private void NavigateToCompose(ComposeMode mode)
        {
            if (_message == null) return;
            Frame.Navigate(typeof(ComposePage), new ComposeArgs { Mode = mode, Original = _message, AccountEmail = _accountEmail });
        }
    }
}
