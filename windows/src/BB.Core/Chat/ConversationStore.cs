using System.Text.Json;
using System.Text.Json.Serialization;
using BB.Agents;
using BB.Infra;

namespace BB.Chat;

public enum ChatRole { User, Assistant }

/// <summary>One chat message. Same JSON shape as the Mac's BuddyChatMessage.</summary>
public sealed class BuddyChatMessage
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();
    [JsonPropertyName("role")] public string RoleName { get; init; } = "user";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    /// <summary>Seconds since 2001-01-01 — how the Mac's JSONEncoder stores dates.</summary>
    [JsonPropertyName("createdAt")] public double CreatedAtReferenceSeconds { get; init; } = ReferenceDate.Now;
    [JsonPropertyName("isVoice")] public bool IsVoice { get; init; }

    [JsonIgnore] public ChatRole Role => RoleName == "assistant" ? ChatRole.Assistant : ChatRole.User;
}

/// <summary>One chat. Same JSON shape as the Mac's BuddyConversation.</summary>
public sealed class BuddyConversation
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();
    [JsonPropertyName("title")] public string Title { get; set; } = "New chat";
    [JsonPropertyName("createdAt")] public double CreatedAtReferenceSeconds { get; init; } = ReferenceDate.Now;
    [JsonPropertyName("updatedAt")] public double UpdatedAtReferenceSeconds { get; set; } = ReferenceDate.Now;
    [JsonPropertyName("messages")] public List<BuddyChatMessage> Messages { get; set; } = new();
    /// <summary>Which buddy this chat belongs to (missing in older chats = BB).</summary>
    [JsonPropertyName("agentID")] [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? AgentId { get; set; }

    [JsonIgnore] public BBAgent Agent => BBAgentInfo.FromId(AgentId);
    [JsonIgnore] public DateTime UpdatedAt => ReferenceDate.ToDateTime(UpdatedAtReferenceSeconds);
    [JsonIgnore] public string PreviewText => Messages.Count == 0 ? "" : Messages[^1].Text.Replace("\n", " ");
}

/// <summary>Apple's reference date (2001-01-01 UTC), used by the Mac's chat file.</summary>
public static class ReferenceDate
{
    private static readonly DateTime Epoch2001 = new(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public static double Now => (DateTime.UtcNow - Epoch2001).TotalSeconds;
    public static DateTime ToDateTime(double referenceSeconds) => Epoch2001.AddSeconds(referenceSeconds).ToLocalTime();
}

/// <summary>
/// Chat history shared by voice and typed messages. Only text is kept — never
/// audio or screenshots — in %APPDATA%\BB\conversations.json (the same format
/// as the Mac, so chats can move between a Mac and a PC). Port of the Mac's
/// ConversationStore.
/// </summary>
public sealed class ConversationStore
{
    public static ConversationStore Shared { get; } = new();

    private static readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = false };
    private readonly object saveLock = new();
    private CancellationTokenSource? pendingSaveCancellation;

    public List<BuddyConversation> Conversations { get; private set; } = new();
    private Guid? activeConversationId;

    /// <summary>Raised whenever chats, the selection or a message changes.</summary>
    public event Action? Changed;

    public Guid? ActiveConversationId
    {
        get => activeConversationId;
        set { activeConversationId = value; Changed?.Invoke(); }
    }

    /// <summary>The buddy a new chat will start with (picked on the home screen or from +).</summary>
    public BBAgent AgentForNewConversation
    {
        get => BBAgentInfo.FromId(Settings.Shared.GetString("bbLastAgent", "bb"));
        set { Settings.Shared.Set("bbLastAgent", BBAgentInfo.Id(value)); Changed?.Invoke(); }
    }

    public bool IsHistorySavingEnabled
    {
        get => Settings.Shared.GetBool("isHistorySavingEnabled", true);
        set
        {
            Settings.Shared.Set("isHistorySavingEnabled", value);
            if (value) { ScheduleSave(); }
            else { TryDelete(Paths.ConversationsFile); }
            Changed?.Invoke();
        }
    }

    private ConversationStore()
    {
        Reload();
    }

    public void Reload()
    {
        Conversations = new List<BuddyConversation>();
        if (!IsHistorySavingEnabled) { return; }
        try
        {
            if (File.Exists(Paths.ConversationsFile))
            {
                var storedConversations = JsonSerializer.Deserialize<List<BuddyConversation>>(File.ReadAllText(Paths.ConversationsFile), jsonOptions);
                if (storedConversations is not null)
                {
                    Conversations = storedConversations.OrderByDescending(conversation => conversation.UpdatedAtReferenceSeconds).ToList();
                }
            }
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't read chat history", exception);
        }
    }

    public BuddyConversation? ActiveConversation =>
        activeConversationId is { } id ? Conversations.FirstOrDefault(conversation => conversation.Id == id) : null;

    /// <summary>The buddy that answers the next message: the open chat's, or the one picked for a new chat.</summary>
    public BBAgent ActiveAgent => ActiveConversation?.Agent ?? AgentForNewConversation;

