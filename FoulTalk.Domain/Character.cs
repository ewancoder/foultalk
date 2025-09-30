namespace FoulTalk.Domain;

public sealed record ConversationMessage(string Value);

/// <summary>
/// Character of a conversation.
/// Examples of a character:
/// - A bot in Telegram / Discord chat.
/// - An NPC in a game.
/// - An agent helping with web search.
/// - A file search tool that queries documents.
/// - Cartoon image generator.
/// </summary>
public sealed class Character : ICharacter
{
    private readonly CharacterConfiguration _config;
    private CharacterMemory _memory;

    public Character(
        CharacterConfiguration config)
    {
        _config = config;
        _memory = new(string.Empty);
    }

    public ValueTask<ConversationMessage?> ProcessMessageAsync(ConversationMessage message)
    {
        // TODO: Check whether we need to reply.
        // TODO: Construct a Reply using previous context & AI.

        return new((ConversationMessage?)null);
    }

    public ValueTask UpdateMemoryAsync(CharacterMemory memory)
    {
        _memory = memory;
        return default;
    }
}

/// <summary>
/// Static character configuration shared between all coversations.
/// </summary>
public sealed class CharacterConfiguration
{
    public required string Id { get; init; }
    public required string Persona { get; init; }
}

public sealed record CharacterMemory(string Value);
