using Framework.Communication;
using Framework.Documents;
using Framework.Jobs;

namespace Framework.Email;

public sealed class OutboxEmailHandler(
    IEmailSender sender,
    ICommunicationStore? communicationStore = null,
    TimeProvider? clock = null) : IEventHandler
{
    public bool CanHandle(string eventType) => eventType == OutboxEmailQueue.EventType;

    public async Task HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        var to = message.Payload.GetValueOrDefault("to");
        if (string.IsNullOrWhiteSpace(to))
            throw new InvalidOperationException("Email 'to' payload missing or empty.");

        var subject = message.Payload.GetValueOrDefault("subject") ?? "";
        var bodyHtml = message.Payload.GetValueOrDefault("body_html") ?? "";
        var bodyText = message.Payload.GetValueOrDefault("body_text");
        var from = message.Payload.GetValueOrDefault("from");
        var cc = message.Payload.GetValueOrDefault("cc");
        var bcc = message.Payload.GetValueOrDefault("bcc");
        var replyTo = message.Payload.GetValueOrDefault("reply_to");
        var messageId = message.Payload.GetValueOrDefault("message_id") ?? $"<{Guid.NewGuid():N}@frogframe.local>";
        var inReplyTo = message.Payload.GetValueOrDefault("in_reply_to");
        var references = message.Payload.GetValueOrDefault("references");
        var refDocType = message.Payload.GetValueOrDefault("reference_doctype");
        var refDocName = message.Payload.GetValueOrDefault("reference_name");

        var email = new EmailMessage
        {
            To = to.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
            Subject = subject,
            BodyHtml = bodyHtml,
            BodyText = bodyText,
            From = from,
            ReplyTo = replyTo,
            MessageId = messageId,
            InReplyTo = inReplyTo,
            References = references,
            ReferenceDocType = refDocType,
            ReferenceName = refDocName
        };

        if (!string.IsNullOrWhiteSpace(cc))
            email.Cc = cc.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        if (!string.IsNullOrWhiteSpace(bcc))
            email.Bcc = bcc.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        await sender.SendAsync(email, ct);

        // Record outbound communication after successful send
        if (communicationStore is not null && !string.IsNullOrWhiteSpace(refDocType) && !string.IsNullOrWhiteSpace(refDocName))
        {
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            var comm = new CommunicationEntry
            {
                Id = Guid.NewGuid(),
                TenantId = message.TenantId,
                ReferenceDocType = refDocType,
                ReferenceName = refDocName,
                Direction = CommunicationDirection.Out,
                MessageId = messageId,
                InReplyTo = inReplyTo,
                Subject = subject,
                Sender = from ?? "noreply@frogframe.local",
                Recipients = email.To,
                Cc = email.Cc,
                // Rendered as markup in the document timeline: sanitize like inbound email.
                ContentHtml = HtmlContentSanitizer.Sanitize(bodyHtml),
                ContentText = bodyText,
                OccurredAt = now,
                CreatedAt = now
            };
            await communicationStore.SaveAsync(comm, ct);
        }
    }
}