    /// <summary>Clears the selection so the next message starts a fresh chat.</summary>
    public void StartNewConversation(BBAgent? agent = null)
    {
        if (agent is { } chosenAgent) { Settings.Shared.Set("bbLastAgent", BBAgentInfo.Id(chosenAgent)); }
        activeConversationId = null;
        Changed?.Invoke();
    }

    /// <summary>Appends a message to the active chat, creating one if needed.</summary>
    public Guid AppendMessage(ChatRole role, string text, bool isVoice)
    {
        var message = new BuddyChatMessage { RoleName = role == ChatRole.Assistant ? "assistant" : "user", Text = text, IsVoice = isVoice };
        var activeConversation = ActiveConversation;
        if (activeConversation is not null)
        {
            activeConversation.Messages.Add(message);
            activeConversation.UpdatedAtReferenceSeconds = ReferenceDate.Now;
        }
        else
        {
            var conversation = new BuddyConversation
            {
                Title = MakeTitle(text),
                Messages = new List<BuddyChatMessage> { message },
                AgentId = BBAgentInfo.Id(AgentForNewConversation),
            };
            Conversations.Add(conversation);
            activeConversationId = conversation.Id;
        }
        Conversations = Conversations.OrderByDescending(conversation => conversation.UpdatedAtReferenceSeconds).ToList();
        ScheduleSave();
        Changed?.Invoke();
        return message.Id;
    }

    /// <summary>Replaces a message's text (used while an assistant reply streams in).</summary>
    public void UpdateMessageText(Guid messageId, string text)
    {
        foreach (var conversation in Conversations)
        {
            var message = conversation.Messages.FirstOrDefault(candidate => candidate.Id == messageId);
            if (message is null) { continue; }
            message.Text = text;
            ScheduleSave();
            Changed?.Invoke();
            return;
        }
    }

    /// <summary>The last exchanges of the active chat, in the shape the AI clients expect.</summary>
    public List<(string UserText, string AssistantText)> RecentExchangesForModel(int maximumExchangeCount = 10)
    {
        var exchanges = new List<(string, string)>();
        if (ActiveConversation is not { } activeConversation) { return exchanges; }
        string? pendingUserText = null;
        foreach (var message in activeConversation.Messages)
        {
            if (message.Role == ChatRole.User)
            {
                pendingUserText = message.Text;
            }
            else
            {
                if (pendingUserText is not null && message.Text.Length > 0) { exchanges.Add((pendingUserText, message.Text)); }
                pendingUserText = null;
            }
        }
        return exchanges.Skip(Math.Max(0, exchanges.Count - maximumExchangeCount)).ToList();
    }

    public void DeleteConversation(Guid id)
    {
        Conversations.RemoveAll(conversation => conversation.Id == id);
        if (activeConversationId == id) { activeConversationId = null; }
        ScheduleSave();
        Changed?.Invoke();
    }

    public void DeleteAllConversations()
    {
        Conversations.Clear();
        activeConversationId = null;
        TryDelete(Paths.ConversationsFile);
        Changed?.Invoke();
    }

    public static string MakeTitle(string firstMessage)
    {
        var singleLineText = firstMessage.Replace("\n", " ").Trim();
        if (singleLineText.Length == 0) { return "New chat"; }
        return singleLineText.Length > 40 ? singleLineText[..40] + "…" : singleLineText;
    }

    /// <summary>Debounced so a streaming reply doesn't rewrite the file 50 times a second.</summary>
    private void ScheduleSave()
    {
        if (!IsHistorySavingEnabled) { return; }
        CancellationTokenSource saveCancellation;
        lock (saveLock)
        {
            pendingSaveCancellation?.Cancel();
            pendingSaveCancellation = saveCancellation = new CancellationTokenSource();
        }
        var snapshot = JsonSerializer.Serialize(Conversations, jsonOptions);
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(800, saveCancellation.Token); }
            catch (TaskCanceledException) { return; }
            try
            {
                Directory.CreateDirectory(Paths.RoamingDirectory);
                var temporaryFile = Paths.ConversationsFile + ".tmp";
                await File.WriteAllTextAsync(temporaryFile, snapshot);
                File.Move(temporaryFile, Paths.ConversationsFile, overwrite: true);
            }
            catch (Exception exception)
            {
                Log.Error("Couldn't save chat history", exception);
            }
        });
    }

    /// <summary>Writes any pending changes right away (on quit).</summary>
    public void Flush()
    {
        if (!IsHistorySavingEnabled) { return; }
        lock (saveLock) { pendingSaveCancellation?.Cancel(); }
        try
        {
            Directory.CreateDirectory(Paths.RoamingDirectory);
            File.WriteAllText(Paths.ConversationsFile, JsonSerializer.Serialize(Conversations, jsonOptions));
        }
        catch (Exception exception)
        {
            Log.Error("Couldn't save chat history", exception);
        }
    }

    private static void TryDelete(string filePath)
    {
        try { File.Delete(filePath); } catch { }
    }
}
