using System;
using System.Threading.Tasks;
using PocketMail.Models;
using PocketMail.Services;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace PocketMail
{
    /// <summary>Application entry point. Owns the per-account sessions (<see cref="MailHub"/>) used by all pages.</summary>
    sealed partial class App : Application
    {
        public MailHub Hub { get; private set; }

        /// <summary>Set by MessagePage after a successful delete so MainPage can remove the row.</summary>
        public static uint? PendingDeletedUid { get; set; }
        public static MailFolder PendingDeletedFolder { get; set; }
        public static string PendingDeletedAccount { get; set; }

        /// <summary>Set after sending a mail or saving a draft so MainPage refreshes the current folder.</summary>
        public static bool PendingListRefresh { get; set; }

        public App()
        {
            // Code page registration (GBK / GB18030 / Big5 ...) happens lazily in TextUtil's static constructor
            // on first use, so the first frame does not pay for loading legacy encodings.
            this.InitializeComponent();
            this.Suspending += OnSuspending;
            Hub = new MailHub(delegate { return new SocketTransport(); });
            Hub.AccountUpdated += OnAccountUpdated;
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                Window.Current.Content = rootFrame;
            }

            if (rootFrame.Content == null)
            {
                // Pick the first page up front using only LocalSettings (no PasswordVault on the launch path).
                // Building MainPage only to redirect to AccountPage in its OnNavigatedTo would create two page
                // trees before the first frame is rendered and makes startup slower on Windows 10 Mobile.
                if (AccountStore.HasAccounts)
                    rootFrame.Navigate(typeof(MainPage), e.Arguments);
                else
                    rootFrame.Navigate(typeof(AccountPage), e.Arguments);
            }

            Window.Current.Activate();
        }

        private void OnAccountUpdated(MailAccount account)
        {
            // OAuth access token refreshed in the background: persist the new tokens without blocking the UI.
            MailAccount copy = account == null ? null : account.Clone();
            if (copy == null) return;
            Task.Run(async delegate
            {
                try { await AccountStore.SaveAsync(copy).ConfigureAwait(false); }
                catch { }
            });
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            // Nothing to persist: accounts are saved when the user taps save (and tokens when refreshed),
            // and network connections are re-established on demand by MailSession after the app resumes.
        }
    }
}
