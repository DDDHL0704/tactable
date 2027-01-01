using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules;

internal sealed partial class RuleBatchContext
{
    // 同一次提交内，先由对应明细取走，剩下的才写进操作摘要。
    private readonly List<LogChange> pendingChanges = [];

    private int? PathIndex => batch.Movement is { NextStep: > 0, Audience: null } move
        && StoryVisibility.CanSeeFigure(Board, move.FigureId, null) ? move.NextStep
        : RegionMovement is { Steps.Length: > 0 } region && StoryVisibility.CanSeeFigure(Board, region.FigureId, null)
            ? region.Steps.Length : null;

    internal string? CorrectionSummary { get; set; }

    internal int NextOrder() => ++batch.LastOrder;

    // 取走的变化可能晚几条明细才写入战报，保留实际发生时的序号。
    private LogChange Stamp(LogChange change, int? step) =>
        change.Capture(Board, step ?? change.PathIndex ?? PathIndex) with { Order = change.Order ?? NextOrder() };

    internal StoryLog CaptureLog(StoryLog entry, int? step = null) => entry with
    {
        Order = entry.Movement is not null || entry.RollId is not null ? entry.Order ?? NextOrder() : null,
        Changes = entry.Changes?.Select(change => Stamp(change, step)).ToArray()
    };

    internal List<PendingSupply> CompletedSupplies { get; } = [];

    internal void RecordSupply(string tokenId, string figureId, CardView card)
    {
        // 现在占好演出顺序。具体去向等响应结束才知道，实例编号只在服务端配对。
        var change = Stamp(new("supply", FigureId: figureId) { CardId = card.DefId, FromZoneId = CampaignSupply.ZoneId }, null);
        batch.PendingSupplies.Add(new(tokenId, card.HeroId!, card.Id, change));
    }

    internal bool RevealSupplyHand(string cardId, string[] units)
    {
        var index = batch.PendingSupplies.FindLastIndex(item => item.InstanceId == cardId);
        if (index < 0)
            return false;
        var claim = batch.PendingSupplies[index];
        batch.PendingSupplies[index] = claim with { Change = claim.Change with { Revealed = units } };
        return true;
    }

    internal void FinishSupply(string instanceId)
    {
        // 只看这次抽到的实例。后续互动、换轮或再弃牌都不能改写开箱时的去向。
        var claim = batch.PendingSupplies.Single(item => item.InstanceId == instanceId);
        batch.PendingSupplies.Remove(claim);
        var used = !Board.Zones.Any(zone => zone.Id.StartsWith("p2-hero-", StringComparison.Ordinal)
            && zone.Cards.Any(card => card.Id == instanceId));
        Board.OpenedSupplies.Add(new(claim.HeroId, claim.Change.CardId!, used));
        CompletedSupplies.Add(claim with { Change = claim.Change with { Used = used } });
    }

    internal void Note(LogChange change) => pendingChanges.Add(Stamp(change, null));

    internal void NoteFigure(FigureView before, FigureView after, string? sourceAudience = null,
        string? source = null, string? conditionId = null, int? hpBefore = null, int? hpAfter = null, DamageCause cause = default)
    {
        // 剧情或能力的受众只限制来源。棋子本身的受众由 Capture 在变化时记录。
        void Record(LogChange result) => Note(result with
        {
            SourceAudience = StoryVisibility.Intersect(sourceAudience, result.SourceAudience)
        });

        var damage = after.Damage - before.Damage;
        if (damage != 0)
        {
            var change = damage > 0 ? cause.Change(damage, before.Id, source)
                : new LogChange("heal", before.Id, Amount: -damage, SourceFigureId: source);
            Record(change with { HpBefore = hpBefore, HpAfter = hpAfter });
        }
        if (after.Strain != before.Strain)
            Record(new("strain", before.Id, Amount: after.Strain - before.Strain,
                ConditionId: after.Strain > before.Strain ? conditionId : null, SourceFigureId: source));
        foreach (var id in after.Conditions.Except(before.Conditions))
            Record(new("condition.add", before.Id, ConditionId: id, SourceFigureId: source));
        foreach (var id in before.Conditions.Except(after.Conditions))
            Record(new("condition.remove", before.Id, ConditionId: id, SourceFigureId: source));
    }

    internal LogChange[]? TakeBalances() => Take(item => item.Kind == "balance");

    internal LogChange[]? TakePlacements() => Take(item => item.Kind is "deploy" or "reinforce");

    internal LogChange[]? TakeChanges(string? figureId = null) =>
        Take(item => figureId is null || item.FigureId == figureId);

    private LogChange[]? Take(Predicate<LogChange> match)
    {
        if (pendingChanges.Count == 0)
            return null;
        var result = pendingChanges.FindAll(match);
        pendingChanges.RemoveAll(match);
        return result.Count == 0 ? null : result.ToArray();
    }
}
