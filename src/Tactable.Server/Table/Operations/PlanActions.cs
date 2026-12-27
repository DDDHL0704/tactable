using Tactable.Server.Content;
using Tactable.Server.Plans;

namespace Tactable.Server.Table;

internal sealed partial class BoardActions
{
    public string ApplyPlan(Plan plan)
    {
        if (plan.PackageId != room.Package.Id)
            throw new OperationError("方案与房间的内容包不一致");

        // 用开房时的快照校验，内容编辑器之后的改动只会影响新房间。
        var groups = plan.Groups.Select(group =>
        {
            var unit = Find(room.Package.Units, group.UnitDefId, def => def.Id, "单位");
            var name = ContentName.Display(unit.Name, unit.NameZh);
            // side 是战役里的座位分工。遭遇战两边都能用任意阵营，混编由组军检查把关。
            if (room.Mode == "campaign" && !string.IsNullOrEmpty(unit.Side) && unit.Side != seat)
                throw new OperationError($"单位 {name} 不属于当前座位");
            RequireRosterUnit(unit, seat);
            return (Unit: unit, group.Count, Label: group.Label ?? name);
        }).ToArray();

        foreach (var card in plan.Cards)
        {
            Find(room.Package.Cards, card.CardDefId, def => def.Id, "卡牌定义");
        }

        // 先验证整份方案。组军期的再次载入替换本方，仍由同一份撤销快照覆盖。
        var replace = board.SkirmishReadySeats is not null;
        if (replace)
        {
            board.Groups.RemoveAll(group => group.Owner == seat);
            board.Figures.RemoveAll(figure => figure.Owner == seat);
            foreach (var zone in board.Zones.Where(zone => zone.Owner == seat))
                zone.Cards.Clear();
        }

        var groupCount = groups.Sum(group => group.Count);
        var cardCount = plan.Cards.Sum(card => card.Count);
        foreach (var group in groups)
        {
            for (var i = 0; i < group.Count; i++)
            {
                AddRosterGroup(group.Unit, seat, group.Label);
            }
        }

        var deck = board.Zones.Single(zone => zone.Owner == seat && zone.Kind == "deck");
        foreach (var card in plan.Cards)
        {
            AppendCards(deck, card.CardDefId, card.Count);
        }

        return replace ? $"替换本方阵容，载入 {groupCount} 个部署组和 {cardCount} 张牌"
            : $"载入开局方案，增加 {groupCount} 个部署组和 {cardCount} 张牌";
    }
}
