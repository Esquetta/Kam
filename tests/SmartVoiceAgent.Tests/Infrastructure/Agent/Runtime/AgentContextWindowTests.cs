using FluentAssertions;
using Microsoft.Extensions.AI;
using SmartVoiceAgent.Infrastructure.Agent.Runtime;

namespace SmartVoiceAgent.Tests.Infrastructure.Agent.Runtime;

public sealed class AgentContextWindowTests
{
    [Fact]
    public void FindCompactionCut_KeepsTheNewestUserTurns()
    {
        List<ChatMessage> history =
        [
            new(ChatRole.User, "a"),
            new(ChatRole.Assistant, "1"),
            new(ChatRole.User, "b"),
            new(ChatRole.Assistant, "2"),
            new(ChatRole.User, "c")
        ];

        AgentContextWindow.FindCompactionCut(history, 2).Should().Be(2);
        AgentContextWindow.FindCompactionCut(history, 1).Should().Be(4);
        AgentContextWindow.FindCompactionCut(history, 0).Should().Be(5);
        AgentContextWindow.FindCompactionCut(history, 3).Should().BeNull("nothing comes before the first user turn");
    }

    [Fact]
    public void FindCompactionCut_OnlyTurnIsTheCurrentOne_CutsInsideItAtAToolRoundStart()
    {
        List<ChatMessage> history = [new(ChatRole.User, "do the big task")];
        for (var round = 1; round <= 4; round++)
        {
            history.Add(Round(round));
            history.Add(Results(round));
        }

        var cut = AgentContextWindow.FindCompactionCut(history, 1);

        cut.Should().Be(5, "the last two rounds stay; the cut is the start of the third from the end");
        history[cut!.Value].Role.Should().Be(ChatRole.Assistant);
        history[cut.Value].Contents.OfType<FunctionCallContent>().Should().NotBeEmpty();
        AgentContextWindow.FindCompactionCut(history, 2).Should().BeNull("keeping two user turns is impossible with one");
    }

    [Fact]
    public void FindCompactionCut_InsideTheTurn_NeverSeparatesCallsFromTheirResults()
    {
        // One response with two assistant messages that both call tools, answered by one tool message.
        List<ChatMessage> history =
        [
            new(ChatRole.User, "go"),
            Round(1),
            Results(1),
            Round(2),
            Round(3),
            Results(2, 3),
            Round(4),
            Results(4),
            Round(5),
            Results(5)
        ];

        var cut = AgentContextWindow.FindCompactionCut(history, 1);

        cut.Should().Be(6);
        var kept = history.Skip(cut!.Value).ToList();
        kept.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => c.CallId)
            .Should().BeEquivalentTo(kept.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId));

        // With only those paired messages as rounds, the first message pair is not split either.
        history.RemoveRange(6, 4);
        AgentContextWindow.FindCompactionCut(history, 1).Should().BeNull("two rounds are kept and nothing is left to summarize");
    }

    [Fact]
    public void BuildModelMessages_AfterASummaryInsideTheTurn_StillShowsTheUsersRequest()
    {
        List<ChatMessage> history =
        [
            new(ChatRole.User, "do the big task"),
            Round(1),
            Results(1),
            AgentContextWindow.CreateSummaryMessage("Round 1 read a.txt."),
            Round(2),
            Results(2)
        ];

        var messages = AgentContextWindow.BuildModelMessages("You are Kam.", history, shortenOldToolResults: false);

        messages.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool);
        messages[0].Text.Should().Contain("Round 1 read a.txt.");
        messages[1].Text.Should().Be("do the big task");
    }

    private static ChatMessage Round(int round) =>
        new(ChatRole.Assistant, [new FunctionCallContent("c" + round, "files_read")]);

    private static ChatMessage Results(params int[] rounds) =>
        new(ChatRole.Tool, rounds.Select(round => (AIContent)new FunctionResultContent("c" + round, "result " + round)).ToList());

    [Fact]
    public void FindCompactionCut_StartsAfterTheNewestSummary()
    {
        List<ChatMessage> history =
        [
            new(ChatRole.User, "a"),
            AgentContextWindow.CreateSummaryMessage("old"),
            new(ChatRole.User, "b"),
            new(ChatRole.Assistant, "2")
        ];

        AgentContextWindow.FindActiveStart(history).Should().Be(2);
        AgentContextWindow.FindCompactionCut(history, 1).Should().BeNull();
        AgentContextWindow.FindCompactionCut(history, 0).Should().Be(4);
    }

    [Fact]
    public void BuildModelMessages_AfterSummary_SendsSummaryInSystemPromptAndOnlyNewerMessages()
    {
        List<ChatMessage> history =
        [
            new(ChatRole.User, "old question"),
            new(ChatRole.Assistant, "old answer"),
            AgentContextWindow.CreateSummaryMessage("The user asked an old question."),
            new(ChatRole.User, "new question")
        ];

        var messages = AgentContextWindow.BuildModelMessages("You are Kam.", history, shortenOldToolResults: false);

        messages.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User);
        messages[0].Text.Should().StartWith("You are Kam.").And.Contain("The user asked an old question.");
        messages[1].Text.Should().Be("new question");
    }

    [Fact]
    public void RenderTranscript_IncludesPreviousSummaryToolNamesAndClipsLongResults()
    {
        List<ChatMessage> history =
        [
            AgentContextWindow.CreateSummaryMessage("Earlier: user wants a report."),
            new(ChatRole.User, "read it"),
            new(ChatRole.Assistant, [new FunctionCallContent("c1", "files_read", new Dictionary<string, object?> { ["path"] = "r.md" })]),
            new(ChatRole.Tool, [new FunctionResultContent("c1", new string('z', 5000))]),
            new(ChatRole.Assistant, "It is long."),
            new(ChatRole.User, "kept")
        ];

        var transcript = AgentContextWindow.RenderTranscript(history, cut: 5, maxCharacters: 100000);

        transcript.Should().StartWith(AgentContextWindow.SummaryPrefix);
        transcript.Should().Contain("Earlier: user wants a report.");
        transcript.Should().Contain("User: read it");
        transcript.Should().Contain("Kam called files_read {\"path\":\"r.md\"}");
        transcript.Should().Contain("Result of files_read: zzz");
        transcript.Should().Contain("Kam: It is long.");
        transcript.Should().NotContain("kept");
        transcript.Length.Should().BeLessThan(3000);
    }

    [Fact]
    public void EstimateTokens_CountsTextCallsAndResults()
    {
        List<ChatMessage> history =
        [
            new(ChatRole.User, new string('a', 400)),
            new(ChatRole.Tool, [new FunctionResultContent("c", new string('b', 800))])
        ];

        AgentContextWindow.EstimateTokens(history).Should().BeInRange(300, 320);
    }
}
