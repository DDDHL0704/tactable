using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishAttachments
{
    private const string Choice = "skirmish.attach";
    private sealed record Pending(string Seat, string CardId, string? NextZone, bool Transfer = false);
    private sealed record Slot(CardView Card, CardDef Definition, GroupView[] Candidates);

    internal static void Register(RuleHooks hooks) => hooks.RegisterChoice(Choice, (rules, option, data) =>
    {
        var pending = data!.Value.Deserialize<Pending>(Database.Json)!;
        if (pending.Transfer && option == "@skip")
            return;
        var group = rules.Board.Groups.Single(g => g.Id == option && g.Owner == pending.Seat);
        Attach(rules, pending.CardId, group);
        if (pending.Transfer)
            rules.TransferredAttachmentCosts[group.Id] = Cost(rules.Room, rules.Board, group);
        else if (pending.NextZone is { } zone)
            SkirmishOpening.DeploySecond(rules, zone);
        else
            SkirmishSetup.Complete(rules);
    });

    internal static string? Transferable(RuleBatchContext rules, FigureDefeatEvent defeat) =>
        rules.Room.Mode == "skirmish" && defeat.LastInGroup
            && AttachedCard(rules.Room, rules.Board, defeat.Seat, defeat.GroupId) is { } entry
            && entry.Definition.SkirmishUpgrade?.Attachment?.TransferOnDefeat == true
            && !entry.Card.ExhaustedForTask ? entry.Card.Id : null;

    internal static void OfferTransfer(RuleBatchContext rules, string seat, string cardId)
    {
        // 全灭清理已经解除原附属。沿用开场限制，仅允许在场且没有附属升级的组。
        var slot = Slots(rules, seat, beforeDeployment: false).FirstOrDefault(s => s.Card.Id == cardId);
        if (slot is null || slot.Candidates.Length == 0)
            return;
        var label = ContentName.Display(slot.Definition.Name, slot.Definition.NameZh);
        var groups = slot.Candidates.Select(g => new ChoiceOptionView(g.Id, GroupDisplay.Group(rules.Board, g)));
        rules.Ask(seat, "effect", $"将「{label}」转附到哪个部署组？",
            [.. groups, new("@skip", "不转附")], Choice,
            JsonSerializer.SerializeToElement(new Pending(seat, cardId, null, Transfer: true), Database.Json));
    }

    private static Slot[] Slots(RuleBatchContext rules, string seat, bool beforeDeployment)
    {
        var board = rules.Board;
        var play = board.Zones.Find(z => z.Id == $"{seat}-play" && !z.Disabled);
        if (play is null || play.Cards.Count == 0)
            return [];
        var package = rules.Room.Package;
        var upgrades = play.Cards.Where(c => c.FaceUp && !c.Disabled && c.SecretOwner is null && c.DefId is not null)
            .Select(c => (Card: c, Def: package.Cards.FirstOrDefault(d => d.Id == c.DefId)))
            .Where(x => x.Def?.SkirmishUpgrade?.Attachment is not null).ToArray();
        if (upgrades.Length == 0)
            return [];
        var used = upgrades.Select(x => x.Card.AttachedToGroupId).ToHashSet();
        var groups = board.Groups.Where(g => g.Owner == seat && !g.IsCompanion && !used.Contains(g.Id)
            && (beforeDeployment || !GroupAttachments.OffMap(board, g.Id))).ToArray();
        return upgrades.Where(x => x.Card.AttachedToGroupId is null)
            .Select(x => new Slot(x.Card, x.Def!, groups.Where(g =>
                Matches(package.Units.Single(u => u.Id == g.UnitDefId), x.Def!.SkirmishUpgrade!)).ToArray())).ToArray();
    }

    private static bool Matches(UnitDef unit, SkirmishUpgradeDef upgrade)
    {
        var filter = upgrade.Attachment!;
        return unit.HasDeploymentCard != false
            && (upgrade.RequiredUnitId is null || upgrade.RequiredUnitId == unit.Id)
            && (filter.Unique is null || filter.Unique == unit.Unique)
            && (filter.Massive is null || filter.Massive == unit.Massive)
            && (filter.TagsAny is null || filter.TagsAny.Any(tag => unit.Tags?.Contains(tag) == true));
    }

    // 给每张牌找不同的组。遇到已占的组，先尝试把原牌换到另一组，避免先选的通用牌占掉专属牌的唯一位置。
    private static bool CanAssign(IEnumerable<Slot> slots, string? reserved = null)
    {
        var assigned = new Dictionary<string, Slot>();
        bool Place(Slot slot, HashSet<string> visited)
        {
            foreach (var group in slot.Candidates)
            {
                if (group.Id == reserved || !visited.Add(group.Id))
                    continue;
                if (assigned.TryGetValue(group.Id, out var prior) && !Place(prior, visited))
                    continue;
                assigned[group.Id] = slot;
                return true;
            }
            return false;
        }
        return slots.All(slot => Place(slot, []));
    }

    private static OperationError Invalid(RuleBatchContext rules, string seat) =>
        new($"{rules.Room.Seats[seat].Label} 的附属升级牌需要各自符合条件的不同部署组");

    internal static void Validate(RuleBatchContext rules, string seat, bool beforeDeployment)
    {
        if (!CanAssign(Slots(rules, seat, beforeDeployment)))
            throw Invalid(rules, seat);
    }

    internal static bool Assign(RuleBatchContext rules, string seat, string? nextZone = null)
    {
        var slots = Slots(rules, seat, beforeDeployment: false);
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            var options = slot.Candidates.Where(g => CanAssign(slots.Skip(i + 1), g.Id)).ToArray();
            if (options.Length == 0)
                throw Invalid(rules, seat);
            if (options.Length > 1)
            {
                var label = ContentName.Display(slot.Definition.Name, slot.Definition.NameZh);
                rules.Ask(seat, "effect", $"将「{label}」附到哪个部署组？",
                    options.Select(g => new ChoiceOptionView(g.Id, GroupDisplay.Group(rules.Board, g))).ToArray(),
                    Choice, JsonSerializer.SerializeToElement(new Pending(seat, slot.Card.Id, nextZone), Database.Json));
                return false;
            }
            Attach(rules, slot.Card.Id, options[0]);
            for (var j = i + 1; j < slots.Length; j++)
                slots[j] = slots[j] with { Candidates = slots[j].Candidates.Where(g => g.Id != options[0].Id).ToArray() };
        }
        return true;
    }

    private static void Attach(RuleBatchContext rules, string cardId, GroupView group)
    {
        var play = rules.Board.Zones.Single(z => z.Id == $"{group.Owner}-play");
        var index = play.Cards.FindIndex(c => c.Id == cardId);
        var member = rules.Board.Figures.First(f => f.GroupId == group.Id && EffectRuntime.InPlay(f));
        GroupAttachments.Attach(rules, group, (play, index, play.Cards[index]), null, new(Seat: group.Owner, FigureId: member.Id));
    }

    internal static int Cost(RoomState room, BoardState board, GroupView group) =>
        AttachedUpgrade(room, board, group.Owner, group.Id)?.Cost ?? 0;

    // 只替换单位面上的涌动。临时攻击和武器自带的能力仍由各自的定义提供。
    internal static SurgeDef[] UnitSurges(RoomState room, BoardState board, FigureView figure)
    {
        if (room.Mode == "skirmish" && AttachedUpgrade(room, board, figure.Owner, figure.GroupId)?.SkirmishUpgrade
                is { RequiredUnitId: { } id, Attachment.Surges: { } surges } && id == figure.UnitDefId)
            return surges;
        return FigureRules.CurrentFace(ActionEngine.Unit(room, figure), figure.IsWounded).Surges;
    }

    // 只用于执行移动。单独获得移动点、推动和按格数移位不加点。
    internal static int MoveBudget(RoomState room, BoardState board, FigureView figure, int points) =>
        !ActionEngine.InOwnActivation(board, figure.Id)
            && ForFigure(room, board, figure) is { OutsideActivationMoveBonus: > 0 } kit
                ? (int)Math.Min(int.MaxValue, (long)points + kit.OutsideActivationMoveBonus) : points;

    internal static SkirmishAttachmentDef? ForFigure(RoomState room, BoardState board, FigureView figure) =>
        room.Mode == "skirmish"
            ? AttachedUpgrade(room, board, figure.Owner, figure.GroupId)?.SkirmishUpgrade?.Attachment : null;

    // 按当前附属关系读取，组军限制仍按单位定义检查。
    internal static string[] GroupTags(RoomState room, BoardState board, string owner, string groupId, string[] tags) =>
        room.Mode == "skirmish" && AttachedUpgrade(room, board, owner, groupId)?.SkirmishUpgrade?.Attachment?.GrantedTags is { } extra
            ? tags.Union(extra).ToArray() : tags;

    private static CardDef? AttachedUpgrade(RoomState room, BoardState board, string owner, string groupId) =>
        AttachedCard(room, board, owner, groupId)?.Definition;

    internal static (ZoneState Zone, CardView Card, CardDef Definition)? AttachedCard(
        RoomState room, BoardState board, string owner, string groupId)
    {
        var play = board.Zones.Find(z => z.Id == $"{owner}-play" && !z.Disabled);
        if (play is null)
            return null;
        foreach (var card in play.Cards)
            if (card.AttachedToGroupId == groupId && !card.Disabled && card.FaceUp && card.SecretOwner is null
                && room.Package.Cards.FirstOrDefault(d => d.Id == card.DefId) is { SkirmishUpgrade.Attachment: not null } def)
                return (play, card, def);
        return null;
    }
}
