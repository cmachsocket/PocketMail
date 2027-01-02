using System;
using PocketMail.Protocol;

namespace PocketMail.Common
{
    /// <summary>Maps exceptions from the protocol layer to friendly Chinese messages for the UI.</summary>
    public static class ErrorText
    {
        public const string AuthCodeHint =
            "请检查邮箱地址、密码或授权码。QQ、163、126 等邮箱需要填写网页端生成的「授权码」，并确认已开启 IMAP/SMTP 服务。";

        public static string For(Exception exception)
        {
            if (exception == null) return "发生未知错误，请重试。";
            Exception ex = exception;
            AggregateException aggregate = ex as AggregateException;
            if (aggregate != null && aggregate.InnerExceptions.Count > 0) ex = aggregate.InnerExceptions[0];

            if (ex is OperationCanceledException) return "操作已取消。";

            WebDavException dav = ex as WebDavException;
            if (dav != null) return dav.Message;

            MailTimeoutException timeout = ex as MailTimeoutException;
            if (timeout != null)
                return "连接超时：" + timeout.Message + " 请检查网络连接后重试。";

            MailAuthenticationException auth = ex as MailAuthenticationException;
            if (auth != null)
                return "登录失败：" + auth.Message + " " + AuthCodeHint;

            MailConnectionException connection = ex as MailConnectionException;
            if (connection != null)
                return connection.Message + " 请检查网络连接和服务器设置后重试。";

            MailProtocolException protocol = ex as MailProtocolException;
            if (protocol != null)
                return "邮件服务器返回错误：" + protocol.Message;

            MailException mail = ex as MailException;
            if (mail != null) return mail.Message;

            return "操作失败：" + ex.Message;
        }
    }
}
