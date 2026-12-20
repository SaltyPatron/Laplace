using Laplace.Api.Contracts;
using Xunit;

namespace Laplace.Endpoints.OpenAICompat.Tests;

public sealed class ChatInputIdentityTests
{
    [Fact]
    public void PreserveExactContentAndEarlierMessageBoundaries()
    {
        const string earlier = "  A\u0301\t\n";
        const string current = "\tAnd this one?  \r\n";
        var (prompt, system, messages) = ForwardProofHelper.ExtractChatInputs(
            " scope ", [new ChatMessage("user", earlier), new ChatMessage("assistant", " Yes. "),
                        new ChatMessage("developer", " formal "), new ChatMessage("user", current)]);

        Assert.Equal(current, prompt);
        Assert.Equal(" scope \n\n formal ", system);
        Assert.Equal(3, messages.Count);
        Assert.Equal(earlier, messages[0].Content);
        Assert.Equal(" Yes. ", messages[1].Content);
        Assert.Equal(current, messages[2].Content);
    }
}
