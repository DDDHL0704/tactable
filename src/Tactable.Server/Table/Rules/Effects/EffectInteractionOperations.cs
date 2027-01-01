using Tactable.Geometry;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private string? InteractionFigure() => ArgText("figure") is { } reference ? Reference(reference)
        : Source.FigureId ?? state.Window.FigureId;

    internal bool HasRequiredInteractionCandidate() => state.Steps.FirstOrDefault()?.Operation.Type switch
    {
        "chooseInteract" => InteractionFigure() is { } figureId
            && new BoardActions(rules.Room, Board, Seat, default, rules).HasEffectInteractionCandidate(figureId, InteractsAsHero()),
        "chooseDoorAction" => InteractionFigure() is { } figureId
            && new BoardActions(rules.Room, Board, Seat, default, rules)
                .EffectDoorActions(figureId, AllowsDoorInteraction(), DoorDamage()).Any(),
        "openDoor" => Read<bool>("optional") || TargetCandidates(TargetSpecFor("target"), CanOpenDoor).Length > 0,
        "closeDoor" => TargetCandidates(TargetSpecFor("target"), CanCloseDoor).Length > 0,
        "searchSupplyCrate" => CompanionSupplyRecipient() is { } recipient && SearchableSupplyCrates(recipient.Companion).Any(),
        _ => true
    };

    private (FigureView Companion, string HeroId)? CompanionSupplyRecipient()
    {
        var figureId = InteractionFigure();
        if (Seat != "p2" || Board.Story is null
            || Board.Zones.Find(zone => zone.Id == CampaignSupply.ZoneId) is not { Cards.Count: > 0 }
            || Board.Figures.Find(figure => figure.Id == figureId && figure.Owner == Seat
                && EffectRuntime.InPlay(figure)) is not { } companion
            || Board.Groups.Find(group => group.Id == companion.GroupId)?.CompanionOfFigureId is not { } ownerId
            || Board.Figures.Find(figure => figure.Id == ownerId && figure.Owner == Seat) is not { } owner
            || Board.Groups.Find(group => group.Id == owner.GroupId)?.HeroId is not { } heroId
            || !Board.Zones.Any(zone => zone.Id == $"p2-hero-{heroId}"))
            return null;
        return (companion, heroId);
    }

    private IEnumerable<TokenView> SearchableSupplyCrates(FigureView companion)
    {
        var geometry = Geometry(companion);
        var source = MeasureTarget.ForFigure(companion.Id);
        // 同伴与同格物件也相邻。搜寻按箱子实例限次，领取箱子的流程独立结算。
        return Board.Tokens.Where(crate => StoryVisibility.CanSeeToken(Board.Story!, crate.Id, Seat)
            && CampaignSupply.IsCrate(rules.Room.Package, crate)
            && !Board.Interaction.SearchedSupplyCrateIds.Contains(crate.Id)
            && geometry.IsWithin(source, TableGeometry.TokenEndpoint(rules.Room, Board, crate), 1));
    }

    private void SearchSupplyCrate()
    {
        if (CompanionSupplyRecipient() is not { } recipient)
            return;
        var crates = SearchableSupplyCrates(recipient.Companion)
            .Select(crate => new ChoiceOptionView(crate.Id,
                StoryVisibility.CanSeeTokenFace(Board.Story!, crate, Seat)
                    ? TokenFaces.ChoiceLabel(Board, Seat, crate.Id, crate.Label) : "物资箱"))
            .ToArray();
        if (Pick("supplyCrate", crates, "搜寻哪个物资箱？", hideOptionCount: true) is not { } selected)
            return;

        var drawn = CampaignSupply.Draw(rules.Room, Board, recipient.HeroId);
        EffectRuntime.EnqueueDraw(rules, $"search:{state.Trigger.Key}:{selected}", Seat, drawn.Id, CampaignSupply.ZoneId);
        Board.Interaction.SearchedSupplyCrateIds.Add(selected);
        rules.Log("supply.search", $"{GroupDisplay.InSentence(rules.Room, Board, recipient.Companion)}搜寻物资箱并为所属英雄抽取一张补给", Audience);
        state.Changed = true;
    }

    private bool AllowsDoorInteraction() => Step.Operation.Arguments?.GetValueOrDefault("interact").ValueKind
        != System.Text.Json.JsonValueKind.False;

    private int DoorDamage() => Number("damage", 0, fallback: 0);

    private void ChooseDoorAction()
    {
        if (InteractionFigure() is not { } figureId)
            return;
        var actions = new BoardActions(rules.Room, Board, Seat, default, rules);
        var damage = DoorDamage();
        var candidates = actions.EffectDoorActions(figureId, AllowsDoorInteraction(), damage).ToArray();
        var choice = Pick("door.action", candidates.Select(candidate => candidate.Option).ToArray(), "对相邻的门做什么？");
        if (choice is null)
            return;

        var candidate = candidates.Single(candidate => candidate.Option.Id == choice);
        if (candidate.Interact)
        {
            BeginInteractionStep();
            actions.BeginEffectInteraction(figureId, candidate.Target, state);
        }
        else
            state.Changed |= actions.DamageEffectDoor(candidate.Target, damage, Audience, state.Window.AttackId, DamageOrigin) > 0;
    }

    private bool InteractsAsHero() => Arg("asHero").ValueKind == System.Text.Json.JsonValueKind.True;

    private void ChooseInteract()
    {
        var figureId = InteractionFigure() ?? throw new OperationError("请选择本方在场的棋子");
        var asHero = InteractsAsHero();
        var bonusSuccesses = Number("bonusSuccesses", 0, fallback: 0);
        BeginInteractionStep();
        new BoardActions(rules.Room, Board, Seat, default, rules)
            .ChooseEffectInteraction(figureId, state, asHero, bonusSuccesses);
    }

    private void OpenAdjacentUnlockedDoor()
    {
        if (FigureTarget() is not { } figure)
            return;

        var doors = new BoardActions(rules.Room, Board, Seat, default, rules)
            .AdjacentClosedDoors(figure)
            .Where(door => Board.DoorObjects.GetValueOrDefault(door.Id)?.Locked != true
                && DoorObjects.OpeningBlockReason(rules.Room, Board, door, Seat, figure) is null)
            .ToArray();
        var choice = Pick("door.open", doors.Select(door => new ChoiceOptionView(door.Id, DoorLabel.ForLog(rules.Room, Board, door)))
            .ToArray(), "打开哪扇相邻的门？");
        if (choice is null)
            return;

        var selected = doors.Single(door => door.Id == choice);
        DoorObjects.Open(Board, selected);
        rules.Log("door.open", $"打开{DoorLabel.ForLog(rules.Room, Board, selected)}", Audience,
            changes: [new("door.open", DoorId: selected.Id)]);
        state.Changed = true;
    }

    private void Interact()
    {
        if (InteractionFigure() is not { } figureId)
            return;
        if (Target() is not { } target)
            return;
        var interactionTarget = target.Kind switch
        {
            "figure" or "token" or "door" => new AttackTarget(target.Kind, target.Id),
            _ => throw new OperationError("互动目标必须是棋子、标记物或门")
        };

        var asHero = InteractsAsHero();
        var bonusSuccesses = Number("bonusSuccesses", 0, fallback: 0);
        BeginInteractionStep();
        new BoardActions(rules.Room, Board, Seat, default, rules)
            .BeginEffectInteraction(figureId, interactionTarget, state, asHero, bonusSuccesses);
    }

    private void BeginInteractionStep()
    {
        // 互动待选和 interact.after 响应结束后，共享互动流程接着执行剩余步骤。
        CompleteStep();
        state.Changed = true;
        waitingForHooks = true;
    }
}
