using System.Globalization;
using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed record AttackModifierOption(string Id, string Label, int? Reach, int Damage = 0,
    int RecoverStrain = 0, int Cleave = 0, int Pierce = 0, string? ConditionId = null, SurgeDef? Ability = null);

internal sealed partial class EffectExecution
{
    internal const string ResourceContinuation = "content.effect.resumeAfterResource";
    private bool resourceStarted;

    internal static void ContinueAfterResource(RuleBatchContext rules, RuleTrigger trigger)
    {
        var state = trigger.Data!.Value.Deserialize<EffectContinuation>(Database.Json)!;
        new EffectExecution(rules, state).Continue();
    }

    private static readonly Dictionary<string, Action<EffectExecution>> Operations = new(StringComparer.Ordinal)
    {
        ["if"] = effect => effect.Branch(),
        ["sequence"] = effect => effect.Insert(effect.Read<EffectOp[]>("operations")!),
        ["resolveAbility"] = effect => effect.ResolveAbility(),
        ["choose"] = effect => effect.Choose(),
        ["repeatChoice"] = effect => effect.RepeatChoice(),
        ["consumeChoice"] = effect => effect.ConsumeChoice(),
        ["chooseTargets"] = effect => effect.ChooseTargets(),
        ["forEachTarget"] = effect => effect.ForEach(),
        ["forEachSeat"] = effect => effect.ForEachSeat(),
        ["score"] = effect => effect.Score(),
        ["collectTargets"] = effect => effect.CollectTargets(),
        ["discardCarried"] = effect => effect.ReleaseCarried(drop: false),
        ["dropCarried"] = effect => effect.ReleaseCarried(drop: true),
        ["pickUpToken"] = effect => effect.PickUpToken(),
        ["changeToken"] = effect => effect.ChangeToken(),
        ["swapTokens"] = effect => effect.SwapTokens(),
        ["tokenToUnit"] = effect => effect.TokenToUnit(),
        ["removeMissionUnit"] = effect => effect.RemoveMissionUnit(),
        ["discardFigure"] = effect => effect.DiscardFigure(),
        ["placeHiddenTokens"] = effect => effect.PlaceHiddenTokens(),
        ["markOnce"] = effect => effect.Mark(),
        ["emitStorySignal"] = effect => effect.EmitStorySignal(),
        ["revealStoryEvent"] = effect => effect.RevealStoryEvent(),
        ["recordAttackFlag"] = effect => effect.RecordAttackFlag(),
        ["replaceAttackTarget"] = effect => effect.ReplaceAttackTarget(),
        ["waiveInteractionAction"] = effect => effect.Output("waiveInteractionAction"),
        ["replaceTestAttribute"] = effect => effect.Output("replaceTestAttribute", ("attribute", effect.ArgText("attribute"))),
        ["discardSupplyCrate"] = effect => effect.Output("discardSupplyCrate"),
        ["discardSupplyDraw"] = effect => effect.DiscardSupplyDraw(),
        ["changeMarker"] = effect => effect.ChangeMarker(),
        ["distributePowerMarkers"] = effect => effect.DistributePowerMarkers(),
        ["distributeDamage"] = effect => effect.DistributeDamage(),
        ["distributeStrain"] = effect => effect.DistributeStrain(),
        ["transferMarker"] = effect => effect.TransferMarker(),
        ["readMarker"] = effect => effect.ReadMarker(),
        ["spendMarker"] = effect => effect.SpendMarker(),
        ["spendMarkerForRoll"] = effect => effect.SpendMarkerForRoll(),
        ["resource"] = effect => effect.Resource(),
        ["payOpponentScore"] = effect => effect.PayOpponentScore(),
        ["transferScore"] = effect => effect.TransferScore(),
        [ResourceIncrease.Reduction] = effect => effect.Output(ResourceIncrease.Reduction, ("amount", effect.Number("amount", 1))),
        ["modifyThreatLevel"] = effect => effect.ModifyThreatLevel(),
        ["modifyStat"] = effect => effect.ModifyStat(),
        ["ignoreMovementCost"] = effect => effect.IgnoreMovementCost(),
        ["grantMobile"] = effect => effect.GrantMobile(),
        ["move"] = effect => effect.Move(),
        ["interact"] = effect => effect.Interact(),
        ["chooseInteract"] = effect => effect.ChooseInteract(),
        ["searchSupplyCrate"] = effect => effect.SearchSupplyCrate(),
        ["chooseDoorAction"] = effect => effect.ChooseDoorAction(),
        ["openAdjacentUnlockedDoor"] = effect => effect.OpenAdjacentUnlockedDoor(),
        ["closeDoor"] = effect => effect.CloseDoor(),
        ["openDoor"] = effect => effect.OpenDoor(),
        ["pushToken"] = effect => effect.PushToken(),
        ["flipToken"] = effect => effect.FlipToken(),
        ["drawPoolToken"] = effect => effect.DrawPoolToken(),
        ["hidePoolTokens"] = effect => effect.HidePoolTokens(),
        ["place"] = effect => effect.Place(),
        ["pushOutsideRegion"] = effect => effect.PushOutsideRegion(),
        ["placeToken"] = effect => effect.PlaceToken(),
        ["placeGroupNearDeployment"] = effect => effect.PlaceGroupNearDeployment(),
        ["reinforceAdjacent"] = effect => effect.ReinforceAdjacent(),
        ["redeployDefeatedFigure"] = effect => effect.RedeployDefeatedFigure(),
        ["extraMovement"] = effect => effect.ExtraMovement(),
        ["setActivationLimits"] = effect => effect.SetActivationLimits(incapacitate: false),
        ["limitActivationActions"] = effect => effect.LimitActivationActions(),
        ["setActivationActionAvailability"] = effect => effect.SetActivationActionAvailability(),
        ["suppressAbilities"] = effect => effect.SuppressAbilities(),
        ["allowRepeatSpecialAction"] = effect => effect.AllowRepeatSpecialAction(),
        ["allowMultipleAttacks"] = effect => effect.AllowMultipleAttacks(),
        ["incapacitate"] = effect => effect.SetActivationLimits(incapacitate: true),
        ["extraAction"] = effect => effect.ExtraAction(),
        ["insertAction"] = effect => effect.InsertAction(),
        ["waitForInsertedActions"] = effect => effect.WaitForInsertedActions(),
        ["claimInitiative"] = effect => effect.ClaimInitiative(),
        ["waitForReadyLead"] = effect => effect.WaitForReadyLead(),
        ["setRoundInitiative"] = effect => effect.SetRoundInitiative(),
        ["prioritizeNextActivation"] = effect => effect.PrioritizeNextActivation(),
        ["passActivationTurn"] = effect => effect.PassActivationTurn(),
        ["chooseNextActivationGroup"] = effect => effect.ChooseNextActivationGroup(),
        ["setNextActivationGroup"] = effect => effect.SetNextActivationGroup(),
        ["setRegularActivation"] = effect => effect.SetRegularActivation(),
        ["extraActivation"] = effect => effect.ExtraActivation(),
        ["insertGroupActivation"] = effect => effect.InsertGroupActivation(),
        ["insertCompanionActivation"] = effect => effect.InsertCompanionActivation(),
        ["deploy"] = effect => effect.Deploy(),
        ["reserveDeploymentGroup"] = effect => effect.ReserveDeploymentGroup(),
        ["reserveDeploymentGroups"] = effect => effect.ReserveDeploymentGroups(),
        ["reserveDeploymentBatches"] = effect => effect.ReserveDeploymentBatches(),
        ["selectOpenDeploymentGroups"] = effect => effect.SelectOpenDeploymentGroups(),
        ["validateRoster"] = effect => effect.ValidateRoster(),
        ["addOpenDeploymentGroup"] = effect => effect.AddOpenDeploymentGroup(),
        ["addEarnedVillainOpenGroup"] = effect => effect.AddEarnedVillainOpenGroup(),
        ["deployTemporaryUnit"] = effect => effect.DeployTemporaryUnit(),
        ["deployOpenGroupFree"] = effect => effect.DeployOpenGroupFree(),
        ["openDeploymentWindow"] = effect => effect.OpenDeploymentWindow(),
        ["setDeploymentGroupRestrictions"] = effect => effect.SetDeploymentGroupRestrictions(),
        ["showDeploymentRoster"] = effect => effect.ShowDeploymentRoster(),
        ["revealOpenDeploymentGroups"] = effect => effect.RevealOpenDeploymentGroups(),
        ["setOpenDeploymentEligibility"] = effect => effect.SetOpenDeploymentEligibility(),
        ["createDeploymentGroup"] = effect => effect.CreateDeploymentGroup(),
        ["deployWithSurge"] = effect => effect.DeployWithSurge(),
        ["deployCompanion"] = effect => effect.DeployCompanion(),
        ["placeSharedCompanion"] = effect => effect.PlaceSharedCompanion(),
        ["deploySeatCompanion"] = effect => effect.DeploySeatCompanion(),
        ["returnGroup"] = effect => effect.ReturnGroup(),
        ["exchangeGroupReadiness"] = effect => effect.ExchangeGroupReadiness(),
        ["exhaustGroup"] = effect => effect.ExhaustGroup(),
        ["setGroupController"] = effect => effect.SetGroupController(),
        ["replaceActivation"] = effect => effect.ReplaceActivation(),
        ["finishAgenda"] = effect => effect.FinishAgenda(),
        ["grantRoundAction"] = effect => effect.GrantAction(),
        ["grantActivationAction"] = effect => effect.GrantAction(activationOnly: true),
        ["drawCampaignAgenda"] = effect => effect.DrawCampaignAgenda(),
        ["consumeCampaignReward"] = effect => effect.ConsumeCampaignReward(),
        ["removeCampaignReward"] = effect => effect.RemoveCampaignReward(),
        ["grantCampaignResource"] = effect => effect.GrantCampaignResource(),
        ["chooseCampaignCreditPayment"] = effect => effect.ChooseCampaignCreditPayment(),
        ["searchCommandByFigureName"] = effect => effect.SearchCommandByFigureName(),
        ["borrowCommand"] = effect => effect.BorrowCommand(),
        ["attachCommandToEnemyGroup"] = effect => effect.AttachCommandToEnemyGroup(),
        ["attachToGroup"] = effect => effect.AttachToGroup(),
        ["chooseGroupAttachment"] = effect => effect.ChooseGroupAttachment(),
        ["exhaust"] = effect => effect.ExhaustCard(),
        ["discard"] = effect => effect.DiscardCard(),
        ["card.move"] = effect => effect.MoveCard(),
        ["chooseMoveCard"] = effect => effect.ChooseMoveCard(),
        ["inspectBothCommandTops"] = effect => effect.InspectBothCommandTops(),
        ["inspectCommandTop"] = effect => effect.InspectCommandTop(),
        ["discardRandomCommands"] = effect => effect.DiscardRandomCommands(),
        ["removeOpponentCommandDiscard"] = effect => effect.RemoveOpponentCommandDiscard(),
        ["discardCommandTop"] = effect => effect.DiscardCommandTop(),
        ["claimTerminals"] = effect => effect.ClaimTerminals(),
        ["preventMutualAttacks"] = effect => effect.PreventMutualAttacks(),
        ["reduceOpponentControl"] = effect => effect.ReduceOpponentControl(),
        ["preventCommandDraw"] = effect => effect.PreventCommands(draw: true),
        ["preventOpponentCommands"] = effect => effect.PreventCommands(draw: false),
        ["revealCommandForScore"] = effect => effect.RevealCommandForScore(),
        [CommandDrawContinuation] = effect => effect.SearchOnDraw(),
        ["drawCommands"] = effect => effect.DrawCommands(),
        ["returnRandomCommand"] = effect => effect.ReturnRandomCommand(),
        ["redrawSourceCommand"] = effect => effect.RedrawSourceCommand(),
        ["redrawCommandHand"] = effect => effect.RedrawCommandHand(),
        ["offerCommandDiscard"] = effect => effect.OfferCommandDiscard(),
        ["inspectCommandHand"] = effect => effect.InspectCommandHand(),
        ["returnExchangePayment"] = effect => effect.ReturnExchangePayment(),
        ["exchangeCommandDiscards"] = effect => effect.ExchangeCommandDiscards(),
        ["chooseSupplyCard"] = effect => effect.ChooseSupplyCard(),
        ["chooseSupplyPair"] = effect => effect.ChooseSupplyPair(),
        ["replaceSupplyDraw"] = effect => effect.ReplaceSupplyDraw(),
        ["draw"] = effect => effect.Draw(),
        ["peekDeck"] = effect => effect.PeekDeck(),
        ["searchDeck"] = effect => effect.SearchDeck(),
        ["readyCard"] = effect => effect.ReadyCard(),
        ["arrangeDeck"] = effect => effect.ArrangeDeck(),
        ["readyGroup"] = effect => effect.ReadyGroup(),
        ["reveal"] = effect => effect.Reveal(),
        ["returnCard"] = effect => effect.ReturnCard(),
        ["roll"] = effect => effect.Roll(),
        ["test"] = effect => effect.Test(),
        ["missionRoute"] = effect => effect.Route(),
        ["modifyCost"] = effect => effect.ModifyCost(),
        ["replaceDefeat"] = effect => effect.ReplaceDefeat(),
        ["damage"] = effect => effect.Damage(),
        ["destroyToken"] = effect => effect.RemoveToken("destroyed", "摧毁"),
        ["removeToken"] = effect => effect.RemoveToken("removed", "移除"),
        ["strain"] = effect => effect.SufferStrain(),
        ["recover"] = effect => effect.Recover(),
        ["restoreHeroFace"] = effect => effect.RestoreHeroFace(),
        ["setConditionImmunity"] = effect => effect.SetConditionImmunity(),
        ["setDamageImmunity"] = effect => effect.SetDamageImmunity(),
        ["replaceAppliedCondition"] = effect => effect.ReplaceAppliedCondition(),
        ["gainConditions"] = effect => effect.GainConditions(),
        ["applyCondition"] = effect => effect.ApplyCondition(),
        ["discardConditionOrPower"] = effect => effect.DiscardConditionOrPower(),
        ["removeCondition"] = effect => effect.RemoveCondition(),
        ["removeAllConditions"] = effect => effect.RemoveAllConditions(),
        ["defeat"] = effect => effect.Defeat(),
        ["reduceDefeatPoints"] = effect => effect.ReduceDefeatPoints(),
        ["doubleDefeatPoints"] = effect => effect.DoubleDefeatPoints(),
        ["setAsideGroup"] = effect => effect.SetAsideGroup(),
        ["deployAsideGroup"] = effect => effect.DeployAsideGroup(),
        ["placeSecretMarkers"] = effect => effect.PlaceSecretMarkers(),
        ["revealSecretMarkers"] = effect => effect.RevealSecretMarkers(),
        ["addCleave"] = effect => effect.AddCleave(),
        ["addBlast"] = effect => effect.AddBlast(),
        ["reduceBlast"] = effect => effect.ReduceBlast(),
        ["cleave"] = effect => effect.AreaDamageOutput(),
        ["blast"] = effect => effect.AreaDamageOutput(),
        ["damageAroundAttackTarget"] = effect => effect.DamageAroundAttackTarget(),
        ["addDie"] = effect => effect.AttackOutput(),
        ["setAttackDiceChoice"] = effect => effect.AttackOutput(),
        ["revealDeploymentGroup"] = effect => effect.RevealDeploymentGroup(),
        ["replaceAttackDiceFromOpenGroup"] = effect => effect.ReplaceAttackDiceFromOpenGroup(),
        ["setDiceFromAttribute"] = effect => effect.AttackOutput(),
        ["removeDie"] = effect => effect.RemoveAttackDice(),
        ["rerollDie"] = effect => effect.RerollDice(),
        ["chooseReplacementFace"] = effect => effect.ChooseReplacementFace(),
        ["removeRerolledResult"] = effect => effect.RemoveRerolledResult(),
        ["removeDefenseDieResult"] = effect => effect.RemoveDefenseDieResult(),
        ["chooseDieFace"] = effect => effect.ChooseDieFace(),
        ["replaceDie"] = effect => effect.ReplaceAttackDie(),
        ["addSurge"] = effect => effect.AttackOutput(),
        ["addSurgesFromCarriedWeapons"] = effect => effect.AddSurgesFromCarriedWeapons(),
        ["addSurgeFromFigure"] = effect => effect.AddSurgeFromFigure(),
        ["shareFigureSurges"] = effect => effect.ShareFigureSurges(),
        ["ignoreFiguresForActivation"] = effect => effect.IgnoreFiguresForActivation(),
        ["modifyAttackSight"] = effect => effect.ModifyAttackSight(),
        ["modifyAttack"] = effect => effect.ModifyAttack(),
        ["modifyRoll"] = effect => effect.AttackOutput(),
        ["convertRoll"] = effect => effect.AttackOutput(),
        ["lockAttackResults"] = effect => effect.AttackOutput(),
        ["allowPowerMarker"] = effect => effect.PowerMarkerPermission(),
        ["convertPowerMarker"] = effect => effect.PowerMarkerPermission(),
        ["suppressAttackKeyword"] = effect => effect.SuppressAttackKeyword(),
        ["modifySurgeUses"] = effect => effect.AttackOutput(),
        ["pierce"] = effect => effect.AttackOutput(),
        ["reducePierce"] = effect => effect.AttackOutput(),
        ["replaceDamage"] = effect => effect.ReplaceDamage(),
        ["requireAttackAccuracy"] = effect => effect.RequireAttackAccuracy(),
        ["forceAttackMiss"] = effect => effect.ForceAttackMiss(),
        ["extraAttack"] = effect => effect.ExtraAttack()
    };

