using System.Security.Cryptography;
using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    private StoryLog AssignTokenFaces(StoryAction action)
    {
        var tokens = action.Refs!.Select(reference => ObjectToken(reference)
            ?? throw new OperationError("找不到要分配的暗面标记")).ToArray();
        if (tokens.Any(token => token.FaceUp || state.Tokens[token.Id].FaceKnownToHeroes))
            throw new OperationError("只能分配尚未揭示的暗面标记");

        var definitions = room.Package.Tokens.ToDictionary(definition => definition.Id);
        var faces = action.DefIds!.Select(id => definitions[id]).ToArray();
        var originals = tokens.Select(token => token.DefId is { } id ? definitions.GetValueOrDefault(id) : null).ToArray();
        if (faces.Concat(originals).Any(face => face is null || face.Terrain is not null
                || face.EdgeDeploymentSeat is not null || face.Id == "entrance"
                || face.Id.StartsWith("deployment-", StringComparison.Ordinal))
            || faces.Concat(originals).Select(face => face?.Kind).Distinct().Count() != 1)
            throw new OperationError("只能给同类普通标记分配暗面");

        // 只分配正面身份。保留原标记的编号、格子、可见范围和在场状态。
        if (action.Shuffle)
        {
            for (var last = faces.Length - 1; last > 0; last--)
            {
                var chosen = room.Next(board, "story-faces", last + 1);
                (faces[last], faces[chosen]) = (faces[chosen], faces[last]);
            }
        }
        for (var i = 0; i < tokens.Length; i++)
        {
            var face = faces[i];
            var id = tokens[i].Id;
            state.Tokens[id] = state.Tokens[id] with { RevealOnAttackOrDamage = action.RevealOnAttackOrDamage };
            board.Tokens[board.Tokens.IndexOf(tokens[i])] = tokens[i] with
            {
                DefId = face.Id,
                Label = ContentName.Display(face.Name, face.NameZh),
                Color = face.Color
            };
        }

        return new(action.Type, $"分配了 {tokens.Length} 枚暗面标记");
    }

    private StoryLog RevealTokenFace(string? reference)
    {
        var token = reference is null ? board.Tokens.Find(token => token.Id == interacted) : ObjectToken(reference);
        if (token is null)
            return new("token.reveal", "当前没有可揭示的标记物", "p1");
        var audience = state.Tokens[token.Id].Audience;
        if (!token.FaceUp)
            RevealInteractionToken(token.Id, "p1", publicly: true);
        return new("token.reveal", $"揭示标记物 {token.Label}", audience);
    }
}
