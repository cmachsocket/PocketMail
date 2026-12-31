using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Protocol;
using PocketMail.Services;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace PocketMail
{
    /// <summary>Compose new mail, reply, reply-all or forward; supports attachments, sending and saving drafts.</summary>
    public sealed partial class ComposePage : Page
    {
        private const int MaxAttachmentCount = 10;
        private const long MaxAttachmentBytes = 20L * 1024 * 1024;
        private const long MaxTotalAttachmentBytes = 25L * 1024 * 1024;

        private readonly List<MimeAttachment> _attachments = new List<MimeAttachment>();
        private readonly List<MailAccount> _fromAccounts = new List<MailAccount>();
        private readonly List<AccountChoice> _fromChoices = new List<AccountChoice>();
        private ComposeArgs _args;
        private MailAccount _account;
        private MailSession _session;
        private bool _busy;
        private bool _suppressFrom;

        public ComposePage()
        {
            this.InitializeComponent();
        }

        private MailHub Hub { get { return ((App)Application.Current).Hub; } }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager nav = SystemNavigationManager.GetForCurrentView();
            nav.BackRequested += OnBackRequested;
            nav.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Visible;

            _args = e.Parameter as ComposeArgs;

            List<MailAccount> accounts;
            try { accounts = await AccountStore.LoadAllAsync(); }
            catch { accounts = new List<MailAccount>(); }

            _fromAccounts.Clear();
            _fromChoices.Clear();
            for (int i = 0; i < accounts.Count; i++)
            {
                MailAccount a = accounts[i];
                if (a == null || string.IsNullOrEmpty(a.Email)) continue;
                _fromAccounts.Add(a);
                string display = (a.DisplayName ?? string.Empty).Trim();
                _fromChoices.Add(new AccountChoice
                {
                    Email = a.Email,
                    Label = display.Length > 0 ? (display + " <" + a.Email + ">") : a.Email
                });
            }

            MailAccount selected = null;
            string wanted = _args != null ? _args.AccountEmail : null;
            if (!string.IsNullOrEmpty(wanted))
            {
                for (int i = 0; i < _fromAccounts.Count; i++)
                {
                    if (string.Equals(_fromAccounts[i].Email, wanted, StringComparison.OrdinalIgnoreCase)) { selected = _fromAccounts[i]; break; }
                }
            }
            if (selected == null && _fromAccounts.Count > 0) selected = _fromAccounts[0];
            if (selected == null)
            {
                // Fallback: a session that was logged in this run but not persisted yet.
                IList<string> emails = Hub.SessionEmails;
                for (int i = 0; i < emails.Count; i++)
                {
                    MailSession s = Hub.FindSession(emails[i]);
                    if (s != null && s.Account != null) { selected = s.Account; break; }
                }
            }

            _suppressFrom = true;
            FromBox.ItemsSource = _fromChoices;
            FromBox.Visibility = _fromChoices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            FromBox.SelectedItem = null;
            if (selected != null)
            {
                for (int i = 0; i < _fromChoices.Count; i++)
                {
                    if (string.Equals(_fromChoices[i].Email, selected.Email, StringComparison.OrdinalIgnoreCase)) { FromBox.SelectedItem = _fromChoices[i]; break; }
                }
            }
            _suppressFrom = false;

            ApplySelectedAccount(selected);

            if (_args != null && _args.Original != null && _args.Mode != ComposeMode.New)
            {
                if (_account == null)
                {
                    ShowError("尚未配置邮箱账户，无法生成回复或转发内容。");
                    return;
                }
                ComposeRequest request = ComposeFactory.Create(_args, _account.Email, _account.DisplayName);
                ToBox.Text = UiFormat.JoinAddresses(request.To);
                CcBox.Text = UiFormat.JoinAddresses(request.Cc);
                SubjectBox.Text = request.Subject;
                BodyBox.Text = request.TextBody;
                for (int i = 0; i < request.Attachments.Count; i++)
                {
                    if (request.Attachments[i] != null) _attachments.Add(request.Attachments[i]);
                }
                RefreshAttachmentList();
            }
        }

        private void ApplySelectedAccount(MailAccount account)
        {
            _account = account;
            _session = null;
            if (_account == null)
            {
                FromLineText.Text = "尚未配置发件邮箱";
                return;
            }
            if (string.IsNullOrEmpty(_account.DisplayName))
                FromLineText.Text = "发件人：" + _account.Email;
            else
                FromLineText.Text = "发件人：" + _account.DisplayName + " <" + _account.Email + ">";
            MailSession existing = Hub.FindSession(_account.Email);
            if (existing != null && existing.Account != null && existing.IsSameAccount(_account)) _session = existing;
        }

        private void OnFromAccountChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressFrom || _busy) return;
            AccountChoice choice = FromBox.SelectedItem as AccountChoice;
            if (choice == null) return;
            for (int i = 0; i < _fromAccounts.Count; i++)
            {
                if (string.Equals(_fromAccounts[i].Email, choice.Email, StringComparison.OrdinalIgnoreCase))
                {
                    HideError();
                    ApplySelectedAccount(_fromAccounts[i]);
                    return;
                }
            }
        }

        private async Task<MailSession> EnsureSessionAsync()
        {
            if (_account == null) throw new MailConnectionException("尚未配置发件邮箱。");
            if (_session != null) return _session;
            _session = await Hub.LoginAsync(_account, CancellationToken.None);
            return _session;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager nav = SystemNavigationManager.GetForCurrentView();
            nav.BackRequested -= OnBackRequested;
            nav.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
        }

        // ---------------------------------------------------------------------
        // UI state helpers
        // ---------------------------------------------------------------------

        private void SetBusy(bool busy, string text)
        {
            _busy = busy;
            SendingOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            SendingText.Text = text ?? string.Empty;
            SendingRing.IsActive = busy;
            BackButton.IsEnabled = !busy;
            SaveButton.IsEnabled = !busy;
            SendButton.IsEnabled = !busy;
            AddAttachmentButton.IsEnabled = !busy;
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
            // ContentDialog.CloseButtonText is not available in the 14393 SDK used by VS2015.
            dialog.PrimaryButtonText = "确定";
            try { await dialog.ShowAsync(); } catch { }
        }

        /// <summary>Parses the form fields into a ComposeRequest; invalid addresses are reported through ShowError.</summary>
        private ComposeRequest BuildRequestFromForm(out List<string> invalid)
        {
            var request = new ComposeRequest();
            request.To = MimeParser.ParseUserAddressList(ToBox.Text, out invalid);
            List<string> invalidCc;
            List<string> invalidBcc;
            request.Cc = MimeParser.ParseUserAddressList(CcBox.Text, out invalidCc);
            request.Bcc = MimeParser.ParseUserAddressList(BccBox.Text, out invalidBcc);
            invalid.AddRange(invalidCc);
            invalid.AddRange(invalidBcc);

            request.Subject = (SubjectBox.Text ?? string.Empty).Trim();
            request.TextBody = BodyBox.Text ?? string.Empty;
            request.Attachments = new List<MimeAttachment>(_attachments);

            if (_args != null && _args.Original != null && (_args.Mode == ComposeMode.Reply || _args.Mode == ComposeMode.ReplyAll))
            {
                request.InReplyTo = _args.Original.MessageId ?? string.Empty;
                request.References = ComposeFactory.BuildReferences(_args.Original);
            }
            return request;
        }

        // ---------------------------------------------------------------------
        // Attachments
        // ---------------------------------------------------------------------

        private long TotalAttachmentBytes()
        {
            long total = 0;
            for (int i = 0; i < _attachments.Count; i++) total += _attachments[i].Size;
            return total;
        }

        private void RefreshAttachmentList()
        {
            AttachmentPanel.Children.Clear();
            for (int i = 0; i < _attachments.Count; i++)
            {
                MimeAttachment attachment = _attachments[i];
                var row = new Grid();
                row.Margin = new Thickness(0, 2, 0, 2);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var name = new TextBlock();
                name.Text = (string.IsNullOrEmpty(attachment.FileName) ? "附件" : attachment.FileName) + "  (" + UiFormat.FileSize(attachment.Size) + ")";
                name.VerticalAlignment = VerticalAlignment.Center;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.TextWrapping = TextWrapping.NoWrap;
                Grid.SetColumn(name, 0);
                row.Children.Add(name);

                var remove = new Button();
                remove.Content = "移除";
                remove.FontSize = 12;
                remove.Padding = new Thickness(10, 4, 10, 4);
                remove.MinHeight = 32;
                remove.Margin = new Thickness(8, 0, 0, 0);
                remove.Tag = attachment;
                remove.Click += OnRemoveAttachmentClick;
                Grid.SetColumn(remove, 1);
                row.Children.Add(remove);

                AttachmentPanel.Children.Add(row);
            }
            AttachmentSummaryText.Text = _attachments.Count == 0
                ? string.Empty
                : "已添加 " + _attachments.Count + " 个，合计 " + UiFormat.FileSize(TotalAttachmentBytes());
        }

        private async void OnAddAttachmentClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            HideError();
            try
            {
                var picker = new FileOpenPicker();
                picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
                picker.FileTypeFilter.Add("*");
                IReadOnlyList<StorageFile> files = await picker.PickMultipleFilesAsync();
                if (files == null || files.Count == 0) return;

                string warning = null;
                for (int i = 0; i < files.Count; i++)
                {
                    StorageFile file = files[i];
                    if (_attachments.Count >= MaxAttachmentCount)
                    {
                        warning = "最多只能添加 " + MaxAttachmentCount + " 个附件，其余文件未添加。";
                        break;
                    }
                    BasicProperties properties = await file.GetBasicPropertiesAsync();
                    long size = (long)properties.Size;
                    if (size > MaxAttachmentBytes)
                    {
                        warning = "「" + file.Name + "」超过单个附件 20 MB 的限制，已跳过。";
                        continue;
                    }
                    if (TotalAttachmentBytes() + size > MaxTotalAttachmentBytes)
                    {
                        warning = "附件总大小不能超过 25 MB，「" + file.Name + "」未添加。";
                        continue;
                    }

                    IBuffer buffer = await FileIO.ReadBufferAsync(file);
                    byte[] bytes = new byte[(int)buffer.Length];
                    using (DataReader reader = DataReader.FromBuffer(buffer))
                    {
                        reader.ReadBytes(bytes);
                    }

                    string contentType = file.ContentType;
                    if (string.IsNullOrEmpty(contentType) || contentType == "application/octet-stream")
                        contentType = TextUtil.GuessContentType(file.Name);

                    _attachments.Add(new MimeAttachment { FileName = file.Name, ContentType = contentType, Data = bytes });
                }

                RefreshAttachmentList();
                if (warning != null) ShowError(warning);
            }
            catch (Exception ex)
            {
                ShowError("添加附件失败：" + ex.Message);
            }
        }

        private void OnRemoveAttachmentClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var button = sender as Button;
            MimeAttachment attachment = button != null ? button.Tag as MimeAttachment : null;
            if (attachment == null) return;
            _attachments.Remove(attachment);
            RefreshAttachmentList();
        }

        // ---------------------------------------------------------------------
        // Send / save draft / cancel
        // ---------------------------------------------------------------------

        private async void OnSendClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_account == null)
            {
                ShowError("尚未配置邮箱账户，请返回主界面并在「账户设置」中完成配置。");
                return;
            }
            HideError();

            List<string> invalid;
            ComposeRequest request = BuildRequestFromForm(out invalid);
            if (invalid.Count > 0)
            {
                ShowError("以下地址无效，请检查后重试：" + string.Join("、", invalid.ToArray()));
                return;
            }
            if (request.To.Count + request.Cc.Count + request.Bcc.Count == 0)
            {
                ShowError("请至少填写一个收件人（收件人、抄送或密送）。");
                return;
            }

            SetBusy(true, "正在发送邮件…");
            try
            {
                MailSession session = await EnsureSessionAsync();
                SendOutcome outcome = await session.SendAsync(request, CancellationToken.None);
                SetBusy(false, string.Empty);

                string message = "邮件已发送。";
                if (!outcome.SentCopySaved)
                {
                    message += "\n\n提示：邮件已经发出，但未能保存到「已发送」文件夹" +
                               (string.IsNullOrEmpty(outcome.SentCopyError) ? "。" : "（" + outcome.SentCopyError + "）。");
                }
                App.PendingListRefresh = true;
                await ShowDialogAsync(message, "发送成功");
                GoBack();
            }
            catch (Exception ex)
            {
                SetBusy(false, string.Empty);
                ShowError(ErrorText.For(ex));
            }
        }

        private async void OnSaveDraftClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_account == null)
            {
                ShowError("尚未配置邮箱账户，无法保存草稿。");
                return;
            }
            HideError();

            List<string> invalid;
            ComposeRequest request = BuildRequestFromForm(out invalid);
            if (invalid.Count > 0)
            {
                ShowError("以下地址无效，请检查后重试：" + string.Join("、", invalid.ToArray()));
                return;
            }
            if (request.To.Count + request.Cc.Count + request.Bcc.Count == 0 &&
                request.Subject.Length == 0 && request.TextBody.Trim().Length == 0 && _attachments.Count == 0)
            {
                ShowError("邮件内容为空，没有可保存的草稿。");
                return;
            }

            SetBusy(true, "正在保存草稿…");
            try
            {
                MailSession session = await EnsureSessionAsync();
                await session.SaveDraftAsync(request, CancellationToken.None);
                SetBusy(false, string.Empty);
                App.PendingListRefresh = true;
                await ShowDialogAsync("草稿已保存到「草稿箱」。", "保存草稿");
                GoBack();
            }
            catch (Exception ex)
            {
                SetBusy(false, string.Empty);
                ShowError(ErrorText.For(ex));
            }
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            GoBack();
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            // Swallow the hardware / title bar back button while sending or saving.
            if (_busy)
            {
                e.Handled = true;
                return;
            }
            if (Frame.CanGoBack)
            {
                e.Handled = true;
                Frame.GoBack();
            }
        }
    }
}