    private void Branch() => Insert(Read<EffectOp[]>(Matches(Read<ConditionExpr>("condition")) ? "then" : "else") ?? []);

    private void ResolveAbility()
    {
        if (Step.FinishAbility is { } completion)
        {
            var start = rules.AppendedHookIndex;
            EnqueueCompletion(completion, Step.AbilityId);
            WaitForAppendedHooks(start, EffectRuntime.AbilityContinuationId);
            return;
        }
        if (Step.AbilityDepth >= 8)
            throw new OperationError("能力引用嵌套超过上限");
        var id = ArgText("effectId")!;
        var ability = rules.Room.Package.Effects!.Single(effect => effect.Id == id);
        if (!Matches(ability.Conditions))
            return;

        var target = Read<TargetSpec>("target") ?? ability.Target;
        var range = Arg("range");
        if (range.ValueKind != JsonValueKind.Undefined)
            target = (target ?? throw new OperationError("范围覆盖需要被引用能力声明目标")) with { Range = range.GetInt32() };

        var times = Number("times", minimum: 1, fallback: 1);
        if (times > 8)
            throw new OperationError("能力引用的重复次数超过上限");
        if (Arg("perActivation") is { ValueKind: JsonValueKind.Number } limit
            && Board.Activation?.Id is { } activationId)
        {
            var figureId = Step.DefaultTarget ?? Source.FigureId
                ?? throw new OperationError("单位能力的激活限次覆盖需要棋子来源");
            var useId = EffectRuntime.InstanceId(rules.Room.Package.Id, ability.Id, figureId);
            var uses = Board.Effects.Uses.Count(use => use.EffectId == useId && use.Activation == activationId);
            times = Math.Min(times, limit.GetInt32() - uses);
            if (times <= 0)
                return;
            for (var use = 0; use < times; use++)
                Board.Effects.Uses.Add(new(useId, Board.Round, activationId));
        }
        // 每次引用单独结束。原编号随嵌套选择、攻击和存档一起保留，费用仍只收外层。
        var steps = new List<EffectStep>();
        for (var i = 0; i < times; i++)
        {
            steps.AddRange(ability.Operations.Select(operation => new EffectStep(operation,
                Step.DefaultTarget, target, Step.AbilityDepth + 1, Seat: Step.Seat, AbilityId: id)));
            if (ability.Completion is not null)
                steps.Add(Step with { AbilityId = id, FinishAbility = ability.Completion });
        }
        state.Steps.InsertRange(1, steps);
    }

    private void Choose()
    {
        if (ResolveChoiceSeat() is not { } choosingSeat)
            return;
        if (TryChooseRerollDie(choosingSeat))
            return;
        var key = "choice." + ArgText("choiceId");
        // 新页面把已选目标随发动一起提交，入队前已按当前棋盘校验。旧页面仍在付费后提问。
        if (HasOpeningTarget && state.Window.Values?.GetValueOrDefault("activation.target")
            is { ValueKind: JsonValueKind.String } selectedTarget)
        {
            state.Values[key] = selectedTarget;
            state.Changed = true;
            return;
        }
        var value = Arg("source");
        var excluded = ExcludedChoiceOption();
        var oncePerOption = Arg("oncePerOption").ValueKind == JsonValueKind.True;
        var used = oncePerOption ? state.UsedChoiceOptions.GetValueOrDefault(key) : null;
        bool IsAvailable(string id) => id != excluded && used?.Contains(id) != true;
        ChoiceOptionView WithRangeCenter(ChoiceOptionView option)
        {
            // 固定选项也能指定范围中心。只标选择方看得到的中心，不标范围内的受影响对象。
            if (option.Id.StartsWith("mission.token.", StringComparison.Ordinal) && Board.Story is { } story
                && state.Steps.Skip(1).Any(step => step.Operation.Arguments?.GetValueOrDefault("target")
                    is { ValueKind: JsonValueKind.Object } target && target.TryGetProperty("anchor", out var anchor)
                    && anchor.ValueKind == JsonValueKind.String && anchor.GetString() == key)
                && SpatialObject(option.Id) is { } marker && StoryVisibility.CanSeeToken(story, marker.Id, choosingSeat)
                && !Board.Interaction.Carriers.ContainsKey(marker.Id))
                return option with { Cell = marker.Point.Cell, TokenId = marker.Id };
            return option;
        }

        var source = value.ValueKind == JsonValueKind.Array ? null : value.Deserialize<TargetSpec>(Database.Json)!;
        var options = source is null
            ? value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String ||
                    !item.TryGetProperty("condition", out var condition) || Matches(condition.Deserialize<ConditionExpr>(Database.Json)))
                .Select(item => item.ValueKind == JsonValueKind.String
                    ? new ChoiceOptionView(item.GetString()!, item.GetString()!)
                    : new ChoiceOptionView(item.GetProperty("id").GetString()!, item.GetProperty("label").GetString()!))
                .Where(option => IsAvailable(option.Id)).Select(WithRangeCenter).ToArray()
            : ChooseTargetOptions(source, IsAvailable, choosingSeat);

