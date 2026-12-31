using Tactable.Server.Content;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

// 暗放在部署组上的标记。揭示前只有放置方能看到是哪一种。
internal sealed record SecretGroupMarker(string GroupId, string Seat, string Id, string Label)
{
    internal static SecretMarkerView[]? View(BoardState board, GroupView group, string? seat) =>
        board.SecretGroupMarkers?.Where(marker => marker.GroupId == group.Id)
            .Select(marker => marker.Seat == seat ? new SecretMarkerView { Id = marker.Id, Label = marker.Label } : new())
            .ToArray() is { Length: > 0 } markers ? markers : null;
}

internal sealed partial class EffectExecution
{
    // 开局时棋子还没上场，按军队名单选组。放在一旁的组也在名单里。
    private IEnumerable<GroupView> ArmyGroups() => Board.Groups.Where(group => group.Owner is "p1" or "p2"
        && !group.IsCompanion && !GroupAttachments.LastDefeated(Board, group.Id)
        && StoryVisibility.CanSeeGroup(Board, group.Id, Seat));

    private bool HasGroupMarker(EffectTarget target, string id) =>
        InstanceMarkers.Count(FindMarkerGroup(target.Figure?.GroupId)?.Markers, id) > 0;

    private void DoubleDefeatPoints() => state.Changed |= rules.DoubleVictoryPointGroups.Add(Reference("defeat.groupId")!);

    private void PlaceSecretMarkers()
    {
        var markers = Read<SecretMarkerSpec[]>("markers")!;
        var before = Board.SecretGroupMarkers ?? [];
        var candidates = TargetCandidates(Read<TargetSpec>("target")!);
        var chosen = new Dictionary<string, SecretGroupMarker>(StringComparer.Ordinal);
        for (var i = 0; i < markers.Length; i++)
        {
            // 每组最多暗放一枚，已经放过的不再列为选项。
            var open = candidates.Where(item => !chosen.ContainsKey(item.Id) && before.All(marker => marker.GroupId != item.Id))
                .Select(TargetOption).ToArray();
            if (open.Length == 0)
                break;
            var key = $"secret:{i}";
            var id = Pick(key, open, $"把「{markers[i].Label}」暗放在哪个还没放标记的组？（第{i + 1}/{markers.Length}枚）{(markers[i].Optional ? "可跳过" : "必须放置")}", always: true,
                optional: markers[i].Optional, hideOptionCount: true);
            if (id is not null)
                chosen[id] = new(id, Seat, markers[i].MarkerId!, markers[i].Label!);
            else if (!state.Selections.ContainsKey(key))
                return; // 还在等这一枚。没选跳过就不往下走。
        }

        // 全部选完才一起放下，按桌上的组顺序记，对手不能按先后猜出哪枚是哪种。
        var groups = Board.Groups.Where(group => chosen.ContainsKey(group.Id)).ToArray();
        if (groups.Length == 0)
            return;
        Board.SecretGroupMarkers = [.. before, .. groups.Select(group => chosen[group.Id])];
        rules.Log("group.secretMarker", $"{EffectLabel}，{rules.Room.Seats[Seat].Label} 在 "
            + $"{string.Join("、", groups.Select(group => group.Label))} 上各暗放 1 枚标记");
        state.Changed = true;
    }

    private void RevealSecretMarkers()
    {
        if (Target() is not { Kind: "deploymentGroup" } target || Board.SecretGroupMarkers is not { } secret)
            return;
        var index = Board.Groups.FindIndex(group => group.Id == target.Id);
        foreach (var marker in secret.Where(marker => marker.GroupId == target.Id))
        {
            // 揭示后就是普通的部署组标记，条件和计数沿用原有写法。
            var group = Board.Groups[index];
            Board.Groups[index] = group with { Markers = InstanceMarkers.Change(group.Markers, marker.Id, marker.Label, 1) };
            rules.Log("group.revealMarker", $"{EffectLabel}，{target.Label} 的暗放标记是{marker.Label}");
            state.Changed = true;
        }
        Board.SecretGroupMarkers = secret.Where(marker => marker.GroupId != target.Id).ToArray();
    }
}
