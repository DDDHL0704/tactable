using Tactable.Server.Table;
using Tactable.Server.Table.Rules;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    // 摆放前只在视图补上将由开场效果发放的部分。已计入基础属性的加成不能重复算。
    internal void PreviewHeroBonuses(ref IReadOnlyList<GroupView> groups, ref IReadOnlyList<FigureView> figures)
    {
        var health = new Dictionary<string, int>();
        var extra = new HashSet<string>();
        foreach (var instance in board.Zones.Where(z => z.Kind == "play").SelectMany(z => z.Cards))
        {
            if (instance is not { FaceUp: true, SecretOwner: null, HeroId: { } hero, OwnedCardId: { } id }
                || room.Package.Cards.FirstOrDefault(c => c.Id == instance.DefId) is not { Preparation.HeroMods: { } mods } card)
                continue;
            var applied = OpeningHeroMods(id, card);
            if (mods.Health is { } bonus && applied.Health is null)
                health[hero] = health.GetValueOrDefault(hero) + bonus;
            if (mods.Activation == "extra" && applied.Activation is null)
                extra.Add(hero);
        }
        groups = groups.Select(g => state.HeroIdsByGroup.TryGetValue(g.Id, out var hero) && extra.Contains(hero)
            ? g.WithActivations(2, 0) : g).ToArray();
        figures = figures.Select(f => state.HeroIdsByGroup.TryGetValue(f.GroupId, out var hero)
            && health.TryGetValue(hero, out var bonus)
            ? f with { Health = (f.Health ?? ActionEngine.Unit(room, f).Health) + bonus } : f).ToArray();
    }
}