        var prompt = ArgText("prompt")!;
        if (prompt == "选择目标" && choosingSeat == Seat)
        {
            // 只向发动者复述本次能力，交由另一席选择时不能带出私有来源。
            var action = Definition.Hint?.TextZh ?? Definition.TextZh;
            if (!string.IsNullOrWhiteSpace(action) && action != prompt)
                prompt = $"{action.Trim()}选哪个目标？";
        }
        string? promptFigureId = null;
        if (DefaultTarget is { } targetId
            && Stories.StoryVisibility.CanSeeFigure(Board, targetId, Seat)
            && Stories.StoryVisibility.CanSeeFigure(Board, targetId, choosingSeat)
            && Board.Figures.Find(figure => figure.Id == targetId) is { X: { } x, Y: { } y } figure)
        {
            prompt = $"{GroupDisplay.InSentence(rules.Room, Board, figure, Seat)}（{CellLabel.For(x, y)}） · {prompt}";
            promptFigureId = figure.Id;
        }
        var remember = ArgText("remember");
        var cardId = remember is "card" or "campaignHero" ? Source.CardId : null;
        var previous = cardId is not null ? CardChoice(cardId, key)?.Value
            : oncePerOption ? null : PreviousChoice(key);
        // 轮初选择只在本轮首次匹配的激活中消费。消费后后续激活应跳过选择，
        // 否则必选项会再次弹出并错误地要求重新选择。
        if (previous is null && remember == "round"
            && state.Trigger.Timing != Definition.Timing[0])
            return;
        string? HeroId(string id) => Board.Figures.Find(figure => figure.Id == id) is { } figure
            ? Board.Story?.HeroIdsByGroup.GetValueOrDefault(figure.GroupId) : null;

