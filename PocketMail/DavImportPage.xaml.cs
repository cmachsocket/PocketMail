using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketMail.Common;
using PocketMail.Models;
using PocketMail.Services;
using Windows.Storage;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace PocketMail
{
    /// <summary>WebDAV calendar (.ics) and contact (.vcf) import page.</summary>
    public sealed partial class DavImportPage : Page
    {
        private const string KeyServerUrl = "PocketMail.DavImport.ServerUrl";
        private const string KeyUserName = "PocketMail.DavImport.UserName";
        private const string KeyCalendarUrl = "PocketMail.DavImport.CalendarUrl";
        private const string KeyContactsUrl = "PocketMail.DavImport.ContactsUrl";
        private const string KeyCalendarName = "PocketMail.DavImport.CalendarName";
        private const string KeyContactListName = "PocketMail.DavImport.ContactListName";
        private const string KeySeparateUrls = "PocketMail.DavImport.SeparateUrls";

        private bool _importing;
        private int _initGeneration;
        private CancellationTokenSource _cts;

        public DavImportPage()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            _importing = false;
            _cts = null;
            SetImportingUi(false, string.Empty);
            ShowError(null);
            ResultPanel.Visibility = Visibility.Collapsed;

            int gen = ++_initGeneration;
            await Task.Delay(40);
            if (gen != _initGeneration) return;
            LoadSavedSettings();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            SystemNavigationManager.GetForCurrentView().BackRequested -= OnBackRequested;
            _initGeneration++;
            CancelImport();
        }

        // ---------------------------------------------------------------------
        // Settings persistence (non-secret fields only; the password is never stored)
        // ---------------------------------------------------------------------

        private void LoadSavedSettings()
        {
            try
            {
                IDictionary<string, object> values = ApplicationData.Current.LocalSettings.Values;
                ServerUrlBox.Text = GetSetting(values, KeyServerUrl);
                UserNameBox.Text = GetSetting(values, KeyUserName);
                CalendarUrlBox.Text = GetSetting(values, KeyCalendarUrl);
                ContactsUrlBox.Text = GetSetting(values, KeyContactsUrl);
                string calendarName = GetSetting(values, KeyCalendarName);
                CalendarNameBox.Text = calendarName.Length > 0 ? calendarName : "轻邮导入";
                string contactListName = GetSetting(values, KeyContactListName);
                ContactListNameBox.Text = contactListName.Length > 0 ? contactListName : "轻邮导入";
                object separate = values.ContainsKey(KeySeparateUrls) ? values[KeySeparateUrls] : null;
                SeparateUrlCheckBox.IsChecked = separate is bool && (bool)separate;
                UpdateSeparateUrlPanel();
            }
            catch
            {
                CalendarNameBox.Text = "轻邮导入";
                ContactListNameBox.Text = "轻邮导入";
            }
        }

        private static string GetSetting(IDictionary<string, object> values, string key)
        {
            if (values == null || !values.ContainsKey(key)) return string.Empty;
            return values[key] as string ?? string.Empty;
        }

        private void SaveSettings()
        {
            try
            {
                IDictionary<string, object> values = ApplicationData.Current.LocalSettings.Values;
                values[KeyServerUrl] = (ServerUrlBox.Text ?? string.Empty).Trim();
                values[KeyUserName] = (UserNameBox.Text ?? string.Empty).Trim();
                values[KeyCalendarUrl] = (CalendarUrlBox.Text ?? string.Empty).Trim();
                values[KeyContactsUrl] = (ContactsUrlBox.Text ?? string.Empty).Trim();
                values[KeyCalendarName] = (CalendarNameBox.Text ?? string.Empty).Trim();
                values[KeyContactListName] = (ContactListNameBox.Text ?? string.Empty).Trim();
                values[KeySeparateUrls] = SeparateUrlCheckBox.IsChecked == true;
            }
            catch { }
        }

        // ---------------------------------------------------------------------
        // UI handlers
        // ---------------------------------------------------------------------

        private void OnSeparateUrlChanged(object sender, RoutedEventArgs e)
        {
            UpdateSeparateUrlPanel();
        }

        private void UpdateSeparateUrlPanel()
        {
            if (SeparateUrlPanel == null) return;
            SeparateUrlPanel.Visibility = SeparateUrlCheckBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void OnImportClick(object sender, RoutedEventArgs e)
        {
            if (_importing) return;

            bool wantCalendar = ImportCalendarCheckBox.IsChecked == true;
            bool wantContacts = ImportContactsCheckBox.IsChecked == true;
            bool separate = SeparateUrlCheckBox.IsChecked == true;
            string server = (ServerUrlBox.Text ?? string.Empty).Trim();
            string calendarUrl = separate ? (CalendarUrlBox.Text ?? string.Empty).Trim() : string.Empty;
            string contactsUrl = separate ? (ContactsUrlBox.Text ?? string.Empty).Trim() : string.Empty;
            string effectiveCalendarUrl = calendarUrl.Length > 0 ? calendarUrl : server;
            string effectiveContactsUrl = contactsUrl.Length > 0 ? contactsUrl : server;

            if (!wantCalendar && !wantContacts)
            {
                ShowError("请至少选择导入日历或联系人。");
                return;
            }
            if (wantCalendar && !IsHttpUrl(effectiveCalendarUrl))
            {
                ShowError("日历 WebDAV 地址格式不正确，请以 http:// 或 https:// 开头。");
                return;
            }
            if (wantContacts && !IsHttpUrl(effectiveContactsUrl))
            {
                ShowError("联系人 WebDAV 地址格式不正确，请以 http:// 或 https:// 开头。");
                return;
            }

            string calendarName = (CalendarNameBox.Text ?? string.Empty).Trim();
            string contactListName = (ContactListNameBox.Text ?? string.Empty).Trim();
            if (wantCalendar && calendarName.Length == 0) calendarName = "轻邮导入";
            if (wantContacts && contactListName.Length == 0) contactListName = "轻邮导入";

            var request = new WebDavImportRequest
            {
                ServerUrl = server,
                CalendarUrl = separate ? calendarUrl : string.Empty,
                ContactsUrl = separate ? contactsUrl : string.Empty,
                UserName = (UserNameBox.Text ?? string.Empty).Trim(),
                Password = PasswordInput.Password ?? string.Empty,
                CalendarName = calendarName,
                ContactListName = contactListName,
                ImportCalendar = wantCalendar,
                ImportContacts = wantContacts
            };

            int gen = _initGeneration;
            var cts = new CancellationTokenSource();
            _cts = cts;
            ShowError(null);
            ResultPanel.Visibility = Visibility.Collapsed;
            SetImportingUi(true, "正在准备导入…");

            try
            {
                using (var service = new WebDavImportService(request.UserName, request.Password,
                    new SystemCalendarWriter(), new SystemContactWriter()))
                {
                    var progress = new Progress<ImportProgress>(delegate(ImportProgress p)
                    {
                        if (gen != _initGeneration || !_importing) return;
                        if (p != null && !string.IsNullOrEmpty(p.Message)) ProgressText.Text = p.Message;
                    });
                    ImportSummary summary = await service.ImportAsync(request, progress, cts.Token);
                    if (gen != _initGeneration) return;
                    ShowSummary(summary);
                    SaveSettings();
                }
            }
            catch (OperationCanceledException)
            {
                if (gen == _initGeneration)
                    ShowError(cts.IsCancellationRequested ? "导入已取消。" : "连接超时或操作已取消，请检查网络后重试。");
            }
            catch (Exception ex)
            {
                if (gen == _initGeneration) ShowError(ErrorText.For(ex));
            }
            finally
            {
                if (gen == _initGeneration)
                {
                    SetImportingUi(false, string.Empty);
                    if (_cts == cts) _cts = null;
                }
                try { cts.Dispose(); } catch { }
            }
        }

        private void OnBackClick(object sender, RoutedEventArgs e)
        {
            GoBack();
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            e.Handled = true;
            GoBack();
        }

        private void GoBack()
        {
            if (Frame.CanGoBack) Frame.GoBack();
            else Frame.Navigate(typeof(MainPage));
        }

        private void CancelImport()
        {
            CancellationTokenSource cts = _cts;
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
        }

        private static bool IsHttpUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            return string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase);
        }

        private void SetImportingUi(bool busy, string message)
        {
            _importing = busy;
            ImportButton.IsEnabled = !busy;
            ImportButton.Content = busy ? "正在导入…" : "开始导入";
            ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            ImportProgressRing.IsActive = busy;
            ProgressText.Text = message ?? string.Empty;

            bool enabled = !busy;
            ServerUrlBox.IsEnabled = enabled;
            UserNameBox.IsEnabled = enabled;
            PasswordInput.IsEnabled = enabled;
            SeparateUrlCheckBox.IsEnabled = enabled;
            CalendarUrlBox.IsEnabled = enabled;
            ContactsUrlBox.IsEnabled = enabled;
            ImportCalendarCheckBox.IsEnabled = enabled;
            ImportContactsCheckBox.IsEnabled = enabled;
            CalendarNameBox.IsEnabled = enabled;
            ContactListNameBox.IsEnabled = enabled;
        }

        private void ShowError(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                ErrorPanel.Visibility = Visibility.Collapsed;
                ErrorTextBlock.Text = string.Empty;
            }
            else
            {
                ErrorTextBlock.Text = message;
                ErrorPanel.Visibility = Visibility.Visible;
            }
        }

        private void ShowSummary(ImportSummary summary)
        {
            if (summary == null)
            {
                ResultPanel.Visibility = Visibility.Collapsed;
                return;
            }
            var sb = new StringBuilder();
            sb.AppendLine("导入完成。");
            sb.AppendLine("日历：.ics 文件 " + summary.CalendarFiles.ToString() + " 个，解析日程 " + summary.EventsFound.ToString() +
                          " 个；新增 " + summary.EventsImported.ToString() + "，更新 " + summary.EventsUpdated.ToString() +
                          "，跳过 " + summary.EventsSkipped.ToString() + "，失败 " + summary.EventsFailed.ToString() + "。");
            sb.AppendLine("联系人：.vcf 文件 " + summary.ContactFiles.ToString() + " 个，解析联系人 " + summary.ContactsFound.ToString() +
                          " 位；新增 " + summary.ContactsImported.ToString() + "，更新 " + summary.ContactsUpdated.ToString() +
                          "，跳过 " + summary.ContactsSkipped.ToString() + "，失败 " + summary.ContactsFailed.ToString() + "。");
            if (summary.FilesFailed > 0)
                sb.AppendLine("处理失败的文件：" + summary.FilesFailed.ToString() + " 个。");

            AppendMessages(sb, "提示", summary.Warnings);
            AppendMessages(sb, "错误", summary.Errors);
            ResultTextBlock.Text = sb.ToString().TrimEnd();
            ResultPanel.Visibility = Visibility.Visible;
        }

        private static void AppendMessages(StringBuilder sb, string title, IList<string> messages)
        {
            if (messages == null || messages.Count == 0) return;
            sb.AppendLine();
            sb.AppendLine(title + "：");
            int limit = Math.Min(messages.Count, 8);
            for (int i = 0; i < limit; i++)
            {
                if (!string.IsNullOrWhiteSpace(messages[i])) sb.AppendLine("· " + messages[i]);
            }
            if (messages.Count > limit)
                sb.AppendLine("· ……还有 " + (messages.Count - limit).ToString() + " 条");
        }
    }
}
