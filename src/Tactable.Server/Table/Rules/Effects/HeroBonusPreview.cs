namespace Tactable.Server.Table.Rules.Effects;

internal static partial class EffectRuntime
{
    // 摆放和盟友待选时还没排开场效果。排队后可能停在别人的议程上，只补仍在队里的实例。
    internal static BoardState PreviewHeroBonuses(RoomState room)
    {
        var board = room.Board;
        var start = room.PendingBatch?.PendingMissionStart;
        if (board.Story is not { } story || start is null && story.StartAfterHeroPlacement is null)
            return board;

        var queued = start?.Timing == RuleTiming.MissionOpenDeployment
            ? room.PendingBatch!.Queue.Where(h => h.Trigger.Timing == RuleTiming.MissionStart)
                .Select(h => h.EffectId).ToHashSet() : null;
        var opening = EffectsAt(room.Package, RuleTiming.MissionStart).Select(item => item.Effect)
            .Where(e => e.Source.Kind == "card" && e.Source.GrantTo is null && e.Mode is "passive" or "triggered"
                && !e.Source.SecretAgenda && e.Fallback != "manual" && e.Conditions is null
                && e.Cost is null && e.Choices is not { Length: > 0 }).ToLookup(e => e.Source.Ref);
        // 只复制投影会写入的列表。实际结算仍由开场队列执行。
        var view = board with
        {
            Figures = [.. board.Figures], Groups = [.. board.Groups],
            Effects = board.Effects with { Stats = [.. board.Effects.Stats] }
        };
        foreach (var (groupId, id) in story.HeroIdsByGroup)
        {
            if (board.Figures.Find(f => f.GroupId == groupId) is not { } hero
                || board.Zones.Find(z => z.Id == $"p2-hero-{id}" && z.Kind == "play" && z.Visibility == "all"
                    && !z.Disabled) is not { } zone)
                continue;
            // 来源文字可以只给持有者。只预显明牌上无条件、无选择的公开数值。
            foreach (var card in zone.Cards.Where(c => c.DefId is not null && c.FaceUp && c.SecretOwner is null && !c.Disabled))
            foreach (var effect in opening[card.DefId!])
            {
                if (queued is not null && !queued.Contains(InstanceId(room.Package.Id, effect.Id, card.Id)))
                    continue;
                foreach (var op in effect.Operations)
                {
                    if (EquipmentStat(op, hero, card) is { } stat)
                    {
                        view.Effects.Stats.Add(stat);
                        if (stat.Stat == "health")
                            RefreshHealth(room, view, hero.Id);
                    }
                    else if (op.Type == "extraActivation" && op.Arguments is { } args
                        && Text(args.GetValueOrDefault("action")) == "grant"
                        && args.TryGetValue("target", out var target) && target.GetProperty("kind").GetString() == "self")
                    {
                        var index = view.Groups.FindIndex(g => g.Id == hero.GroupId);
                        var group = view.Groups[index];
                        view.Groups[index] = group.WithActivations(group.ActivationTokens + 1, group.ActivationsUsed);
                    }
                }
            }
        }
        return view;
    }
}