        // 每次建房都会重建棋子。只按存档英雄编号恢复，原英雄不在候选中时不能改选别人。
        var retained = remember == "campaignHero" && cardId is not null && previous is null
            && FindCard(null)?.Card.OwnedCardId is { } ownedId
            ? rules.Story?.TryActiveCampaign()?.OwnedCards.FirstOrDefault(card => card.Id == ownedId)
                ?.AgendaHeroChoices?.GetValueOrDefault(ArgText("choiceId")!) : null;
        var choice = retained is not null ? options.FirstOrDefault(option => HeroId(option.Id) == retained)?.Id
            : previous is not null && options.Any(option => option.Id == previous)
            ? previous
            : Pick("choose", options, prompt, always: true, optional: !Arg("required").GetBoolean(),
                choosingSeat: choosingSeat, figureId: promptFigureId,
                hideOptionCount: source is not null && MayIncludePrivateTargets(source));
        if (rules.IsPaused)
            return;
        if (oncePerOption)
        {
            // 跳过一枚棋子时，后续分支不能沿用上一枚棋子的选择。
            state.Values[key] = JsonSerializer.SerializeToElement(choice);
            if (choice is not null)
            {
                used ??= state.UsedChoiceOptions[key] = [];
                used.Add(choice);
                state.Changed = true;
            }
            return;
        }
        if (choice is not null)
        {
            state.Values[key] = JsonSerializer.SerializeToElement(choice);
            state.Changed = true;
        }
        if ((cardId is not null || Definition.Timing.Length > 1) && (previous is null || choice != previous))
        {
            Board.Effects.Choices.RemoveAll(item => item.Key == key && (cardId is null
                ? item.CardId is null && item.EffectId == Source.Id && item.Seat == Seat
                : item.CardId == cardId));
            if (choice is not null)
                Board.Effects.Choices.Add(new(Source.Id, Seat, key, choice, state.Trigger.Timing,
                    Board.Round, Board.Activation?.Id, state.Window.AttackId,
                    PersistForTask: remember is "task" or "card" or "campaignHero")
                {
                    PersistForRound = remember == "round",
                    CampaignHeroId = remember == "campaignHero" ? HeroId(choice) : null,
                    CardId = cardId
                });
        }
    }

    private void RepeatChoice()
    {
        if (rules.Story?.AllowsHook(state.Trigger.Timing) == false || ResolveChoiceSeat() is not { } choosingSeat)
            return;

        var available = Read<RepeatChoiceOption[]>("options")!.Where(option => Matches(option.Condition)).ToArray();
        var options = available.Select(option => new ChoiceOptionView(option.Id, option.Label)).ToArray();
        var selected = Pick("repeatChoice", options, ArgText("prompt")!, optional: true, choosingSeat: choosingSeat, skipLabel: "跳过并结束选择");
        if (selected is null)
            return;

        // 选中分支先完整结算。下一次经过此操作时按更新后的桌面重新算候选。
        Insert([.. available.Single(option => option.Id == selected).Operations, Step.Operation]);
    }

    private void ConsumeChoice()
    {
        var key = "choice." + ArgText("choiceId");
        var removed = Board.Effects.Choices.RemoveAll(item => item.EffectId == Source.Id
            && item.Seat == Seat && item.Key == key && item.PersistForRound
            && item.Round == Board.Round);
        state.Changed |= removed > 0;
    }

    private int SelectionLimit()
    {
        if (ArgText("maxCount") != "printedAttackDice")
            return Number("maxCount", 1);
        if (Board.Figures.Find(f => f.Id == Reference("attack.attacker") && EffectRuntime.InPlay(f)) is not { } attacker)
            return 0;
        // 本次掷骰可能有临时增减，按攻击者当前面的基础骰池计数。
        var attack = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, attacker), attacker.IsWounded).Attack;
        return attack.DiceChoice?.Count ?? attack.Dice.Length;
    }

    private void ChooseTargets()
    {
        if (ResolveChoiceSeat() is not { } chooser)
            return;
        var target = Read<TargetSpec>("target")!;
        var candidates = Candidates(target, limit: true, targetable: true);
        if (chooser != Seat)
            candidates = candidates.Where(item => item.Figure is not null
                && StoryVisibility.CanSeeFigure(Board, item.Id, chooser)).ToArray();
        var selected = new List<string>();
        var maxCount = Math.Min(SelectionLimit(), candidates.Length);
        for (var index = 0; index < maxCount; index++)
        {
            var options = candidates.Where(candidate => !selected.Contains(candidate.Id))
                .Select(item => item.Figure is { X: int x, Y: int y }
                    ? new ChoiceOptionView(item.Id, item.Label) { Cell = new(x, y) }
                    : TargetOption(item)).ToArray();
            // 现有待选一次提交一项。已选编号随续跑状态保存并从下次候选排除。
            var choice = Pick($"chooseTargets:{index}", options, ArgText("prompt")!, optional: true,
                choosingSeat: chooser, hideOptionCount: MayIncludePrivateTargets(target), skipLabel: "不再选目标");
            if (rules.IsPaused)
                return;
            if (choice is null)
                break;
            selected.Add(choice);
        }

        var key = ArgText("storeAs")!;
        state.Values[key] = JsonSerializer.SerializeToElement(selected, Database.Json);
        // 后续伤害可能移除目标，保留当时实际选择的数量。
        state.Values[key + ".count"] = JsonSerializer.SerializeToElement(selected.Count);
        state.Changed |= selected.Count > 0;
    }

    private string? ExcludedChoiceOption() => ArgText("excludeChoiceId") is { } choiceId
        ? EffectRuntime.Text(Value("choice." + choiceId)) : null;

    private ChoiceOptionView[] ChooseTargetOptions(TargetSpec source, Func<string, bool> isAvailable, string choosingSeat)
    {
        var candidates = Candidates(source, limit: false, targetable: true).Where(item => isAvailable(item.Id)
            && (item.Figure is null || Stories.StoryVisibility.CanSeeFigure(Board, item.Id, choosingSeat)));
        // 付款前和付款后都只列能一起攻击同一目标的搭档。
        if (SharedTargetChoice() is { } shared)
        {
            var key = "choice." + ArgText("choiceId");
            candidates = candidates.Where(item => HasRequiredCandidate(state with
            {
                Values = new(state.Values) { [key] = JsonSerializer.SerializeToElement(item.Id) },
                Steps = [new(shared, null)]
            }));
        }
        if ((HasOpeningTarget || Definition.Cost?.Type == "surge") && RecoveryOnly())
            candidates = candidates.Where(item => item.Figure is { } figure && CanRepair(figure));
        if (Arg("maxCost").ValueKind != JsonValueKind.Undefined)
        {
            var limit = Number("maxCost");
            candidates = candidates.Where(item => item.Kind switch
            {
                "deploymentGroup" => DeploymentCost(item.Id) <= limit,
                "figure" or "hero" => FigureUnitCost(item) is { } cost && cost <= limit,
                _ => true
            });
        }
        return candidates.Take(source.Limit ?? int.MaxValue)
            .Select(item =>
            {
                var option = TargetOption(item, choosingSeat);
                if (choosingSeat != "p1" || source.SurgeDeployment is null)
                    return option;
                // 电候选已通过预算和落位检查。启动能力已付的电算在总价内。
                var reinforce = source.SurgeDeployment is "reinforce" or "reinforceAtPoint";
                var order = StatusDeploymentOrder.Automatic(item.Id, reinforce);
                var unit = rules.Room.Package.Units.Single(unit => unit.Id == item.UnitDefId);
                var cost = order.PrintedCost(unit);
                var members = Board.Figures.Where(figure => figure.GroupId == item.Id).ToArray();
                return option with
                {
                    Deployment = new(item.Id, unit.Id, order.CostKind, "surge", members.Count(StatusDeployment.IsOnMap),
                        members.Length, cost, cost) { ActualCost = cost, Shortfall = 0, Prepaid = PaidSurges }
                };
            }).ToArray();
    }

    private int DeploymentCost(string id)
    {
        var unitId = Board.Groups.Find(group => group.Id == id)?.UnitDefId
            ?? rules.Room.Package.Scenarios.FirstOrDefault(item => item.Id == rules.Room.ScenarioId)?.Script?.Setup?.Groups
                .FirstOrDefault(group => group.Ref == id)?.UnitDefId;
        return rules.Room.Package.Units.FirstOrDefault(unit => unit.Id == unitId)?.Cost ?? int.MaxValue;
    }

    private int? FigureUnitCost(EffectTarget target)
    {
        if (target.Figure is not { } figure)
            return null;
        if (Board.Groups.Find(group => group.Id == figure.GroupId)?.IsCompanion == true)
            return 0;
        var unit = rules.Room.Package.Units.FirstOrDefault(item => item.Id == figure.UnitDefId);
        return unit is { Figures: 1 } ? unit.Cost : unit?.ReinforceCost;
    }

    // 同一实例在不同窗口可引用已完成的选择。目标型待选仍用当前候选重新校验。
    private string? PreviousChoice(string key) => Definition.Timing.Length > 1
        ? Board.Effects.Choices.Find(item => item.CardId is null && item.EffectId == Source.Id && item.Seat == Seat && item.Key == key
            && item.IsCurrent(Board)
            && (item.PersistForTask || item.PersistForRound
                || item.Timing != state.Trigger.Timing && item.AttackId == state.Window.AttackId))?.Value
        : null;

    private EffectChoiceMemory? CardChoice(string cardId, string key) =>
        Board.Effects.Choices.Find(item => item.CardId == cardId && item.Key == key);

    private void ForEach()
    {
        var spec = Read<TargetSpec>("target") ?? (DefaultTarget is null
            ? Definition.Target! : new("context") { Selector = "iteration.target" });
        var order = ArgText("order");
        var targets = order == "selection"
            ? OrderedSelection(spec) : Candidates(spec, limit: true, targetable: true);
        if (order is not (null or "selection"))
            targets = Foremost(targets, order);
        if (targets.Length > Number("limit", 1))
            throw new OperationError("效果的遍历目标超过上限");
        var operations = Read<EffectOp[]>("operations")!;
        // 同一次命中只展开目标，不按实例编号决定谁先全灭。不同炮台各自进入一次内层遍历。
        int? shared = rules.Room.Mode == "skirmish" && order is null
            && operations is [{ Type: "damage" or "defeat" or "strain" }] ? rules.DamageStep : null;
        state.Steps.InsertRange(1, targets.SelectMany(target => operations.Select(operation =>
            new EffectStep(operation, target.Id, AbilityDepth: Step.AbilityDepth, Seat: Step.Seat,
                AbilityId: Step.AbilityId, DamageStep: shared,
                DamageHookStart: shared is not null && operation.Type == "damage" ? rules.AppendedHookIndex : null))));
    }

    private EffectTarget[] OrderedSelection(TargetSpec spec)
    {
        if (Value(spec.Selector) is not { ValueKind: JsonValueKind.Array } selection)
            return [];
        var candidates = Candidates(spec, limit: false, targetable: true).ToDictionary(target => target.Id, StringComparer.Ordinal);
        return selection.EnumerateArray().Select(EffectRuntime.Text).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(id => candidates.GetValueOrDefault(id)).OfType<EffectTarget>()
            .Take(spec.Limit ?? int.MaxValue).ToArray();
    }

    private void EmitStorySignal()
    {
        if (rules.Story?.IsEnded != false)
            return;

        var figureReference = ArgText("figure");
        var figureId = figureReference is null ? null : Reference(figureReference);
        // 省略发起棋子表示场景信号。明确指定的引用失效时仍跳过。
        if (figureReference is not null && !Board.Figures.Any(figure => figure.Id == figureId))
            return;

        // 剧情可发出待选。排入规则队列，让本效果先完成自己的操作。
        var signal = new StorySignal(ArgText("id")!, figureId, state.Trigger.ParentTiming);
        rules.EnqueueContinuation(StoryBatch.SignalTiming, JsonSerializer.SerializeToElement(signal, Database.Json),
            signal.ParentTiming);
        state.Changed = true;
    }

    private void RevealStoryEvent()
    {
        if (rules.Story is not { } story)
            return;

        var events = story.RevealableEvents();
        var options = events.Select(item => new ChoiceOptionView(item.Id, ContentName.Display(item.Name, item.NameZh)))
            .ToArray();
        var selected = Pick("revealStoryEvent", options, ArgText("prompt") ?? "公开哪项任务事件？",
            always: true, choosingSeat: "p1", hideOptionCount: true);
        if (selected is null)
            return;

        story.RevealEvent(selected);
        var choice = options.Single(item => item.Id == selected);
        rules.Log("story.revealEvent", $"指挥官方公开任务事件「{choice.Label}」。");
        state.Changed = true;
    }

    private void RecordAttackFlag()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            return;
        var flag = Source.Flag(ArgText("key")!);
        if (!attack.Flags.Contains(flag))
        {
            Board.Attack = attack with { Flags = [.. attack.Flags, flag] };
            state.Changed = true;
        }
    }

    internal bool HasSharedAttackMarkCapacity()
    {
        if (state.Window.AttackId is not { } attackId
            || state.Steps.FirstOrDefault()?.Operation.Type != "markOnce"
            || ArgText("scope") != "attack" || ArgText("per") != "shared"
            || Arg("onSuccess").ValueKind == JsonValueKind.Array)
            return true;

        // 询问前只检查剩余次数。玩家跳过时，下一枚符合条件的棋子仍可响应。
        var mark = new EffectMark(null, ArgText("key")!, "attack", attackId);
        return HasMarkCapacity(rules.SharedAttackMarks, mark);
    }

    private bool HasMarkCapacity(List<EffectMark> marks, EffectMark mark) =>
        marks.Count(item => item == mark) < Number("limit", 1);

    private void Mark()
    {
        var scope = ArgText("scope")!;
        var period = Period(scope);
        var key = ArgText("key")!;
        var onSuccess = Read<EffectOp[]>("onSuccess");
        string? targetId = null;
        if (ArgText("targetRef") is { } targetRef)
        {
            // 引用也可以是部署组，用来做“每组每轮第一次”。
            if (ContextTargets(targetRef).Concat(ContextTargets(targetRef, "deploymentGroup")).Take(2).ToArray() is not [var target])
                return;
            targetId = target.Id;
        }
        string? groupId = null;
        var per = ArgText("per");
        var effectId = per switch
        {
            "shared" => null,
            "effect" or "seat" => Definition.Id,
            _ => Source.Id
        };
        if (per == "group")
        {
            groupId = Source.FigureId is { } figureId
                ? Board.Figures.Find(figure => figure.Id == figureId)?.GroupId
                : null;
            if (groupId is null)
                throw new OperationError("按部署组限制的效果需要棋子来源");

            // 组内不同棋子的效果实例 ID 不同，组范围改用稳定的效果定义 ID。
            effectId = Definition.Id;
        }
        // 攻击后窗口和子攻击都可能暂停。标记随当前批次续跑，按实际攻击编号计数。
        var marks = per == "shared" && scope == "attack" ? rules.SharedAttackMarks : Board.Effects.Marks;
        var mark = new EffectMark(effectId, key, scope, period, groupId, targetId, per == "seat" ? Seat : null);
        if (!HasMarkCapacity(marks, mark))
        {
            // 分支限次只跳过分支，遍历中的其他目标和后续步骤仍会结算。
            if (onSuccess is null)
                state.Steps.RemoveRange(1, state.Steps.Count - 1);
            return;
        }
        marks.Add(mark);
        state.Changed = true;
        if (onSuccess is not null)
            Insert(onSuccess);
    }

    private void Resource()
    {
        var owner = ArgText("target") switch
        {
            "owner" => Seat,
            "opponent" => EffectRuntime.Opponent(Seat),
            "p1" or "p2" => ArgText("target"),
            _ => Target()?.Owner
        };
        if (owner is null)
            return;
        var id = ArgText("resourceId");
        var index = SkirmishTrackers.Index(Board, id!, owner);
        if (index == -1)
            throw new OperationError($"找不到效果使用的资源「{id}」");
        var tracker = Board.Trackers[index];
        var delta = Number("delta", int.MinValue);
        if (ResourceIncrease.CanRespond(rules, tracker, delta, "effect"))
        {
            state.Changed = true;
            CompleteStep();
            ResourceIncrease.Begin(rules, tracker, delta, "effect", ResourceContinuation,
                JsonSerializer.SerializeToElement(state, Database.Json), BalanceLabel, BalanceAudience, BalanceSourceAudience);
            resourceStarted = true;
            return;
        }
        var value = (long)tracker.Value + delta;
        // 胜利分扣到 0 为止，不会欠分。
        if (delta < 0 && rules.Room.Mode == "skirmish" && tracker.Id is ("vp-p1" or "vp-p2"))
            value = Math.Max(0, value);
        var updated = ModePreset.SetTracker(rules.Room, Board, index, value, rules, BalanceLabel, BalanceAudience, BalanceSourceAudience);
        var detail = tracker.Id == ModePreset.Threat && delta > 0
            ? ModePreset.ThreatChange(Board, tracker.Value, updated.Value) + "。"
            : $"{SkirmishTrackers.Label(rules.Room, tracker)} {tracker.Value}{SignedDelta(delta)}，结算后 {updated.Value}。";
        var summary = tracker.Hidden ? null : BattleReport.Resource(SkirmishTrackers.Label(rules.Room, tracker), tracker.Value, updated.Value);
        // 封顶或被阻止时，固定摘要里的原定增量已经不成立。
        if (tracker.Id == ModePreset.Threat && delta > 0 && updated.Value - tracker.Value != delta && !tracker.Hidden)
        {
            completionSummary = summary;
            state.UseActualThreat = true;
            state.Details.Add(updated.Value == tracker.Value && tracker.Value < ModePreset.ThreatLimit
                ? $"威胁保持 {updated.Value} 点。" : detail);
        }
        // 遭遇战的计数器双方都看得到，变动也公开记录。
        else if (!tracker.Hidden && (tracker.Owner is null || tracker.Owner == Audience || rules.Room.Mode == "skirmish"))
        {
            completionSummary = summary;
            state.Details.Add(detail);
        }
        else
            rules.Log("effect.result", $"{EffectLabel}，{detail}", Stories.StoryVisibility.Intersect(Audience, tracker.Audience),
                summary: summary, resultOrder: ResultOrder(summary));
        state.Changed = true;
    }

    private int ScorePaymentLimit()
    {
        if (AttackResultChangeBlocked("modifyRoll"))
            return 0;
        var from = Board.Trackers.Find(t => t.Id == $"vp-{Seat}");
        var to = Board.Trackers.Find(t => t.Id == (Seat == "p1" ? "vp-p2" : "vp-p1"));
        if (from is null || to is null || Board.Story?.TrackersWithIncreaseBlocked.Contains(to.Id) == true)
            return 0;
        return (int)Math.Min(from.Value, (long)int.MaxValue - to.Value);
    }

    private void PayOpponentScore()
    {
        var high = ScorePaymentLimit();
        if (high < 1)
            throw new OperationError("没有可支付的胜利分");

        // 正常对局不到 40 分。手动设成大数时，先缩小范围，避免按计分值创建海量选项。
        var low = 1;
        while (high - low >= 40)
        {
            var mid = low + (high - low) / 2;
            var half = Pick($"range:{mid}", [new("low", $"{low} 至 {mid}"), new("high", $"{mid + 1} 至 {high}")],
                "支付多少？先选范围");
            if (half is null)
                return;
            if (half == "low")
                high = mid;
            else
                low = mid + 1;
        }
        var options = Enumerable.Range(low, high - low + 1)
            .Select(n => new ChoiceOptionView(n.ToString(), $"支付 {n} 胜利分")).ToArray();
        if (Pick("payment", options, "付给对方多少胜利分？", always: true) is not { } selected)
            return;

        var amount = int.Parse(selected, CultureInfo.InvariantCulture);
        var from = Board.Trackers.FindIndex(t => t.Id == $"vp-{Seat}");
        var to = Board.Trackers.FindIndex(t => t.Id == (Seat == "p1" ? "vp-p2" : "vp-p1"));
        ModePreset.SetTracker(rules.Room, Board, from, (long)Board.Trackers[from].Value - amount, rules, BalanceLabel, BalanceAudience, BalanceSourceAudience);
        ModePreset.SetTracker(rules.Room, Board, to, (long)Board.Trackers[to].Value + amount, rules, BalanceLabel, BalanceAudience, BalanceSourceAudience);
        state.Values[ArgText("storeAs")!] = JsonSerializer.SerializeToElement(amount);
        state.Details.Add($"{rules.Room.Seats[Seat].Label} 向对方支付 {amount} 胜利分。");
        state.Changed = true;
    }

    private void TransferScore()
    {
        var target = Target() ?? FindTarget(Source.FigureId);
        if (target?.Figure is not { } figure || !CanTarget(target))
            return;
        var amount = Number("amount", minimum: 1);
        var fromId = figure.Owner == "p1" ? "vp-p2" : "vp-p1";
        var toId = figure.Owner == "p1" ? "vp-p1" : "vp-p2";
        var fromIndex = Board.Trackers.FindIndex(item => item.Id == fromId);
        var toIndex = Board.Trackers.FindIndex(item => item.Id == toId);
        if (fromIndex < 0 || toIndex < 0)
            throw new OperationError("找不到双方的计分资源");

        var from = Board.Trackers[fromIndex];
        var transferred = Math.Min(amount, Math.Max(0, from.Value));
        if (transferred == 0)
            return;
        var fromUpdated = ModePreset.SetTracker(rules.Room, Board, fromIndex, (long)from.Value - transferred, rules, BalanceLabel,
            BalanceAudience, Stories.StoryVisibility.Intersect(BalanceSourceAudience, figure.Owner));
        var to = Board.Trackers[toIndex];
        var toUpdated = ModePreset.SetTracker(rules.Room, Board, toIndex, (long)to.Value + transferred, rules, BalanceLabel,
            BalanceAudience, Stories.StoryVisibility.Intersect(BalanceSourceAudience, figure.Owner));
        rules.Log("effect.result", $"{GroupDisplay.InSentence(rules.Room, Board, figure)}转移 {transferred} 胜利分，{SkirmishTrackers.Label(rules.Room, from)} {from.Value} → {fromUpdated.Value}，{SkirmishTrackers.Label(rules.Room, to)} {to.Value} → {toUpdated.Value}。",
            Stories.StoryVisibility.Intersect(Audience, figure.Owner),
            summary: BattleReport.Resource(SkirmishTrackers.Label(rules.Room, from), from.Value, fromUpdated.Value)
                + "，" + BattleReport.Resource(SkirmishTrackers.Label(rules.Room, to), to.Value, toUpdated.Value));
        state.Changed = true;
    }

    private void ModifyCost()
    {
        if (Target() is not { } target)
            return;
        var limit = Number("limit");
        var delta = Math.Clamp(Number("delta", int.MinValue), -limit, limit);
        var costKind = ArgText("costKind")!;
        if (Read<DurationSpec>("duration") is { } duration)
        {
            var groupId = target.Figure?.GroupId ?? (target.Kind == "deploymentGroup" ? target.Id : null);
            if (groupId is not null)
            {
                completionSummary = BattleReport.Discount(costKind, delta, duration.Type);
                Board.Effects.CostModifiers.Add(new(groupId, costKind, delta, duration.Type, Period(duration.Type)));
                state.Changed = true;
            }
            return;
        }
        Output("modifyCost", ("costKind", costKind), ("targetId", target.Id), ("delta", delta),
            ("figureCount", Read<int?>("figureCount")),
            ("sourceCardId", Source.CardId));
    }

    private void Route()
    {
        var id = ArgText("storybookId")!;
        if (Board.Story?.StorybookId != id)
            throw new OperationError("效果路由与当前故事书不符");
        var previous = Board.Effects.Route;
        Board.Effects.Route = new(id, ArgText("next") ?? previous?.Next, Read<string[]>("forced") ?? previous?.Forced);
        state.Changed = true;
    }

    private void ReplaceDefeat()
    {
        Output("replaceDefeat", ("targetId", Reference("defeat.figure")));
        Insert(Read<EffectOp[]>("operations")!);
    }

    private void IgnoreFiguresForActivation()
    {
        if (Source.FigureId is not { } id || Board.Activation?.FigureId != id)
            throw new OperationError("只能在自身激活期间忽略棋子遮挡");
        Board.ActionState = Board.ActionState with { IgnoreAttackFigureBlockers = true };
        state.Changed = true;
    }

    private void ModifyAttackSight()
    {
        var stateAttack = Board.Attack!;
        var change = AttackSightChange.Read(Step.Operation);
        var variants = BoardActions.AttackSightOptions(rules, state.Window.AttackId, change);
        var options = variants.Select((sight, index) => new ChoiceOptionView(index.ToString(),
            sight.Origin is { } origin ? CellLabel.For(origin.X, origin.Y) : "忽略棋子遮挡")
            { Cell = sight.Origin }).ToArray();
        var selected = Pick("attackSight", options, "这次从哪格看视线？");
        if (selected is null)
            return;

        Board.Attack = stateAttack with { Sight = variants[int.Parse(selected)] };
        if (change.ForActivation && Board.Activation?.FigureId == state.Window.FigureId)
            Board.ActionState = Board.ActionState with { IgnoreAttackFigureBlockers = true };
        state.Changed = true;
    }

    private void ModifyAttack()
    {
        if (Board.Attack is not { Position: not null } attack || attack.Id != state.Window.AttackId)
            throw new OperationError("此效果需要攻击目标窗口");

        var current = BoardActions.ResumeAttack(rules);
        var attacker = Board.Figures.Single(figure => figure.Id == attack.AttackerId);
        var currentReach = current.CurrentAttackDefinition(attacker).Reach ?? 1;
        var choices = Read<AttackModifierOption[]>("options") ?? [];
        var legalIds = BoardActions.AttackModifierOptions(rules, state.Window.AttackId, Step.Operation)
            .Select(option => option.Id).ToHashSet(StringComparer.Ordinal);
        var legal = choices.Where(option => legalIds.Contains(option.Id))
            .Select(option => new ChoiceOptionView(option.Id, option.Label)).ToArray();
        var selected = Pick("attackModifier", legal, "这次攻击用哪项修正？", always: !PublicEffectStarted);
        if (selected is null)
            return;

        var modifier = choices.Single(option => option.Id == selected);
        state.Details.Add($"选择了「{modifier.Label}」。");
        var effects = attack.EffectModifiers ?? new RollModifiers(0, 0, 0, 0, 0, 0, 0, []);
        Board.Attack = attack with
        {
            StepModifiers = [.. attack.StepModifiers, .. BoardActions.Bonuses(new(Damage: modifier.Damage,
                Pierce: modifier.Pierce), ChoiceSource.AttackLabel(attack) ?? "攻击修正")],
            ModifiedReach = modifier.Reach is { } reach ? Math.Max(currentReach, reach) : attack.ModifiedReach,
            RecoverStrain = checked(attack.RecoverStrain + modifier.RecoverStrain),
            Cleave = checked(attack.Cleave + modifier.Cleave),
            EffectModifiers = effects with
            {
                Damage = checked(effects.Damage + modifier.Damage),
                Pierce = checked(effects.Pierce + modifier.Pierce)
            }
        };
        if (modifier.Ability is { } ability)
            RecordOutput("addSurge", EffectRuntime.Fields(("ability", ability)));
        if (modifier.ConditionId is { } conditionId)
            Insert([new EffectOp("applyCondition")
            {
                Arguments = EffectRuntime.Fields(("conditionId", conditionId))
            }], attacker.Id);
        state.Changed = true;
    }

    private void AddSurgesFromCarriedWeapons()
    {
        if (state.Trigger.Timing != RuleTiming.AttackBeforeSurges)
            throw new OperationError("此效果需要攻击中花电的时点");

        var values = state.Window.Values!;
        var attackerId = EffectRuntime.Text(values.GetValueOrDefault("attack.attacker"));
        var selectedWeaponId = EffectRuntime.Text(values.GetValueOrDefault("attack.weaponCardId"));
        var attacker = attackerId is null ? null : Board.Figures.Find(figure => figure.Id == attackerId);
        var group = attacker is null ? null : Board.Groups.Find(item => item.Id == attacker.GroupId);
        var heroId = group?.HeroId ?? (attacker is null ? null
            : Board.Story?.HeroIdsByGroup.GetValueOrDefault(attacker.GroupId));
        if (attacker is null || heroId is null || !FigureDamage.IsHero(rules.Room, Board, attacker))
            return;

        var zone = Board.Zones.Find(item => item.Id == $"p2-hero-{heroId}" && !item.Disabled);
        if (zone is null)
            return;

        var cardDefIds = Read<string[]>("cardDefIds") ?? [];
        foreach (var card in zone.Cards.Where(card => card.Id != selectedWeaponId && card.FaceUp
            && !card.Disabled && card.OwnedCardId is not null))
        {
            var definition = rules.Room.Package.Cards.FirstOrDefault(item => item.Id == card.DefId);
            if (definition is null || !cardDefIds.Contains(definition.Id, StringComparer.Ordinal)
                || definition.Weapon?.Surges is not { } surges)
                continue;

            foreach (var surge in surges)
                RecordOutput("addSurge", EffectRuntime.Fields(("ability", surge)));
        }
    }

    private void AttackOutput()
    {
        if (state.Window.AttackId is null)
            throw new OperationError("此效果需要掷骰窗口");
        var operation = Step.Operation;
        var arguments = new Dictionary<string, JsonElement>(operation.Arguments ?? []);
        foreach (var key in new[] { "amount", "count", "delta" })
            if (arguments.ContainsKey(key))
                arguments[key] = JsonSerializer.SerializeToElement(Number(key, key == "delta" ? int.MinValue
                    : key == "count" || operation.Type is "modifySurgeUses" or "reducePierce" ? 1 : 0));
        if (arguments.ContainsKey("chooseSeat"))
        {
            if (ResolveChoiceSeat() is not { } choosingSeat)
                return;
            arguments["chooseSeat"] = JsonSerializer.SerializeToElement(choosingSeat);
        }
        if (operation.Type == "rerollDie" && ArgText("countAttribute") is { } attribute)
        {
            var owners = Candidates(Read<TargetSpec>("attributeOwner")!, limit: false);
            if (owners.Length != 1 || owners[0].Figure is not { } figure)
                return;
            var face = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded);
            var excluded = ArgText("excludeDie");
            var count = face.Attributes?.GetValueOrDefault(attribute)?.Count(die => die != excluded) ?? 0;
            if (count == 0)
                return;
            arguments["count"] = JsonSerializer.SerializeToElement(count);
        }
        // 任务可以让其他来源的精度减值失效。任务自己的减值照算，减值也不影响检定。
        if (operation.Type == "modifyRoll" && ArgText("field") == "accuracy" && arguments["delta"].GetInt32() < 0
            && Definition.Source.Kind is not ("scenario" or "mission")
            && rules.Room.Package.Scenarios.FirstOrDefault(item => item.Id == rules.Room.ScenarioId)?.Script?.IgnoreAccuracyPenalties == true)
        {
            state.Details.Add("本任务忽略距离减值。");
            return;
        }
        var rerollFlag = operation.Type == "rerollDie" && ArgText("recordFlag") is { } flag
            ? Source.Flag(flag) : null;
        RecordOutput(operation.Type, arguments, rerollFlag);
        // 此处只授予重掷机会。有没有换骰、换成哪一面，由后面的骰子记录说明。
        if (operation.Type == "rerollDie" && ArgText("choose") == "optional"
            && ArgText("pool") == "attack" && Arg("count") is { ValueKind: JsonValueKind.Number } countArg
            && countArg.TryGetInt32(out var limit) && limit == 1 && !arguments.ContainsKey("countAttribute"))
            completionSummary = "获得重掷1颗攻击骰的机会";
        ApplyBeforeSurgeModifiers();
        if (operation.Type == "modifyRoll")
        {
            var isTest = state.Trigger.Timing is RuleTiming.TestBeforeRoll or RuleTiming.TestRoll or RuleTiming.TestResolve;
            var field = RollFieldLabel(ArgText("field"), isTest);
            var action = isTest ? "检定" : "攻击";
            var delta = arguments["delta"].GetInt32();
            AttackDetail($"本次{action}的{field}{SignedDelta(delta)}。", action, field, delta);
        }
        if (operation.Type == "pierce")
        {
            var amount = arguments["amount"].GetInt32();
            AttackDetail($"本次攻击增加 {amount} 点穿透。", "攻击", "穿透", amount);
        }

        void AttackDetail(string text, string scope, string field, int delta)
        {
            // 只公开明置附属牌对公开攻击的修正，其他效果细节仍按原受众记录。
            if (Definition.Source.GroupAttachment == "attached" && !Source.Hidden
                && state.Window.AttackId is not null && EffectRuntime.EventAudience(state.Window) is null or "all"
                && Audience is "p1" or "p2")
            {
                rules.Log("effect.execute", $"「{Source.Label}」{text}");
                state.LoggedPublicAttackModifier = true;
            }
            else
            {
                state.Details.Add(text);
                if (Definition.Source.GroupAttachment != "attached" && OnlyModifiers)
                    completionSummary = BattleReport.Modifier(completionSummary, scope, field, delta);
            }
        }
    }

    // 花电之前可有多个响应。先结算当前修正，之后的条件读取更新后的结果。
    private void ApplyBeforeSurgeModifiers()
    {
        if (state.Trigger.Timing == RuleTiming.AttackBeforeSurges)
            BoardActions.ApplyBeforeSurgeModifiers(rules, state.Window.AttackId!);
    }

    private void AddSurgeFromFigure()
    {
        if (state.Trigger.Timing != RuleTiming.AttackPowerMarker || state.Window.AttackId is null)
            throw new OperationError("引用友方电能力需要 attack.powerMarker 时点");

        var spec = Read<TargetSpec>("target") ?? throw new OperationError("引用电能力需要指定棋子范围");
        var figures = Candidates(spec with { IncludeSelf = true }, limit: false, targetable: true)
            .Where(candidate => candidate.Figure is not null && candidate.Id != state.Window.FigureId
                && SkirmishAttachments.UnitSurges(rules.Room, Board, candidate.Figure).Length > 0)
            .ToArray();
        var figureOptions = figures.Select(TargetOption).ToArray();
        var figureId = Pick("borrowSurgeFigure", figureOptions, "借用哪名友军的电能力？", always: true);
        if (rules.IsPaused || figureId is null)
            return;

        var figure = Board.Figures.Find(item => item.Id == figureId)
            ?? throw new OperationError("所选棋子已离场");
        var surges = SkirmishAttachments.UnitSurges(rules.Room, Board, figure);
        var options = surges.Select((surge, index) => new ChoiceOptionView(index.ToString(CultureInfo.InvariantCulture),
            $"花 {surge.Cost} 点电：{surge.Text ?? "电能力"}")).ToArray();
        var selected = Pick("borrowSurgeAbility", options, "花电用哪项能力？", always: true);
        if (rules.IsPaused || selected is null)
            return;

        var ability = surges[int.Parse(selected, CultureInfo.InvariantCulture)];
        RecordOutput("addSurge", EffectRuntime.Fields(("ability", ability)));
    }

    private void ShareFigureSurges()
    {
        var target = Read<TargetSpec>("target")!;
        if (Candidates(target, limit: false, targetable: true).Length == 0
            || Board.Figures.Find(figure => figure.Id == Source.FigureId) is not { } source)
            return;

        foreach (var surge in SkirmishAttachments.UnitSurges(rules.Room, Board, source))
            RecordOutput("addSurge", EffectRuntime.Fields(("ability", surge)));
    }

    private static string RollFieldLabel(string? field, bool isTest = false) => field switch
    {
        "damage" => "伤害", "accuracy" => "距离", "block" => "格挡",
        "surge" when isTest => "成功数",
        "surge" => "电", "evade" => "抗电", "dodge" => "大防御", "successes" => "成功数",
        _ => "掷骰结果"
    };

    private void ReplaceDamage()
    {
        if (state.Trigger.Timing != RuleTiming.AttackDamage || state.Window.AttackId is null)
            throw new OperationError("伤害替代需要 attack.damage 时点");
        var resource = ArgText("resource");
        if (resource is not ("strain" or "zero"))
            throw new OperationError("伤害替代资源无效");
        if (resource == "strain" && Board.Attack?.Position?.Target.Kind != "figure")
            return;

        Output("replaceDamage", ("resource", resource));
    }

    private void RequireAttackAccuracy()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            throw new OperationError("此效果需要当前攻击");
        var minimum = Number("amount", 1);
        if (minimum <= attack.MinimumAccuracy)
            return;

        // 同次攻击有多项精度要求时，使用最高的一项。
        Board.Attack = attack with { MinimumAccuracy = minimum };
        state.Changed = true;
    }

    private void ForceAttackMiss()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            throw new OperationError("此效果需要当前攻击");
        if (attack.ForcedMiss)
            return;

        Board.Attack = attack with { ForcedMiss = true };
        state.Details.Add("本次攻击失手。");
        state.Changed = true;
    }

    private void SuppressAttackKeyword()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            throw new OperationError("此效果需要当前攻击");

        var condition = ArgText("conditionId");
        var keyword = condition is not null ? $"condition.{condition}" : ArgText("keyword")!;
        if (attack.SuppressedKeywords.Contains(keyword))
            return;

        Board.Attack = attack with { SuppressedKeywords = [.. attack.SuppressedKeywords, keyword] };
        var label = keyword switch
        {
            "pierce" => "穿透",
            "blast" => "爆炸",
            "cleave" => "顺劈",
            _ => FigureConditionHooks.ConditionName(rules.Room.Package, condition!)
        };
        state.Details.Add($"本次攻击取消{label}。");
        state.Changed = true;
    }

    private static string SignedDelta(int delta) => delta < 0 ? $" - {-(long)delta}" : $" + {delta}";

    private string[] PreviewAttackDicePool(string pool) =>
        BoardActions.PreviewAttackDicePool(rules, state.Window.AttackId, pool);

    private void RemoveAttackDice()
    {
        if (ArgText("choose") is not { } mode)
        {
            AttackOutput();
            return;
        }

        var pool = ArgText("pool")!;
        var selector = ArgText("selector");
        var candidates = PreviewAttackDicePool(pool)
            .Select((die, index) => (Die: die, Index: index))
            .Where(item => selector is null || item.Die == selector).ToList();
        List<string> selected = [];
        var count = Number("count", 1);
        var poolName = pool == "attack" ? "攻击" : "防御";
        while (selected.Count < count && candidates.Count > 0)
        {
            var options = candidates.Select(item =>
            {
                var die = rules.Room.Package.Dice.Single(definition => definition.Id == item.Die);
                return new ChoiceOptionView(item.Index.ToString(CultureInfo.InvariantCulture),
                    $"第 {item.Index + 1} 颗，{ContentName.Display(die.Name, die.NameZh)}") { DieId = die.Id };
            }).ToArray();
            var choice = Pick($"removeDie.{selected.Count}", options, $"移除哪颗{poolName}骰？",
                always: true, optional: mode == "optional", purpose: "removeDie");
            if (rules.IsPaused)
                return;
            if (choice is null)
                break;
            var index = Array.FindIndex(options, option => option.Id == choice);
            selected.Add(candidates[index].Die);
            candidates.RemoveAt(index);
        }
        foreach (var die in selected)
            Output("removeDie", ("pool", pool), ("count", 1), ("selector", die));
    }

    private void ReplaceAttackDie()
    {
        static ChoiceOptionView DieOption(DieDef die) =>
            new(die.Id, ContentName.Display(die.Name, die.NameZh)) { DieId = die.Id };

        var pool = ArgText("pool")!;
        var from = ArgText("from");
        if (ArgText("chooseFrom") is { } mode)
        {
            var candidates = PreviewAttackDicePool(pool).Where(die => from is null || die == from).Distinct()
                .Select(id => DieOption(rules.Room.Package.Dice.Single(die => die.Id == id))).ToArray();
            from = Pick("replaceDie.from", candidates, "换掉哪颗骰？",
                always: true, optional: mode == "optional", purpose: "replaceFrom");
            if (rules.IsPaused || from is null)
                return;
        }

        var to = Arg("to");
        if (Arg("chooseTo").ValueKind == JsonValueKind.True)
        {
            var differentFrom = Arg("differentFrom").ValueKind == JsonValueKind.True;
            var options = rules.Room.Package.Dice.Where(die => die.Pool == pool && (!differentFrom || die.Id != from))
                .Select(DieOption).ToArray();
            var selected = Pick("replaceDie.to", options, "换成哪种骰？", always: true, purpose: "replaceTo");
            if (rules.IsPaused || selected is null)
                return;
            to = JsonSerializer.SerializeToElement(selected, Database.Json);
        }

        Output("replaceDie", ("pool", pool), ("from", from!), ("to", to));
    }

    private void InsertAction()
    {
        if (Target() is not { Figure: { } figure })
            return;
        var target = Arg("attackTarget").ValueKind == JsonValueKind.Undefined ? null : Target("attackTarget");
        if (rules.IsPaused)
            return;
        if (target is null && Arg("attackTarget").ValueKind != JsonValueKind.Undefined)
            return;
        var attackTarget = target is null ? null : AsAttackTarget(target)
            ?? throw new OperationError("插入攻击的目标须为棋子或可攻击物件");
        var points = Arg("points").ValueKind == JsonValueKind.Undefined ? (int?)null : Number("points", 1);
        var attack = Read<AttackDef>("attack");
        if (ArgText("attackFrom") == "defeat.figure")
        {
            attack = DefeatedAttack();
            if (attack is null)
                return;
        }
        var surges = Read<SurgeDef[]>("surges");
        rules.InsertAction(InsertedOrder(figure, points, attackTarget, attack, surges));
        state.Changed = true;
    }

    private InsertedAction InsertedOrder(FigureView figure, int? points, AttackTarget? target, AttackDef? attack, SurgeDef[]? surges) =>
        new(figure.Id, ArgText("actionKind"), points, target, attack, surges,
            CountsAsAction: Arg("countsAsAction").ValueKind == JsonValueKind.True,
            Weapon: ResolveAttackWeapon(ArgText("weapon")), WeaponAttackType: ArgText("attackType"),
            Modifiers: AttackModifiersWithSource(),
            CountsAsAttack: Arg("countsAsAttack").ValueKind == JsonValueKind.True, SourceEffectId: AttackOrigin)
            { Source = ChoiceSource, PartOfPaidAction = state.ActionPayerId == figure.Id };

    private string? ResolveAttackWeapon(string? selector) => selector switch
    {
        "attack.weapon" => EffectRuntime.Text(state.Window.Values?.GetValueOrDefault("attack.weaponCardId") ?? default),
        { } key when key.EndsWith(".weaponCardId", StringComparison.Ordinal) => Reference(key) ?? key,
        "source.card" => Source.CardId ?? selector,
        "source.attachedWeapon" when FindCard(null) is { } source
            && source.Card.AttachedToOwnedCardId is { } ownedId =>
                source.Zone.Cards.Find(card => card.OwnedCardId == ownedId)?.Id ?? selector,
        _ => selector
    };

    private AttackDef? DefeatedAttack() =>
        state.Trigger.Data?.Deserialize<FigureDefeatEvent>(Database.Json)?.Attack;

    private bool RequiresAttackCandidate => state.Steps.FirstOrDefault()?.Operation.Type switch
    {
        "extraAttack" => Arg("requireCandidate").ValueKind == JsonValueKind.True,
        "replaceAttackDiceFromOpenGroup" or "revealDeploymentGroup" => true,
        _ => false
    };

    internal bool HasRequiredAttackCandidate(bool requireAttack = false)
    {
        var operation = state.Steps.FirstOrDefault()?.Operation.Type;
        if (operation == "chooseTargets" && ArgText("maxCount") == "printedAttackDice")
            return SelectionLimit() > 0 && Candidates(Read<TargetSpec>("target")!, limit: true, targetable: true).Length > 0;
        if (operation == "revealDeploymentGroup")
            return RevealableGroups().Any();
        if (operation == "replaceAttackDiceFromOpenGroup")
            return AttackDiceSourceGroups().Any();
        if (operation == "replaceAttackTarget")
        {
            var ignoreRange = Arg("ignoreRange").ValueKind == System.Text.Json.JsonValueKind.True;
            return ArgText("target") is { } reference
                ? FindTarget(Reference(reference)) is { } target && CanReplaceAttackTargetWith(target, ignoreRange)
                : TargetCandidates(TargetSpecFor("target")).Any(target => CanReplaceAttackTargetWith(target, ignoreRange));
        }
        if (operation == "insertAction")
            // 只插入一次计费攻击的能力，打不了就不列出，免得发动后没有效果或白付行动。
            return ArgText("actionKind") != "attack"
                || Arg("countsAsAction").ValueKind != JsonValueKind.True && Arg("countsAsAttack").ValueKind != JsonValueKind.True
                || TargetCandidates(TargetSpecFor("target")).Any(candidate => candidate.Figure is { } figure
                    && CommandPlay.CanDeclareAttack(rules, figure, InsertedOrder(figure, null, null, Read<AttackDef>("attack"), null)));
        if (operation != "extraAttack")
            return true;
        var weapon = ResolveAttackWeapon(ArgText("weapon"));
        var borrowed = ArgText("attackFrom") is not null || ArgText("weaponOf") is not null;
        if (!requireAttack && !borrowed && !RequiresAttackCandidate && !Read<bool>("controlAttacker")
            && !AttackWeapon.IsTraitSelector(weapon) && Definition.Cost?.CountsAsAttack != true)
            return true;
        if (!TryGetExtraAttackDefinition(out var attack, out _))
            return false;
        var modifiers = AttackModifiersWithSource();
        var excludedWeaponCardId = Reference(ArgText("excludeWeaponRef"));
        return TargetCandidates(TargetSpecFor("attacker"))
            .Any(candidate => CanStartExtraAttack(candidate, attack, weapon, ArgText("attackType"),
                excludedWeaponCardId, modifiers));
    }

    private HashSet<string> ExcludedAttackTargets() =>
        (Read<string[]>("excludeTargetRefs") ?? []).Append(ArgText("excludeTargetRef"))
            .Select(Reference).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private bool TryGetExtraAttackDefinition(out AttackDef? attack, out int count)
    {
        count = 1;
        if (ArgText("attackFrom") == "defeat.figure")
        {
            attack = DefeatedAttack();
            return attack is not null;
        }
        attack = Read<AttackDef>("attack");
        if (Arg("perAttackDie").ValueKind == JsonValueKind.True)
        {
            if (attack is null || Board.Figures.Find(f => f.Id == Source.FigureId) is not { } figure)
                return false;
            var original = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded).Attack;
            count = Step.AttacksLeft ?? original.DiceChoice?.Count ?? original.Dice.Length;
            attack = attack with
            {
                Reach = attack.Reach ?? (attack.Type == "melee" ? original.Reach : null),
                Rerolls = original.Rerolls, FocusDie = original.FocusDie
            };
            return count > 0;
        }
        if (attack?.DiceChoice is not { } choice || Read<string[]>("excludeDiceRefs") is not { } refs)
            return true;

        var excluded = refs.Select(Value).Where(value => value.ValueKind == JsonValueKind.Array)
            .SelectMany(value => value.EnumerateArray()).Select(EffectRuntime.Text)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (excluded.Count == 0)
            return true;
        var filtered = choice with
        {
            Limits = choice.Limits.Where(limit => !excluded.Contains(limit.Key)).ToDictionary()
        };
        // 骰种耗尽时跳过此击，避免退回单位的默认骰池。
        if (!PackageValidation.ValidAttackDiceChoice(filtered, rules.Room.Package.Dice.ToDictionary(die => die.Id)))
            return false;
        attack = attack with { DiceChoice = filtered };
        return true;
    }

    // 空数组表示借用失败，不能退回攻击者的默认武器。每次追加攻击都重查持有关系。
    private AttackWeapon[]? BorrowedWeapons()
    {
        if (ArgText("weaponOf") is not { } holder)
            return null;
        if (FindTarget(Reference(holder))?.Figure is not { } figure || !StatusDeployment.IsOnMap(figure))
            return [];
        return new BoardActions(rules.Room, Board, Seat, default).CarriedWeapons(figure).ToArray();
    }

    private bool CanStartExtraAttack(EffectTarget candidate, AttackDef? attack, string? weapon,
        string? weaponAttackType, string? excludedWeaponCardId, InsertedAttackModifiers? modifiers)
    {
        if (candidate.Figure is not { IsIncapacitated: false } attacker
            || FigureConditionHooks.AttackBlocked(rules.Room.Package, rules.Board, attacker) is not null)
            return false;
        if (Arg("target").ValueKind == JsonValueKind.Undefined)
        {
            var order = ExtraOrder(attacker, null, attack, weapon, weaponAttackType, excludedWeaponCardId, modifiers);
            // 未公开的敌人和物件不能让按钮亮起。
            if (Board.Story is { } story)
                order = order with
                {
                    ExcludedTargets = [.. order.ExcludedTargets ?? [],
                        .. Board.Figures.Where(f => !Stories.StoryVisibility.CanSeeFigure(Board, f.Id, Seat)).Select(f => f.Id),
                        .. Board.Tokens.Where(t => !Stories.StoryVisibility.CanSeeToken(story, t.Id, Seat)).Select(t => t.Id)]
                };
            return CommandPlay.CanDeclareAttack(rules, attacker, order);
        }
        return TargetCandidates(TargetSpecFor("target")).Any(item =>
            CanTargetExtraAttack(attacker, item, attack, weapon, weaponAttackType, excludedWeaponCardId, modifiers));
    }

    private bool CanTargetExtraAttack(FigureView attacker, EffectTarget candidate, AttackDef? attack,
        string? weapon, string? weaponAttackType, string? excludedWeaponCardId, InsertedAttackModifiers? modifiers)
    {
        if (ArgText("attackFrom") == "target")
        {
            attack = BorrowTargetAttack(candidate);
            if (attack is null)
                return false;
        }

        return AsAttackTarget(candidate) is { } target
            && CommandPlay.CanDeclareAttack(rules, attacker,
                ExtraOrder(attacker, target, attack, weapon, weaponAttackType, excludedWeaponCardId, modifiers));
    }

    private InsertedAttackModifiers? AttackModifiersWithSource() =>
        Read<InsertedAttackModifiers>("attackModifiers") is { } modifiers
            ? modifiers with { SourceLabel = null, Origin = ChoiceSource } : null;

    private InsertedAction ExtraOrder(FigureView attacker, AttackTarget? target, AttackDef? attack, string? weapon,
        string? weaponAttackType, string? excludedWeaponCardId, InsertedAttackModifiers? modifiers) =>
        new(attacker.Id, "attack", null, target, attack, Weapon: weapon, WeaponAttackType: weaponAttackType,
            Modifiers: modifiers, SourceEffectId: AttackOrigin, ChooseSeat: AttackControllerSeat(attacker, Read<bool>("controlAttacker")))
        {
            ExtraAttack = true, ExcludedTargets = [.. ExcludedAttackTargets()], ExcludedWeapon = excludedWeaponCardId,
            BorrowedWeapons = BorrowedWeapons()
        };

    private AttackDef? BorrowTargetAttack(EffectTarget target)
    {
        if (target.Figure is not { IsWithdrawn: false } figure || !StatusDeployment.IsOnMap(figure))
            return null;
        var attack = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded).Attack;
        // 只借攻击类型和骰池，长柄和重掷仍由本次攻击自己的配置决定。
        return attack.Dice.Length > 0 || attack.DiceChoice is not null
            ? new AttackDef(attack.Type, attack.Dice) { DiceChoice = attack.DiceChoice }
            : null;
    }

    private string AttackControllerSeat(FigureView attacker, bool controlAttacker) =>
        controlAttacker && attacker.Owner is "p1" or "p2" ? Seat : attacker.Owner;

    private void ExtraAttack()
    {
        var storeAs = ArgText("storeAs");
        var weapon = ResolveAttackWeapon(ArgText("weapon"));
        var weaponAttackType = ArgText("attackType");
        var excludedWeaponCardId = Reference(ArgText("excludeWeaponRef"));
        var modifiers = AttackModifiersWithSource();
        if (!TryGetExtraAttackDefinition(out var attack, out var count))
        {
            EffectRuntime.StoreNestedAttackResult(state, storeAs);
            return;
        }
        var selected = Target("attacker", candidate => CanStartExtraAttack(candidate, attack, weapon, weaponAttackType,
            excludedWeaponCardId, modifiers));
        if (rules.IsPaused)
            return;
        if (selected?.Figure is not { } attacker)
        {
            EffectRuntime.StoreNestedAttackResult(state, storeAs);
            return;
        }

        var controllerSeat = AttackControllerSeat(attacker, Read<bool>("controlAttacker"));
        AttackTarget? target = null;
        if (Arg("target").ValueKind != JsonValueKind.Undefined)
        {
            var candidate = Target(legal: item =>
                CanTargetExtraAttack(attacker, item, attack, weapon, weaponAttackType, excludedWeaponCardId, modifiers));
            if (rules.IsPaused)
                return;
            if (candidate is null)
            {
                EffectRuntime.StoreNestedAttackResult(state, storeAs);
                return;
            }
            target = AsAttackTarget(candidate);
            if (ArgText("attackFrom") == "target")
                attack = BorrowTargetAttack(candidate);
        }

        if (Arg("optional").ValueKind == JsonValueKind.True
            && Pick("confirmAttack", [new("attack", "攻击")], "要不要进行这次攻击？", optional: true,
                choosingSeat: controllerSeat) is null)
        {
            if (!rules.IsPaused)
                EffectRuntime.StoreNestedAttackResult(state, storeAs);
            return;
        }

        if (ArgText("attackerCondition") is { } condition)
        {
            // 候选和确认都通过后才获得状态，攻击骰池随后读取这个状态。
            var changed = FigureDamage.AddCondition(rules, attacker.Id, condition);
            if (!ReferenceEquals(changed, attacker))
            {
                FigureConditionHooks.NotifyConditionChange(rules, changed, condition, applied: true, Source.FigureId);
                LogFigureResult(attacker, $"获得{ConditionLogName(condition)}。");
                attacker = changed;
            }
        }

        // 同一个限次效果不能在子攻击里再次使用尚未登记的次数。
        state.Changed = true;
        RecordUse();
        var order = ExtraOrder(attacker, target, attack, weapon, weaponAttackType, excludedWeaponCardId, modifiers)
            with { Surges = Read<SurgeDef[]>("surges") };
        // 首击锁定次数。每次只排下一击，重新挑选合法目标，无目标时自然结束。
        if (count > 1)
            state.Steps.Insert(1, Step with { AttacksLeft = count - 1 });
        CompleteStep();
        // 只预留关联顺序。真正产生子攻击结论后才允许折起本次完成行。
        if (Definition.Operations.Length == 1 && GenericLog(Definition.LogZh?.Trim().TrimEnd('。', '.')))
            state.ResultOrder = rules.NextOrder();
        rules.InterruptWithAttack(new(null, controllerSeat, attacker.GroupId, attacker.Id, 1, 0,
            ChoiceSource.For(null)?.Label), state, storeAs);
        CommandPlay.DeclareAttack(rules, attacker, order);
        attackStarted = true;
    }

    private static AttackTarget? AsAttackTarget(EffectTarget candidate) => candidate switch
    {
        { Figure: not null } => new("figure", candidate.Id),
        { Kind: "damageable" or "token" } => new("token", candidate.Id),
        { Kind: "door" } => new("door", candidate.Id),
        _ => null
    };

    private void DamageAroundAttackTarget()
    {
        // 结算后目标可能已经离场，范围仍从这次攻击指定的占格算。
        if (Value("attack.hit").ValueKind != JsonValueKind.True
            || SpatialAnchor("attack.targetCell")?.Point.Cell is not { } cell
            || Reference("attack.target") is not { } targetId
            || Reference("attack.targetKind") is not { } targetKind)
            return;

        new BoardActions(rules.Room, Board, Seat, default, rules).ApplyEffectBlast(
            new(targetKind, targetId), cell, Number("radius", 1), Number("amount"), Audience,
            excludedId: null, includeCenter: true, sourceFigureId: Source.FigureId, kind: "area",
            attackId: state.Window.AttackId, cause: DamageOrigin);
        state.Changed = true;
    }

    private void AddCleave()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            return;
        var amount = Number("amount");
        if (amount <= 0)
            return;

        // 用普通顺劈窗口，在最终攻击结果确定后再提供合法目标。
        Board.Attack = Arg("separate").ValueKind == JsonValueKind.True
            ? attack with { SeparateCleaves = [.. attack.SeparateCleaves, amount] }
            : attack with { Cleave = checked(attack.Cleave + amount) };
        state.Changed = true;
    }

    // 只累计本次已经执行的增量，不把条件分支里未生效的加成算进去。
    private int addedBlast;

    private void AddBlast()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            throw new OperationError("增加爆炸需要当前攻击");
        Board.Attack = attack with { AddedBlast = checked(attack.AddedBlast + Number("amount", 1)) };
        addedBlast += Board.Attack.AddedBlast - attack.AddedBlast;
        state.Changed = true;
    }

    private void ReduceBlast()
    {
        if (Board.Attack is not { } attack || attack.Id != state.Window.AttackId)
            throw new OperationError("扣减爆炸需要当前攻击");

        var blast = attack.RemainingBlast ?? 0;
        var amount = Math.Min(blast, Number("amount", 0, fallback: blast));
        if (amount > 1 && ArgText("prompt") is { } prompt)
        {
            var options = Enumerable.Range(1, amount)
                .Select(value => new ChoiceOptionView(value.ToString(), $"扣减 {value} 点爆炸")).ToArray();
            if (Pick("reduceBlast", options, prompt) is not { } selected)
                return;
            amount = int.Parse(selected);
        }

        if (ArgText("storeAs") is { } key)
            state.Values[key] = JsonSerializer.SerializeToElement(amount);
        if (amount == 0)
            return;
        Board.Attack = attack with { RemainingBlast = blast - amount };
        state.Details.Add($"本次攻击的爆炸减少 {amount}。");
        state.Changed = true;
    }

    private void AreaDamageOutput()
    {
        // 后置电执行时攻击已经收尾，按保存的结算资格和指定格直接应用。
        var after = state.Trigger.Timing is RuleTiming.AttackSurgeAfter or RuleTiming.AttackAfter;
        if (Step.Operation.Type == "cleave" && after)
        {
            var saved = Value("attack.cleaveCandidates");
            if (saved.ValueKind != JsonValueKind.Array || saved.GetArrayLength() == 0)
                return;
            var ids = saved.EnumerateArray().Select(item => item.GetString()).ToHashSet();
            if (Target(legal: candidate => candidate.Figure is not null && ids.Contains(candidate.Id)) is not { } secondary)
                return;
            new BoardActions(rules.Room, Board, Seat, default, rules).ApplyEffectFigureDamage(
                secondary.Id, Number("amount"), Audience, state.Window.FigureId, "cleave", state.Window.AttackId,
                new("cleave", Audience: DamageOrigin.Audience));
            state.Changed = true;
            return;
        }
        if (Step.Operation.Type == "blast" && after)
        {
            if (Value("attack.blastAllowed").ValueKind != JsonValueKind.True)
                return;
            var selected = Target();
            var primary = Reference("attack.target");
            var centerOnTarget = Arg("target").GetProperty("kind").GetString() == "target"
                || selected is not null && selected.Id == primary;
            var center = centerOnTarget && primary is not null && Reference("attack.targetKind") is { } kind
                ? new AttackTarget(kind, primary) : selected is null ? null : AsAttackTarget(selected);
            var blastCell = centerOnTarget ? SpatialAnchor("attack.targetCell")?.Point.Cell : selected?.Point.Cell;
            var doorCells = center?.Kind == "door" && Value("attack.doorCells") is { ValueKind: JsonValueKind.Array } saved
                ? saved.Deserialize<Cell[]>(Database.Json) : null;
            if (center is null || blastCell is null && doorCells is null)
                return;
            new BoardActions(rules.Room, Board, Seat, default, rules).ApplyEffectBlast(
                center, blastCell, Number("radius", 1), Number("amount"), Audience, null, false, state.Window.FigureId,
                mobileOrigin: centerOnTarget && Value("attack.mobileBlastOrigin").ValueKind == JsonValueKind.True,
                doorCells: doorCells, attackId: state.Window.AttackId, cause: new("blast", Audience: DamageOrigin.Audience));
            state.Changed = true;
            return;
        }
        if (Target() is not { } target)
            return;
        // 攻击流程负责按结算结果应用爆破和顺劈。
        var operation = Step.Operation;
        if (operation.Type == "blast" && state.Window.AttackId is null)
        {
            var center = target.Kind switch
            {
                "figure" or "hero" => new AttackTarget("figure", target.Id),
                "damageable" => new AttackTarget("token", target.Id),
                _ => new AttackTarget(target.Kind, target.Id)
            };
            Cell? centerCell = target.Figure is { X: { } x, Y: { } y }
                ? new Cell(x, y)
                : target.Kind is "space" or "damageable" or "door" ? target.Point.Cell : null;
            var excludedId = ArgText("excludeRef") is { } excludeRef ? Reference(excludeRef) : null;
            new BoardActions(rules.Room, Board, Seat, default, rules).ApplyEffectBlast(
                center, centerCell, Number("radius", 1), Number("amount"), Audience, excludedId,
                includeCenter: Arg("includeCenter").ValueKind == JsonValueKind.True, sourceFigureId: Source.FigureId,
                footprint: Arg("wholeFootprint").ValueKind == JsonValueKind.True ? target.Figure : null,
                attackId: state.Window.AttackId, cause: new("blast", Audience: DamageOrigin.Audience));
            state.Changed = true;
            return;
        }
        var arguments = new Dictionary<string, JsonElement>(operation.Arguments ?? []);
        arguments["targetId"] = JsonSerializer.SerializeToElement(target.Id);
        if (target.Point.Cell is { } cell)
            arguments["targetCell"] = JsonSerializer.SerializeToElement(cell, Database.Json);
        if (arguments.ContainsKey("amount"))
            arguments["amount"] = JsonSerializer.SerializeToElement(Number("amount"));
        if (arguments.ContainsKey("radius"))
            arguments["radius"] = JsonSerializer.SerializeToElement(Number("radius", 1));
        RecordOutput(operation.Type, arguments);
    }

    private void Output(string type, params (string Key, object? Value)[] arguments) =>
        RecordOutput(type, EffectRuntime.Fields(arguments));

    private void RecordOutput(string type, Dictionary<string, JsonElement> arguments, AttackFlag? rerollFlag = null)
    {
        rules.EffectOutputs.Add(new(state.Trigger.Key, type, arguments, state.Window.AttackId, Seat)
        {
            DamageSourceAudience = type is "blast" or "cleave" ? DamageOrigin.Audience : null,
            PublicRollValue = state.Window.AttackId is not null && EffectOutput.IsRollValue(type)
                ? Revealed || Source.PublicRollValue(Board) : null,
            RerollFlag = rerollFlag,
            Source = type is "rerollDie" or "replaceDefeat" || state.Window.AttackId is not null ? ChoiceSource : null,
            PublicReroll = type == "rerollDie" && PublicEffectStarted
        });
        state.Changed = true;
    }

    private string Period(string scope) => EffectRuntime.Period(Board, scope, state.Window.AttackId)
        ?? throw new OperationError($"效果需要当前有「{scope}」周期");
}
