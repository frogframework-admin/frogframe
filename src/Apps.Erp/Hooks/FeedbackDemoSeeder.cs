using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Hooks;

/// <summary>
/// Seeds a sample 360-degree <see cref="FeedbackTemplate"/> for demo/development environments
/// when <c>Demo:SeedData</c> is enabled.
/// </summary>
public static class FeedbackDemoSeeder
{
    public const string DefaultTemplateName = "Standard 360 Feedback";

    public static async Task EnsureSampleDataAsync(IServiceProvider sp, string tenant, CancellationToken ct = default)
    {
        var store = sp.GetRequiredService<IDocumentStore>();
        var docs = sp.GetRequiredService<DocumentService>();
        var m = new Masters(store, tenant);

        if (await m.GetAsync("FeedbackTemplate", DefaultTemplateName, ct) is not null) return;

        var admin = UserContext.System(tenant);

        await docs.InsertAsync(admin, "FeedbackTemplate", new Dictionary<string, object?>
        {
            ["template_name"] = DefaultTemplateName,
            ["is_active"] = true,
            ["description"] = "Please rate each behavior honestly on a 1–5 scale (1 = Needs significant improvement, 3 = Consistently meets expectations, 5 = Role model) and add specific examples where helpful. Individual peer and direct-report responses remain anonymous.",
            ["min_peers"] = 3,
            ["min_direct_reports"] = 0,
            ["max_raters"] = 12,
            ["anonymity_threshold"] = 3,
            ["questions"] = new List<Dictionary<string, object?>>
            {
                Question("Communicates clearly, listens actively, and keeps stakeholders informed.", "Rating", true),
                Question("Collaborates effectively across teams and supports colleagues to achieve shared goals.", "Rating", true),
                Question("Takes ownership of commitments, delivers reliable results, and follows through on deadlines.", "Rating", true),
                Question("Approaches challenges with sound judgment and proposes practical, constructive solutions.", "Rating", true),
                Question("Demonstrates adaptability, openness to feedback, and continuous learning.", "Rating", true),
                Question("What are this person's key strengths that they should continue leveraging?", "Comment", true),
                Question("What is one area where this person could have an even greater impact?", "Comment", false),
            },
        }, ct);
    }

    private static Dictionary<string, object?> Question(string text, string answerType, bool required) => new()
    {
        ["question"] = text,
        ["answer_type"] = answerType,
        ["is_required"] = required,
    };
}
