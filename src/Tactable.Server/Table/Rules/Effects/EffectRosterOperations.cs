using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ValidateRoster()
    {
        var sourceFigure = Board.Figures.Find(figure => figure.Id == Source.FigureId);
        if (sourceFigure is null)
            return;

        var faction = ArgText("faction")!;
        var units = rules.Room.Package.Units.ToDictionary(unit => unit.Id);
        if (!units.TryGetValue(sourceFigure.UnitDefId, out var sourceUnit) || sourceUnit.Faction != faction)
            return;

        var allowedFaction = ArgText("allowedFaction");
        var allowedTags = Read<string[]>("tags");
        var maxGroups = Number("maxGroups", minimum: 0);
        var foreignGroups = Board.Groups
            .Where(group => group.Owner == Source.Seat)
            .Select(group => units[group.UnitDefId])
            .Where(unit => unit.Faction != faction)
            .ToArray();
        if (allowedFaction is not null && foreignGroups.Any(unit => unit.Faction != allowedFaction))
            throw new OperationError("异阵营小组必须属于允许的阵营");
        if (allowedTags is not null && foreignGroups.Any(unit => !(unit.Tags ?? []).Intersect(allowedTags).Any()))
            throw new OperationError("异阵营小组必须带有允许的标签");
        if (foreignGroups.Length > maxGroups)
            throw new OperationError($"异阵营小组不能超过 {maxGroups} 组");

        // 不生成棋子的升级牌在所属方场上区，和部署组分别校验。
        if (Read<string[]>("forbiddenPlayDecks") is { } forbiddenDecks)
        {
            var forbiddenCards = rules.Room.Package.Cards.Where(card => forbiddenDecks.Contains(card.Deck))
                .Select(card => card.Id).ToHashSet();
            if (Board.Zones.Any(zone => zone.Owner == Source.Seat && zone.Kind == "play" && !zone.Disabled
                && zone.Cards.Any(card => card.FaceUp && card.SecretOwner is null && !card.Disabled
                    && card.DefId is { } id && forbiddenCards.Contains(id))))
                throw new OperationError("本方场上有阵容规则不允许的卡牌");
        }
    }
}
