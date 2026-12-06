using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Framework.Email;

public sealed class SmtpEmailSender(SmtpEmailOptions options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (message.To.Count == 0)
            throw new ArgumentException("Email must have at least one recipient in 'To'.", nameof(message));

        var mime = new MimeMessage();

        var fromAddr = !string.IsNullOrWhiteSpace(message.From) ? message.From : options.FromAddress;
        mime.From.Add(new MailboxAddress(options.FromDisplayName ?? "", fromAddr));

        foreach (var to in message.To)
        {
            if (string.IsNullOrWhiteSpace(to)) continue;
            if (MailboxAddress.TryParse(to.Trim(), out var parsedTo))
                mime.To.Add(parsedTo);
            else
                mime.To.Add(new MailboxAddress("", to.Trim()));
        }

        foreach (var cc in message.Cc)
        {
            if (string.IsNullOrWhiteSpace(cc)) continue;
            if (MailboxAddress.TryParse(cc.Trim(), out var parsedCc))
                mime.Cc.Add(parsedCc);
            else
                mime.Cc.Add(new MailboxAddress("", cc.Trim()));
        }

        foreach (var bcc in message.Bcc)
        {
            if (string.IsNullOrWhiteSpace(bcc)) continue;
            if (MailboxAddress.TryParse(bcc.Trim(), out var parsedBcc))
                mime.Bcc.Add(parsedBcc);
            else
                mime.Bcc.Add(new MailboxAddress("", bcc.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
        {
            if (MailboxAddress.TryParse(message.ReplyTo.Trim(), out var parsedReplyTo))
                mime.ReplyTo.Add(parsedReplyTo);
            else
                mime.ReplyTo.Add(new MailboxAddress("", message.ReplyTo.Trim()));
        }

        mime.Subject = message.Subject;

        if (!string.IsNullOrWhiteSpace(message.MessageId))
            mime.MessageId = message.MessageId.Trim('<', '>');

        if (!string.IsNullOrWhiteSpace(message.InReplyTo))
            mime.InReplyTo = message.InReplyTo.Trim('<', '>');

        if (!string.IsNullOrWhiteSpace(message.References))
        {
            var refs = message.References.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var r in refs)
                mime.References.Add(r.Trim('<', '>'));
        }

        foreach (var (headerName, headerVal) in message.Headers)
            mime.Headers.Add(headerName, headerVal);

        var builder = new BodyBuilder();
        if (!string.IsNullOrWhiteSpace(message.BodyText))
            builder.TextBody = message.BodyText;
        if (!string.IsNullOrWhiteSpace(message.BodyHtml))
            builder.HtmlBody = message.BodyHtml;

        foreach (var att in message.Attachments)
        {
            var cType = ContentType.Parse(string.IsNullOrWhiteSpace(att.ContentType) ? "application/octet-stream" : att.ContentType);
            builder.Attachments.Add(att.FileName, att.Content, cType);
        }

        mime.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        var secureOptions = options.EnableSsl
            ? SecureSocketOptions.Auto
            : SecureSocketOptions.StartTlsWhenAvailable;

        await client.ConnectAsync(options.Host, options.Port, secureOptions, ct);

        if (!string.IsNullOrEmpty(options.UserName))
        {
            await client.AuthenticateAsync(options.UserName, options.Password ?? "", ct);
        }

        await client.SendAsync(mime, ct);
        await client.DisconnectAsync(true, ct);
    }
}
