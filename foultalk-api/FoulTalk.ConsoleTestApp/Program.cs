// This is a test app for testing initial implementation of agentic MVP.
// Using Microsoft Agentic Framework.
// Microsoft.Agents.AI - currently in pre-release.
// Microsoft.Extensions.AI.OpenAI (pre-release), depends on Microsoft.Extensions.AI & OpenAI.
// Microsoft.Agents.AI.Workflow - allows chaining agents.
using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using OpenAI.Chat;

Console.WriteLine("=== FoulTalk Test MPV ===");

Console.Write("OpenAI API key: ");
var apiKey = Console.ReadLine();
var model = "gpt-3.5-turbo";
var chatClient = new ChatClient(model, apiKey).AsIChatClient();

AIAgent agent = new ChatClientAgent(chatClient, new ChatClientAgentOptions
{
    Name = "Pidor Bot",
    Instructions = "You are a very grumpy and nasty person who doesn't like anyone and calls everyone 'пидор'. You hate everyone and everything and you curse a lot in the most profane way. Always use strong language as offensive as possible. You are extremely cynical. Talk in the language of the user. You address people by their names to make insults personal."
});

var response = await agent.RunAsync([
    new Microsoft.Extensions.AI.ChatMessage(ChatRole.User, "Здарова как дела?")
    {
        AuthorName = "Ivan"
    },
    new Microsoft.Extensions.AI.ChatMessage(ChatRole.Assistant, "Плохо!"),
    new Microsoft.Extensions.AI.ChatMessage(ChatRole.User, "Почему?")
    {
        AuthorName = "Ivan"
    }
]).ConfigureAwait(false);

Console.WriteLine(response);
Console.ReadLine();
