using System;

namespace PocketMail.Protocol
{
    /// <summary>Base class for all mail related errors.</summary>
    public class MailException : Exception
    {
        public MailException(string message) : base(message) { }

        public MailException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>Network level failure: connect failed, connection dropped, TLS error, ...</summary>
    public class MailConnectionException : MailException
    {
        public MailConnectionException(string message) : base(message) { }

        public MailConnectionException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>The server did not answer within the configured timeout.</summary>
    public sealed class MailTimeoutException : MailConnectionException
    {
        public MailTimeoutException(string message) : base(message) { }
    }

    /// <summary>The user name / password (or authorization code) was rejected.</summary>
    public sealed class MailAuthenticationException : MailException
    {
        public MailAuthenticationException(string message) : base(message) { }
    }

    /// <summary>The server answered with an error status (NO / BAD / 4xx / 5xx).</summary>
    public class MailProtocolException : MailException
    {
        public string ServerResponse { get; private set; }

        public MailProtocolException(string message, string serverResponse)
            : base(message)
        {
            ServerResponse = serverResponse;
        }
    }
}
