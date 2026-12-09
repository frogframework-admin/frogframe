namespace Framework.Web.AI;

/// <summary>One event of a streamed assistant answer.</summary>
public abstract record AiStreamChunk;

/// <summary>The model started a tool (shown as an activity pill such as "Searching records…").</summary>
public sealed record AiToolStarted(string ToolName, string Label) : AiStreamChunk;

public sealed record AiTextDelta(string Text) : AiStreamChunk;

/// <summary>A card the assistant prepared; confirming it is still the user's click.</summary>
public sealed record AiProposalReady(AiActionProposal Proposal) : AiStreamChunk;

public sealed record AiCompleted(string ConversationId, long MessageId, int TurnsUsed, bool Compacted) : AiStreamChunk;

/// <summary>Read-only summary of a card, stored with the assistant message so a reloaded chat can still show what was prepared.</summary>
public sealed record AiProposalSummary(string Kind, string Title, string DocType);

public static class AiToolLabels
{
    public static string For(string? tool) => tool switch
    {
        "search_knowledge" => "Searching guides and rules…",
        "search_company_documents" => "Searching company documents…",
        "explain_doctype" => "Reading the document type…",
        "find_navigation" => "Finding pages and reports…",
        "inspect_document" => "Opening the document…",
        "diagnose_doctype_records" => "Checking records…",
        "explain_error" => "Looking up the rule behind the message…",
        "discover_doctypes" => "Finding the right document type…",
        "list_documents" => "Searching records…",
        "run_report" => "Running the report…",
        "inspect_business_logic" => "Reading the business logic…",
        "get_current_date" => "Checking today's date…",
        "propose_document_insert" => "Preparing a new document…",
        "propose_document_update" => "Preparing the change…",
        "prepare_bulk_import" => "Checking all import rows…",
        "convert_to_import_template" => "Converting the spreadsheet…",
        "describe_attached_file" or "read_attached_text" => "Reading the attached file…",
        _ => "Working…",
    };
}
