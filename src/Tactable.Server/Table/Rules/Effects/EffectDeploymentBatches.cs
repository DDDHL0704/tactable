using System.Text.Json;
using Tactable.Server.Content;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private void ReserveDeploymentBatches()
    {
        var story = rules.Story ?? throw new OperationError("当前房间没有剧本部署组");
        var copies = story.RemainingOpeningDeploymentCopies(Read<Dictionary<string, int>>("maxCopiesByUnitDefId") ?? []);
        var available = story.AvailableOpeningDeploymentUnits(Read<string[]>("unitDefIds")!, copies)
            .SelectMany(unit => Enumerable.Repeat(unit, copies.GetValueOrDefault(unit.Id, 1))).ToList();
        var batches = Read<string[]>("reservationIds")!;
        var selected = new List<UnitDef>[batches.Length];
        var min = Number("minBatchCost");
        var max = Number("maxBatchCost");
        var budget = Number("maxTotalCost");

        for (var index = 0; index < batches.Length; index++)
        {
            var units = selected[index] = [];
            var spent = 0;
            var remainingBatches = batches.Length - index;
            while (true)
            {
                // 同种牌只显示一个选项，试算和实际选择都只扣掉这一张。
                var options = available.DistinctBy(unit => unit.Id)
                    .Where(unit => unit.Cost <= max - spent && unit.Cost <= budget - spent
                    && CanFundDeploymentBatches(AfterPicking(available, unit),
                        remainingBatches, spent + unit.Cost, min, max, budget))
                    .Select(unit => new ChoiceOptionView($"unit:{unit.Id}",
                        $"{ContentName.Display(unit.Name, unit.NameZh)}（{unit.Cost}）")).ToArray();
                var canFinish = spent >= min
                    && CanFundDeploymentBatches(available, remainingBatches - 1, 0, min, max, budget - spent);
                const string done = "done";
                if (options.Length == 0)
                {
                    if (!canFinish)
                        throw new OperationError("可选部署组不足以满足各批费用");
                    break;
                }

                if (canFinish)
                    options = [.. options, new(done, "完成本批选择")];
                var choice = Pick($"reserve-batch:{index}:{units.Count}", options,
                    $"{ArgText("prompt")}（第 {index + 1} 批，已选费用 {spent}）",
                    always: true, choosingSeat: "p1", hideOptionCount: true);
                if (rules.IsPaused)
                    return;
                if (choice == done)
                    break;

                var unit = available.First(item => item.Id == choice![5..]);
                units.Add(unit);
                spent += unit.Cost;
                available = AfterPicking(available, unit);
            }

            budget -= spent;
        }

        // 所有待选完成后才登记，续跑期间不会提前公开或消耗单位。
        for (var index = 0; index < batches.Length; index++)
        {
            var units = selected[index];
            story.ReserveDeploymentGroups(batches[index], units,
                Arg("noReinforce").ValueKind == JsonValueKind.True, Arg("noRedeploy").ValueKind == JsonValueKind.True);
            var names = string.Join("、", units.Select(unit => ContentName.Display(unit.Name, unit.NameZh)));
            rules.Log("deploy.reserve", $"第 {index + 1} 批预留部署组为 {names}，费用合计 {units.Sum(unit => unit.Cost)}", "p1");
        }
        state.Changed = true;
    }

    private static List<UnitDef> AfterPicking(List<UnitDef> available, UnitDef picked)
    {
        var remaining = new List<UnitDef>(available);
        if (picked.Unique)
            remaining.RemoveAll(unit => unit.Unique && unit.Name == picked.Name);
        else
            remaining.Remove(picked);
        return remaining;
    }

    private static bool CanFundDeploymentBatches(IEnumerable<UnitDef> available, int count,
        int current, int min, int max, int budget)
    {
        if (count == 0)
            return true;
        if (current + (long)min * (count - 1) + Math.Max(0, min - current) > budget)
            return false;

        // 同名唯一牌的不同定义占同一个名额。已达到下限的批次不必再放牌。
        var costs = available.Where(unit => unit.Cost > 0 && unit.Cost <= max)
            .GroupBy(unit => (unit.Unique, Key: unit.Unique ? unit.Name : unit.Id))
            .SelectMany(group => Enumerable.Repeat(group.Select(unit => unit.Cost).Distinct().OrderDescending().ToArray(),
                group.Key.Unique ? 1 : group.Count()))
            .OrderByDescending(group => group[0]).ToArray();
        var visited = new HashSet<(int Index, string Totals)>();
        var initial = new int[count];
        initial[^1] = current;
        return Search(0, initial);

        bool Search(int index, int[] totals)
        {
            if (totals.Sum(total => (long)Math.Max(total, min)) > budget)
                return false;
            if (totals[0] >= min)
                return true;
            if (index == costs.Length || !visited.Add((index, string.Join(",", totals))))
                return false;

            foreach (var cost in costs[index])
            {
                for (var slot = 0; slot < count && totals[slot] < min; slot++)
                {
                    if ((slot > 0 && totals[slot] == totals[slot - 1]) || cost > max - totals[slot])
                        continue;
                    var next = (int[])totals.Clone();
                    next[slot] += cost;
                    Array.Sort(next);
                    if (Search(index + 1, next))
                        return true;
                }
            }

            return Search(index + 1, totals);
        }
    }
}
