using Framework.Documents;
using Framework.Persistence;

namespace Framework.Email;

public interface IEmailQueue
{
    Task QueueAsync(string tenantId, EmailMessage message, string? idempotencyKey = null, CancellationToken ct = default);
}

public sealed class OutboxEmailQueue(IOutboxStore outbox, TimeProvider clock) : IEmailQueue
{
    public const string EventType = "email.send";

    public async Task QueueAsync(string tenantId, EmailMessage message, string? idempotencyKey = null, CancellationToken ct = default)
    {
        var msgId = !string.IsNullOrWhiteSpace(message.MessageId)
            ? message.MessageId
            : $"<{Guid.NewGuid():N}@frogframe.local>";

        var payload = new Dictionary<string, string?>
        {
            ["to"] = string.Join(";", message.To),
            ["subject"] = message.Subject,
            ["body_html"] = message.BodyHtml,
            ["body_text"] = message.BodyText,
            ["from"] = message.From,
            ["cc"] = message.Cc.Count > 0 ? string.Join(";", message.Cc) : null,
            ["bcc"] = message.Bcc.Count > 0 ? string.Join(";", message.Bcc) : null,
            ["reply_to"] = message.ReplyTo,
            ["message_id"] = msgId,
            ["in_reply_to"] = message.InReplyTo,
            ["references"] = message.References,
            ["reference_doctype"] = message.ReferenceDocType,
            ["reference_name"] = message.ReferenceName,
        };

        var outboxMessage = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Type = EventType,
            Payload = payload,
            IdempotencyKey = idempotencyKey ?? Guid.NewGuid().ToString("N"),
            CreatedAt = clock.GetUtcNow()
        };

        await outbox.EnqueueAsync(outboxMessage, ct);
    }
}
