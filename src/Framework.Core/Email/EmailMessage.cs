namespace Framework.Email;

public sealed class EmailAttachment
{
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public byte[] Content { get; set; } = [];
}

public sealed class EmailMessage
{
    public List<string> To { get; set; } = [];
    public List<string> Cc { get; set; } = [];
    public List<string> Bcc { get; set; } = [];
    public string Subject { get; set; } = "";
    public string BodyHtml { get; set; } = "";
    public string? BodyText { get; set; }
    public string? From { get; set; }
    public string? ReplyTo { get; set; }
    public string? MessageId { get; set; }
    public string? InReplyTo { get; set; }
    public string? References { get; set; }
    public Dictionary<string, string> Headers { get; set; } = [];
    public List<EmailAttachment> Attachments { get; set; } = [];
    public string? ReferenceDocType { get; set; }
    public string? ReferenceName { get; set; }
}

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

public sealed class SmtpEmailOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 25;
    public bool EnableSsl { get; set; } = false;
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "noreply@frogframe.local";
    public string? FromDisplayName { get; set; } = "FrogFrame";
}
