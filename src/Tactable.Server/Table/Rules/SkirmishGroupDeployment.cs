using System.Text.Json;
using Tactable.Server.Storage;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table.Rules;

// 任务改动开局部署：双方轮流各摆一组，或把一部分组先放一旁，之后再部署到指定区域。
internal static class SkirmishGroupDeployment
{
    private const string Next = "skirmish.nextGroup";
    private const string Pick = "skirmish.pickGroup";
    private const string Aside = "skirmish.deployAside";
    private const string Pass = "@pass";
    private sealed record AsideGroup(string GroupId, string Area);

    internal static bool Alternating(RuleBatchContext rules) => !rules.Board.SkirmishSetupCompleted
        && SkirmishControl.Scenario(rules.Room, rules.Board)?.AlternateDeployment == true;

    // 棋子的同伴跟着它所在的组一起摆。
    internal static GroupView LeadGroup(BoardState board, FigureView figure)
    {
        var group = board.Groups.Single(g => g.Id == figure.GroupId);
        return group.CompanionOfFigureId is { } lead ? board.Groups.Find(g => g.FigureIds.Contains(lead)) ?? group : group;
    }

    internal static void Register(RuleHooks hooks)
    {
        hooks.RegisterContinuation(Next, (rules, trigger) => NextGroup(rules, trigger.Data!.Value.GetString()!));
        hooks.RegisterChoice(Pick, (rules, option, data) =>
        {
            var seat = data!.Value.GetString()!;
            if (option == Pass)
            {
                rules.Log(Pick, $"{rules.Room.Seats[seat].Label} 让过，由对方部署下一组");
                NextGroup(rules, EffectRuntime.Opponent(seat));
            }
            else
                Deploy(rules, rules.Board.Groups.Single(g => g.Id == option));
        });
        hooks.RegisterContinuation(Aside, (rules, trigger) =>
        {
            var next = trigger.Data!.Value.Deserialize<AsideGroup>(Database.Json)!;
            var group = rules.Board.Groups.Single(g => g.Id == next.GroupId);
            SkirmishOpening.ChooseFigure(rules, group.Owner, next.Area, group);
        });
    }

    private static GroupView[] Waiting(BoardState board, string seat) => board.Figures
        .Where(f => f.Owner == seat && f.X is null && !f.Defeated).Select(f => LeadGroup(board, f))
        .Where(g => !g.SetAside).DistinctBy(g => g.Id).ToArray();

    internal static void NextGroup(RuleBatchContext rules, string seat)
    {
        var own = Waiting(rules.Board, seat);
        var other = Waiting(rules.Board, EffectRuntime.Opponent(seat));
        if (own.Length == 0)
        {
            if (other.Length == 0)
                SkirmishSetup.Complete(rules);
            else
                NextGroup(rules, EffectRuntime.Opponent(seat));
            return;
        }
        // 和激活时的让过一样，剩余组比对方少才能让过。同伴不单独计数。
        var canPass = own.Count(g => !g.IsCompanion) < other.Count(g => !g.IsCompanion);
        if (own.Length == 1 && !canPass)
        {
            Deploy(rules, own[0]);
            return;
        }
        var options = own.Select(g => new ChoiceOptionView(g.Id, GroupDisplay.Group(rules.Board, g)));
        rules.Ask(seat, "effect", "选择要部署的部署组",
            canPass ? [.. options, new(Pass, "让过")] : options.ToArray(), Pick, JsonSerializer.SerializeToElement(seat));
    }

    private static void Deploy(RuleBatchContext rules, GroupView group) => SkirmishOpening.ChooseFigure(rules, group.Owner,
        SkirmishControl.Zones(SkirmishControl.Scenario(rules.Room, rules.Board)!, rules.Board, group.Owner).Single().Seat, group);

    internal static void AfterGroup(RuleBatchContext rules, GroupView group)
    {
        // 先结算本组和随组同伴的部署后效果。任务可以让刚摆好的组移动。全部结算完再换对方。
        foreach (var deployed in rules.Board.Groups.Where(g => g.Id == group.Id
            || g.CompanionOfFigureId is { } lead && group.FigureIds.Contains(lead)).ToArray())
            GroupAttachments.Deployed(rules, deployed);
        var figures = rules.Board.Figures.Where(f => f.GroupId == group.Id).Select(f => f.Id).ToArray();
        EffectRuntime.Enqueue(rules, RuleTiming.SkirmishGroupDeployed, $"deploy:{group.Id}", new EffectWindow(Seat: group.Owner,
            Values: EffectRuntime.Fields(("deploy.groupId", group.Id), ("deploy.figures", figures), ("deploy.seat", group.Owner))));
        rules.EnqueueContinuation(Next, JsonSerializer.SerializeToElement(EffectRuntime.Opponent(group.Owner)));
    }

    internal static void DeployAside(RuleBatchContext rules, GroupView group, string area) =>
        rules.EnqueueContinuation(Aside, JsonSerializer.SerializeToElement(new AsideGroup(group.Id, area), Database.Json));
}
