using System.Globalization;
using System.Text.Json;
using DotnetAgentFramework.Testing;
using DotnetAgentFramework.Tests.Fakes;

namespace DotnetAgentFramework.Tests;

public class ConsoleAgentObserverTests
{
    [Fact]
    public async Task RunAsync_ToolRoundTrip_WritesOneLinePerEvent()
    {
        var model = new ScriptedChatModel()
            .CallTool("echo", new { text = "hi" }, "c1")
            .Answer("done");
        var writer = new StringWriter();
        var agent = new Agent(
            model,
            [new EchoTool()],
            options: new AgentOptions { Observer = new ConsoleAgentObserver(writer) });

        await agent.RunAsync("go");

        var lines = writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(8, lines.Length);
        Assert.Equal("[agent] run started: go", lines[0]);
        Assert.Equal("[agent] step 1: started with 1 message(s)", lines[1]);
        Assert.Equal("[agent] step 1: completion received, 1 tool call(s)", lines[2]);
        Assert.Equal("[agent] step 1: tool echo started", lines[3]);
        Assert.Matches(@"^\[agent\] step 1: tool echo completed in \d+ ms$", lines[4]);
        Assert.Equal("[agent] step 2: started with 3 message(s)", lines[5]);
        Assert.Equal("[agent] step 2: completion received", lines[6]);
        Assert.Equal("[agent] run completed: 2 step(s), 0 input / 0 output tokens", lines[7]);
    }

    [Fact]
    public async Task RunAsync_StepLimitExceeded_WritesFailureLine()
    {
        var model = new ScriptedChatModel().CallTool("echo", new { text = "a" }, "c1");
        var writer = new StringWriter();
        var agent = new Agent(
            model,
            [new EchoTool()],
            options: new AgentOptions { MaxSteps = 1, Observer = new ConsoleAgentObserver(writer) });

        await Assert.ThrowsAsync<AgentStepLimitExceededException>(() => agent.RunAsync("go"));

        var lastLine = writer.ToString().TrimEnd().Split(Environment.NewLine).Last();
        Assert.StartsWith("[agent] run failed: AgentStepLimitExceededException: Agent exceeded the maximum of 1", lastLine);
    }

    [Fact]
    public void Events_GermanCulture_UseInvariantNumberFormatting()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var writer = new StringWriter();
            var observer = new ConsoleAgentObserver(writer);
            var call = ToolCall.Create("c1", "echo", JsonSerializer.SerializeToElement(new { text = "hi" }));

            observer.OnToolCompleted(1, call, "ok", TimeSpan.FromMilliseconds(1234));
            observer.OnCompletionReceived(1, new ChatCompletion(ChatMessage.Assistant("hi"), new TokenUsage(1234, 56)));
            observer.OnRunCompleted(new AgentResult("hi", 1, [], new TokenUsage(1234, 56)));

            Assert.Equal(
                "[agent] step 1: tool echo completed in 1234 ms" + Environment.NewLine
                + "[agent] step 1: completion received, 1234 input / 56 output tokens" + Environment.NewLine
                + "[agent] run completed: 1 step(s), 1234 input / 56 output tokens" + Environment.NewLine,
                writer.ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Events_TextWithLineBreaks_StayOnOneLinePerEvent()
    {
        var writer = new StringWriter();
        var observer = new ConsoleAgentObserver(writer);
        var args = JsonSerializer.SerializeToElement(new { text = "x" });

        observer.OnRunStarted("first\nsecond\r\nthird\rfourth");
        observer.OnToolStarted(1, ToolCall.Create("c1", "ec\nho", args));
        observer.OnToolCompleted(1, ToolCall.Create("c1", "echo", args), "line1\r\nline2\nline3", TimeSpan.Zero);
        observer.OnRunFailed(new InvalidOperationException("boom\r\nbang\nend"));

        Assert.Equal(
            "[agent] run started: first second third fourth" + Environment.NewLine
            + "[agent] step 1: tool ec ho started" + Environment.NewLine
            + "[agent] step 1: tool echo completed in 0 ms" + Environment.NewLine
            + "[agent] run failed: InvalidOperationException: boom bang end" + Environment.NewLine,
            writer.ToString());
    }

    [Fact]
    public void OnCompletionReceived_ToolCallsAndUsage_ListsCallCountAndTokens()
    {
        var writer = new StringWriter();
        var observer = new ConsoleAgentObserver(writer);
        var args = JsonSerializer.SerializeToElement(new { text = "x" });
        var calls = new List<ToolCall>
        {
            ToolCall.Create("c1", "echo", args),
            ToolCall.Create("c2", "echo", args),
        };

        observer.OnCompletionReceived(2, new ChatCompletion(ChatMessage.Assistant("", calls), new TokenUsage(10, 5)));

        Assert.Equal(
            "[agent] step 2: completion received, 2 tool call(s), 10 input / 5 output tokens" + Environment.NewLine,
            writer.ToString());
    }

    [Fact]
    public void OnCompletionReceived_PlainTextWithUsage_OmitsToolCallCount()
    {
        var writer = new StringWriter();
        var observer = new ConsoleAgentObserver(writer);

        observer.OnCompletionReceived(1, new ChatCompletion(ChatMessage.Assistant("answer"), new TokenUsage(3, 4)));

        Assert.Equal(
            "[agent] step 1: completion received, 3 input / 4 output tokens" + Environment.NewLine,
            writer.ToString());
    }

    [Fact]
    public void OnCompletionReceived_NoUsage_WritesBareLine()
    {
        var writer = new StringWriter();
        var observer = new ConsoleAgentObserver(writer);

        observer.OnCompletionReceived(1, new ChatCompletion(ChatMessage.Assistant("answer")));

        Assert.Equal("[agent] step 1: completion received" + Environment.NewLine, writer.ToString());
    }

    [Fact]
    public void OnToolStartedAndCompleted_ConcurrentCalls_NeverInterleaveLines()
    {
        const int calls = 500;
        var writer = new StringWriter();
        var observer = new ConsoleAgentObserver(writer);
        var call = ToolCall.Create("c1", "echo", JsonSerializer.SerializeToElement(new { text = "x" }));

        Parallel.For(0, calls, i =>
        {
            observer.OnToolStarted(i, call);
            observer.OnToolCompleted(i, call, "result", TimeSpan.FromMilliseconds(i));
        });

        var lines = writer.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(calls * 2, lines.Length);
        Assert.All(lines, line => Assert.Matches(
            @"^\[agent\] step \d+: tool echo (started|completed in \d+ ms)$", line));
        Assert.Equal(calls, lines.Count(line => line.EndsWith(" started", StringComparison.Ordinal)));
    }
}
