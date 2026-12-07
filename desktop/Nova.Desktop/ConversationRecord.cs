using System.Text.Json.Nodes;

namespace Nova.Desktop;

public sealed class ConversationRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Neuer Chat";
    public string Kind { get; set; } = "chat";
    public string? ProjectDirectory { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    public string? ContextConversationId { get; set; }
    public List<StoredMessage> Messages { get; set; } = [];
    public List<JsonObject> CoderModelHistory { get; set; } = [];
}

public sealed class StoredMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Role { get; set; } = "";
    public string Content { get; set; } = "";
    public string? DisplayContent { get; set; }
    public string? OriginalText { get; set; }
    public bool HasAttachments { get; set; }
    public string? GenerationMetricsText { get; set; }
}
