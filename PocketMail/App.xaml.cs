using System;
using System.Text;
using PocketMail.Models;
using PocketMail.Services;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace PocketMail
{
    /// <summary>Application entry point. Owns the single <see cref="MailSession"/> used by all pages.</summary>
    sealed partial class App : Application
    {
        public MailSession Session { get; private set; }

        /// <summary>Set by MessagePage after a successful delete so MainPage can remove the row.</summary>
        public static uint? PendingDeletedUid { get; set; }
        public static MailFolder PendingDeletedFolder { get; set; }

        /// <summary>Set after sending a mail or saving a draft so MainPage refreshes the current folder.</summary>
        public static bool PendingListRefresh { get; set; }

        public App()
        {
            // Register legacy code pages (GBK / GB2312 / GB18030, Big5, ...) for decoding Chinese mails.
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }

            this.InitializeComponent();
            this.Suspending += OnSuspending;
            Session = new MailSession(delegate { return new SocketTransport(); });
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
                // Pick the first page up front. Building MainPage only to redirect to AccountPage in its
                // OnNavigatedTo would create two page trees before the first frame is rendered, which makes
                // the splash screen last noticeably longer on Windows 10 Mobile.
                if (AccountStore.HasAccount)
                    rootFrame.Navigate(typeof(MainPage), e.Arguments);
                else
                    rootFrame.Navigate(typeof(AccountPage), e.Arguments);
            }

            Window.Current.Activate();
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            // Nothing to persist: the account is saved when the user taps save, and network connections
            // are re-established on demand by MailSession after the app resumes.
        }
    }
}
