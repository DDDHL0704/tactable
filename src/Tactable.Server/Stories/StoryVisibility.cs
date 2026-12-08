using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal static class StoryVisibility
{
    public static bool Allows(string? audience, string? seat) =>
        audience is null or "all" || seat == "p1" || seat == audience;

    public static string? Intersect(string? first, string? second)
    {
        if (first is null or "all")
            return second;
        if (second is null or "all" || first == second)
            return first;
        return "p1";
    }

    public static bool CanSeeToken(StoryState story, string tokenId, string? seat) =>
        Allows(story.Tokens.GetValueOrDefault(tokenId)?.Audience, seat);

    public static TokenView[] Tokens(BoardState board, string? seat) => board.Tokens
        .Where(token => CanSeeToken(board.Story!, token.Id, seat))
        .Select(token => token.FaceUp || seat == "p1" ? token : token with { DefId = null, Label = "暗面标记", Color = null })
        .ToArray();
}
