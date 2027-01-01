using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

internal static class SkirmishAttachments
{
    private const string Choice = "skirmish.attach";
    private sealed record Pending(string Seat, string CardId, string? NextZone, bool Transfer = false, string? FirstZone = null);
    private sealed record Slot(CardView Card, CardDef Definition, GroupView[] Candidates);

    internal static void Register(RuleHooks hooks) => hooks.RegisterChoice(Choice, (rules, option, data) =>
    {
        var pending = data!.Value.Deserialize<Pending>(Database.Json)!;
        if (pending.Transfer && option == "@skip")
            return;
        var group = rules.Board.Groups.Single(g => g.Id == option && g.Owner == pending.Seat);
        Attach(rules, pending.CardId, group);
        if (pending.FirstZone is { } firstZone)
            SkirmishOpening.BeginPlacement(rules, firstZone);
        else if (pending.Transfer)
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
            [.. groups, new("@skip", "跳过")], Choice,
            JsonSerializer.SerializeToElement(new Pending(seat, cardId, null, Transfer: true), Database.Json),
            source: new(ChoiceSource.Card(rules.Room.Package, slot.Definition.Id)));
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
        var groups = board.Groups.Where(g => g.Owner == seat && !g.IsCompanion && !g.SetAside && !used.Contains(g.Id)).ToArray();
        bool Eligible(GroupView group, SkirmishUpgradeDef upgrade)
        {
            if (!Matches(package.Units.Single(u => u.Id == group.UnitDefId), upgrade))
                return false;
            // 标准开场尚未摆放任何组。自由开场只能从整组未上场的棋子中留组。
            if (upgrade.Attachment!.DeployAfterSpentGroups is not null)
                return group.FigureIds.Length > 0
                    && group.FigureIds.All(id => board.Figures.Any(f => f.Id == id && f.X is null && !f.Defeated));
            return beforeDeployment || !GroupAttachments.OffMap(board, group.Id);
        }
        var slots = upgrades.Where(x => x.Card.AttachedToGroupId is null)
            .OrderByDescending(x => x.Def!.SkirmishUpgrade!.Attachment!.DeployAfterSpentGroups is not null)
            .Select(x => new Slot(x.Card, x.Def!, groups.Where(g => Eligible(g, x.Def!.SkirmishUpgrade!)).ToArray())).ToArray();
        // 任务可以把部署组放在一旁。只有那组能用的升级先不附，等该组上场。
        var aside = board.Groups.Where(g => g.Owner == seat && g.SetAside && !used.Contains(g.Id)).ToArray();
        foreach (var slot in slots.Where(s => aside.Any(g => Fits(s, g))).ToArray())
            if (!CanAssign(slots))
                slots = slots.Where(s => s != slot).ToArray();
        return slots;

        bool Fits(Slot slot, GroupView group) => slot.Definition.SkirmishUpgrade!.Attachment!.DeployAfterSpentGroups is null
            && Matches(package.Units.Single(u => u.Id == group.UnitDefId), slot.Definition.SkirmishUpgrade);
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

    // 放在一旁的组上场后，附上之前留着的升级。每组最多一张。
    internal static void AttachWaiting(RuleBatchContext rules, GroupView group)
    {
        if (Slots(rules, group.Owner, beforeDeployment: false).FirstOrDefault(s => s.Candidates.Any(g => g.Id == group.Id)) is { } slot)
            Attach(rules, slot.Card.Id, group);
    }

    internal static bool Assign(RuleBatchContext rules, string seat, string? nextZone = null, string? firstZone = null)
    {
        var slots = Slots(rules, seat, beforeDeployment: firstZone is not null);
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            var delayed = slot.Definition.SkirmishUpgrade!.Attachment!.DeployAfterSpentGroups is not null;
            if (firstZone is not null && !delayed)
                break;
            if (delayed && SkirmishControl.Scenario(rules.Room, rules.Board)?.HasSkirmishZones() != true)
                throw new OperationError("延迟部署需要两个部署区");
            var options = slot.Candidates.Where(g => CanAssign(slots.Skip(i + 1), g.Id)).ToArray();
            if (options.Length == 0)
                throw Invalid(rules, seat);
            if (options.Length > 1)
            {
                var label = ContentName.Display(slot.Definition.Name, slot.Definition.NameZh);
                var prompt = delayed ? $"用「{label}」把哪个部署组留在场外？" : $"将「{label}」附到哪个部署组？";
                rules.Ask(seat, "effect", prompt,
                    options.Select(g => new ChoiceOptionView(g.Id, GroupDisplay.Group(rules.Board, g))).ToArray(),
                    Choice, JsonSerializer.SerializeToElement(new Pending(seat, slot.Card.Id, nextZone, FirstZone: firstZone), Database.Json),
                    source: new(ChoiceSource.Card(rules.Room.Package, slot.Definition.Id)));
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
        var card = play.Cards[index];
        if (rules.Room.Package.Cards.Single(c => c.Id == card.DefId).SkirmishUpgrade?.Attachment?.DeployAfterSpentGroups is not null)
        {
            var groups = rules.Board.Groups;
            groups[groups.IndexOf(group)] = group with { SetAside = true };
            play.Cards[index] = card with { AttachedToGroupId = group.Id };
            rules.MoveCard(play, play, card, play.Cards[index], action: "attach");
            rules.Log(Choice, $"{GroupDisplay.Group(rules.Board, group)} 留在场外，延迟部署");
            return;
        }
        var member = rules.Board.Figures.First(f => f.GroupId == group.Id && EffectRuntime.InPlay(f));
        GroupAttachments.Attach(rules, group, (play, index, play.Cards[index]), null, new(Seat: group.Owner, FigureId: member.Id));
    }

    internal static int Cost(RoomState room, BoardState board, GroupView group) =>
        AttachedUpgrade(room, board, group.Owner, group.Id)?.Cost ?? 0;

    // 只替换单位面上的电。临时攻击和武器自带的能力仍由各自的定义提供。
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
