using DotnetAgentFramework.Testing;
using DotnetAgentFramework.Tests.Fakes;

namespace DotnetAgentFramework.Tests;

public sealed class SummarizingAgentMemoryTests
{
    private static SummarizingAgentMemory CreateMemory(ScriptedChatModel summarizer, int maxTokens = 50, int keepRecent = 2)
        => new(summarizer, maxTokens, keepRecent, new FixedTokenCounter());

    [Fact]
    public async Task AppendAsync_UnderBudget_NoSummarizerCall()
    {
        var summarizer = new ScriptedChatModel();
        var memory = CreateMemory(summarizer);

        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(4));

        Assert.Equal(0, summarizer.CompletionCalls);
        Assert.Null(memory.Summary);
    }

    [Fact]
    public async Task AppendAsync_OverBudget_SummarizesOldestAndKeepsRecent()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer);

        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(8));

        Assert.Equal("scripted summary", memory.Summary);
        // The summary message counts against the 50-token budget, so after the cut the window holds the summary plus
        // four recent messages (5 × 10 = 50, not over budget). Keeping two would need a second summarization here.
        Assert.Equal(4, memory.RecentCount);

        string userPrompt = summarizer.Prompts[0][1].Content;
        Assert.Contains("User: m0", userPrompt);
        Assert.Contains("Assistant: m3", userPrompt);
        Assert.DoesNotContain("m4", userPrompt);
    }

    [Fact]
    public async Task RecallAsync_AfterSummarization_ReturnsSystemThenSummaryThenRecent()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer);
        ChatMessage[] history =
        [
            ChatMessage.System("rules"),
            ChatMessage.User("u1"),
            ChatMessage.Assistant("a2"),
            ChatMessage.User("u3"),
            ChatMessage.Assistant("a4"),
            ChatMessage.User("u5"),
        ];

        await ConversationFixtures.AppendAllAsync(memory, history);
        IReadOnlyList<ChatMessage> window = await memory.RecallAsync("");

        Assert.Equal(4, window.Count);
        Assert.Equal(new[] { "rules", "Summary of earlier conversation:\nscripted summary", "a4", "u5" }, window.Select(m => m.Content));
        Assert.Equal(
            new[] { MessageRole.System, MessageRole.System, MessageRole.Assistant, MessageRole.User },
            window.Select(m => m.Role));
    }

    [Fact]
    public async Task AppendAsync_SecondSummarization_IncludesPreviousSummaryInPrompt()
    {
        var summarizer = new ScriptedChatModel()
            .Answer("first summary")
            .Answer("second summary");
        var memory = CreateMemory(summarizer);

        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(9));

        Assert.Equal(2, summarizer.CompletionCalls);
        Assert.Equal("second summary", memory.Summary);
        Assert.Contains("Previous summary:\nfirst summary", summarizer.Prompts[1][1].Content);
    }

    [Fact]
    public async Task AppendAsync_CutWouldOrphanToolResult_KeepsAssistantWithItsToolResults()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer, maxTokens: 40);

        // A naive cut at index 3 would keep the c2 result without its request. The cut must move back to the assistant.
        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.ToolRoundTrip());
        IReadOnlyList<ChatMessage> window = await memory.RecallAsync("");

        Assert.Equal("scripted summary", memory.Summary);
        Assert.Equal(5, window.Count);
        Assert.Equal(MessageRole.Assistant, window[1].Role);
        Assert.Equal(new[] { "c1", "c2" }, window[1].ToolCalls!.Select(call => call.Id));
        Assert.Equal("c1", window[2].ToolCallId);
        Assert.Equal("c2", window[3].ToolCallId);
        Assert.Equal("done", window[4].Content);
    }

    [Fact]
    public async Task AppendAsync_SummarizerThrows_MessagesRetainedAndInvalidOperationExceptionThrown()
    {
        // Empty script: the summarizer call fails.
        var summarizer = new ScriptedChatModel();
        var memory = CreateMemory(summarizer);
        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(5));

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => memory.AppendAsync(ChatMessage.User("m5")));

        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Null(memory.Summary);
        Assert.Equal(6, memory.RecentCount);
        Assert.Equal("m5", (await memory.RecallAsync(""))[^1].Content);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task AppendAsync_SummarizerReturnsBlankText_ThrowsAndKeepsHistory(string reply)
    {
        var summarizer = new ScriptedChatModel().Answer("first summary").Answer(reply);

        await AssertFailedSummaryKeepsHistoryAsync(summarizer);
    }

    [Fact]
    public async Task AppendAsync_SummarizerReturnsToolCalls_ThrowsAndKeepsHistory()
    {
        var summarizer = new ScriptedChatModel().Answer("first summary").CallTool("lookup", new { city = "Kyiv" });

        await AssertFailedSummaryKeepsHistoryAsync(summarizer);
    }

    [Fact]
    public async Task ClearAsync_ResetsSummaryAndRecent()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer);
        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(6));
        Assert.NotNull(memory.Summary);

        await memory.ClearAsync();

        Assert.Null(memory.Summary);
        Assert.Equal(0, memory.RecentCount);
        Assert.Empty(await memory.RecallAsync(""));
    }

    [Fact]
    public async Task AppendAsync_KeepRecentZero_SummarizesEveryMessage()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer, keepRecent: 0);
        ChatMessage[] history =
        [
            ChatMessage.System("rules"),
            ChatMessage.User("u1"),
            ChatMessage.Assistant("a2"),
            ChatMessage.User("u3"),
            ChatMessage.Assistant("a4"),
            ChatMessage.User("u5"),
        ];

        await ConversationFixtures.AppendAllAsync(memory, history);
        IReadOnlyList<ChatMessage> window = await memory.RecallAsync("");

        Assert.Equal(1, summarizer.CompletionCalls);
        Assert.Equal(0, memory.RecentCount);
        Assert.Equal(new[] { "rules", "Summary of earlier conversation:\nscripted summary" }, window.Select(m => m.Content));
        Assert.Equal(new[] { MessageRole.System, MessageRole.System }, window.Select(m => m.Role));

        string userPrompt = summarizer.Prompts[0][1].Content;
        Assert.Contains("User: u1", userPrompt);
        Assert.Contains("Assistant: a4", userPrompt);
        Assert.Contains("User: u5", userPrompt);
    }

    [Fact]
    public async Task AppendAsync_SystemMessageAfterFirstMessage_IsNotPinnedAndCanBeSummarizedAway()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer);

        await ConversationFixtures.AppendAllAsync(memory,
        [
            ChatMessage.User("u0"),
            ChatMessage.Assistant("a1"),
            ChatMessage.System("late rules"),
            ChatMessage.Assistant("a3"),
            ChatMessage.User("u4"),
            ChatMessage.Assistant("a5"),
        ]);
        IReadOnlyList<ChatMessage> window = await memory.RecallAsync("");

        Assert.Equal(1, summarizer.CompletionCalls);
        Assert.Contains("System: late rules", summarizer.Prompts[0][1].Content);
        Assert.Equal(new[] { "Summary of earlier conversation:\nscripted summary", "u4", "a5" }, window.Select(m => m.Content));
        Assert.DoesNotContain(window, m => m.Content == "late rules");
    }

    [Fact]
    public async Task AppendAsync_LeadingSystemMessage_StaysPinnedAcrossTwoSummarizations()
    {
        var summarizer = new ScriptedChatModel()
            .Answer("first summary")
            .Answer("second summary");
        var memory = CreateMemory(summarizer);

        await ConversationFixtures.AppendAllAsync(memory,
        [
            ChatMessage.System("rules"),
            ChatMessage.User("u1"),
            ChatMessage.Assistant("a2"),
            ChatMessage.User("u3"),
            ChatMessage.Assistant("a4"),
            ChatMessage.User("u5"),
            ChatMessage.Assistant("a6"),
            ChatMessage.User("u7"),
        ]);
        IReadOnlyList<ChatMessage> window = await memory.RecallAsync("");

        Assert.Equal(2, summarizer.CompletionCalls);
        Assert.Equal("second summary", memory.Summary);
        Assert.Equal(
            new[] { "rules", "Summary of earlier conversation:\nsecond summary", "a6", "u7" },
            window.Select(m => m.Content));
        Assert.DoesNotContain("System: rules", summarizer.Prompts[1][1].Content);
    }

    [Fact]
    public async Task AppendAsync_CancelledDuringSummarizerCall_ThrowsOperationCanceledAndKeepsEveryMessage()
    {
        using var cancellation = new CancellationTokenSource();
        var summarizer = new CancelDuringCallModel(new ScriptedChatModel().Answer("scripted summary"), cancellation);
        var memory = new SummarizingAgentMemory(summarizer, 50, 2, new FixedTokenCounter());
        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(5));

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => memory.AppendAsync(ChatMessage.User("m5"), cancellation.Token));

        Assert.Null(memory.Summary);
        Assert.Equal(6, memory.RecentCount);
        Assert.Equal(
            Enumerable.Range(0, 6).Select(i => $"m{i}"),
            (await memory.RecallAsync("")).Select(m => m.Content));
    }

    [Fact]
    public async Task ClearAsync_ThenLeadingSystemMessage_IsPinnedAgain()
    {
        var summarizer = new ScriptedChatModel()
            .Answer("first summary")
            .Answer("second summary");
        var memory = CreateMemory(summarizer);
        await ConversationFixtures.AppendAllAsync(memory,
        [
            ChatMessage.System("old rules"),
            ChatMessage.User("u1"),
            ChatMessage.Assistant("a2"),
            ChatMessage.User("u3"),
            ChatMessage.Assistant("a4"),
            ChatMessage.User("u5"),
        ]);
        Assert.Equal("first summary", memory.Summary);

        await memory.ClearAsync();
        await ConversationFixtures.AppendAllAsync(memory,
        [
            ChatMessage.System("new rules"),
            ChatMessage.User("u1"),
            ChatMessage.Assistant("a2"),
            ChatMessage.User("u3"),
            ChatMessage.Assistant("a4"),
            ChatMessage.User("u5"),
        ]);
        IReadOnlyList<ChatMessage> window = await memory.RecallAsync("");

        Assert.Equal(2, summarizer.CompletionCalls);
        Assert.Equal(
            new[] { "new rules", "Summary of earlier conversation:\nsecond summary", "a4", "u5" },
            window.Select(m => m.Content));
        Assert.DoesNotContain("System: old rules", summarizer.Prompts[1][1].Content);
    }

    [Fact]
    public async Task AppendAsync_ToolCallsAndDefaultArguments_RenderedInSummaryPrompt()
    {
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = CreateMemory(summarizer, keepRecent: 1);
        var lookupArguments = System.Text.Json.JsonSerializer.SerializeToElement(new { city = "Kyiv" });

        await ConversationFixtures.AppendAllAsync(memory,
        [
            ChatMessage.User("u0"),
            ChatMessage.Assistant("", [ToolCall.Create("c1", "lookup", lookupArguments)]),
            ChatMessage.ToolResult("c1", "sunny"),
            // A default JsonElement is not a valid ToolCall.Create argument, so the record constructor builds it.
            ChatMessage.Assistant("", [new ToolCall("c2", "clock", default)]),
            ChatMessage.ToolResult("c2", "09:00"),
            ChatMessage.User("u5"),
        ]);

        string userPrompt = summarizer.Prompts[0][1].Content;
        Assert.Contains("Assistant called lookup({\"city\":\"Kyiv\"})", userPrompt);
        Assert.Contains("Assistant called clock()", userPrompt);
    }

    [Fact]
    public async Task Constructor_CustomSummaryPrompt_IsSystemMessageOfSummarizationRequest()
    {
        const string customPrompt = "Keep every customer name verbatim.";
        var summarizer = new ScriptedChatModel().Answer("scripted summary");
        var memory = new SummarizingAgentMemory(summarizer, 50, 2, new FixedTokenCounter(), customPrompt);

        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(6));

        Assert.Equal(1, summarizer.CompletionCalls);
        Assert.Equal(MessageRole.System, summarizer.Prompts[0][0].Role);
        Assert.Equal(customPrompt, summarizer.Prompts[0][0].Content);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Constructor_WhitespaceSummaryPrompt_ThrowsArgumentException(string summaryPrompt)
    {
        Assert.Throws<ArgumentException>(
            () => new SummarizingAgentMemory(new ScriptedChatModel(), 50, 2, new FixedTokenCounter(), summaryPrompt));
    }

    /// <summary>
    /// Builds a history with a good first summary, then appends one more message whose summarization the scripted
    /// reply makes fail. Asserts that the failure is reported, the previous summary survives, and no message is removed.
    /// </summary>
    private static async Task AssertFailedSummaryKeepsHistoryAsync(ScriptedChatModel summarizer)
    {
        var memory = CreateMemory(summarizer);
        // The first summarization happens at the sixth message and covers m0..m3, leaving m4..m5 in memory.
        await ConversationFixtures.AppendAllAsync(memory, ConversationFixtures.Alternating(8));

        // The ninth message pushes the window over budget again. The second summarization fails.
        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => memory.AppendAsync(ChatMessage.User("m8")));

        Assert.StartsWith("Summarization failed", ex.Message);
        Assert.Null(ex.InnerException);
        Assert.Equal("first summary", memory.Summary);
        Assert.Equal(5, memory.RecentCount);
        Assert.Equal(
            new[] { "Summary of earlier conversation:\nfirst summary", "m4", "m5", "m6", "m7", "m8" },
            (await memory.RecallAsync("")).Select(m => m.Content));
    }

    /// <summary>
    /// Charges a flat 10 tokens per message, so budgets map directly to message counts.
    /// </summary>
    private sealed class FixedTokenCounter : ITokenCounter
    {
        public int Count(ChatMessage message) => 10;
    }

    /// <summary>
    /// Cancels the given source while a completion is in progress, then forwards the call to the scripted model with the
    /// cancelled token, so the scripted model raises the cancellation the way a real provider client would.
    /// </summary>
    private sealed class CancelDuringCallModel : IChatModel
    {
        private readonly ScriptedChatModel _inner;
        private readonly CancellationTokenSource _cancellation;

        public CancelDuringCallModel(ScriptedChatModel inner, CancellationTokenSource cancellation)
        {
            _inner = inner;
            _cancellation = cancellation;
        }

        public string ModelId => _inner.ModelId;

        public async Task<ChatCompletion> CompleteAsync(
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            CancellationToken cancellationToken = default)
        {
            _cancellation.Cancel();
            await Task.Yield();
            return await _inner.CompleteAsync(messages, tools, cancellationToken);
        }

        public IAsyncEnumerable<string> StreamAsync(
            IReadOnlyList<ChatMessage> messages,
            IReadOnlyList<ToolDefinition> tools,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException("The summarizer is called without streaming.");
    }
}
