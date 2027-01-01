using System.Globalization;
using System.Text.Json;
using Tactable.Server.Content;
using Tactable.Server.Storage;
using Tactable.Server.Stories;

namespace Tactable.Server.Table.Rules.Effects;

internal sealed partial class EffectExecution
{
    private string[] BorrowablePowerMarkerIds() =>
        Read<string[]>("markerIds") ?? InstanceMarkers.Power.Select(marker => marker.Id).ToArray();

    private IEnumerable<FigureView> PowerMarkerDonors(string[] markerIds)
    {
        var participant = Reference("attack.powerMarker.figure");
        var target = TargetSpecFor("target");
        var candidates = TargetCandidates(target)
            .Where(item => item.Figure is { IsIncapacitated: false } figure
                && figure.Owner == state.Window.Seat && figure.Id != participant)
            .Select(item => item.Figure!)
            .Where(figure => markerIds.Any(id => InstanceMarkers.Count(figure.Markers, id) > 0));
        return target?.Limit is { } limit ? candidates.Take(limit) : candidates;
    }

    internal bool HasPowerMarkerDonors() => PowerMarkerDonors(BorrowablePowerMarkerIds()).Any();

    private void PowerMarkerPermission()
    {
        if (state.Trigger.Timing != RuleTiming.AttackBeforePowerMarker || state.Window.AttackId is null)
            throw new OperationError("强化标记授权需要 attack.beforePowerMarker 时点");
        if (Step.Operation.Type == "convertPowerMarker")
        {
            Output("convertPowerMarker", ("markerId", ArgText("markerId")), ("as", ArgText("as")));
            return;
        }

        var markerIds = BorrowablePowerMarkerIds();
        var figures = PowerMarkerDonors(markerIds).Select(figure => figure.Id).ToArray();
        if (figures.Length > 0)
            Output("allowPowerMarker", ("figures", figures), ("markerIds", markerIds));
    }

    private sealed record MarkerHolder(string Id, string Label, string? Owner, string? Audience,
        InstanceMarkerView[]? Markers, int Index, ZoneState? Zone = null, bool IsDeploymentGroup = false,
        bool IsDefeatSnapshot = false, bool IsToken = false)
    {
        public bool IsFigure => Zone is null && !IsDeploymentGroup && !IsToken;
    }

    private string MarkerPromptLabel(MarkerHolder holder, string seat) => holder.IsFigure
        ? GroupDisplay.InSentence(rules.Room, Board, Board.Figures[holder.Index], seat) : holder.Label;

    private MarkerHolder? FindMarkerFigure(string? id, bool includeWithdrawn = false)
    {
        var index = Board.Figures.FindIndex(figure => figure.Id == id
            && (state.Window.Participates(figure) || OpeningHero(figure) || includeWithdrawn && figure.IsWithdrawn)
            && StoryVisibility.CanSeeGroup(Board, figure.GroupId, Seat));
        if (index < 0)
            return null;
        var figure = Board.Figures[index];
        return new(id!, GroupDisplay.InSentence(rules.Room, Board, figure), figure.Owner,
            FigureDamage.Audience(Board, figure.Id), figure.Markers, index);
    }

    private MarkerHolder? FindMarkerCard(string reference)
    {
        if (FindCard(reference) is not { } entry)
            return null;
        return MarkerCard(entry.Zone, entry.Index);
    }

    private MarkerHolder MarkerCard(ZoneState zone, int index)
    {
        var card = zone.Cards[index];
        var definition = rules.Room.Package.Cards.FirstOrDefault(definition => definition.Id == card.DefId);
        var label = definition is null ? "牌" : ContentName.Display(definition.Name, definition.NameZh);
        var owner = card.SecretOwner ?? zone.Owner;
        var audience = card.SecretOwner is not null || zone.Visibility != "all"
            ? StoryVisibility.Only(owner ?? Seat) : null;
        return new(card.Id, label, owner, audience, card.Markers, index, zone);
    }

    private MarkerHolder? FindDefeatedMarkers(string? id)
    {
        if (state.Trigger.Timing != RuleTiming.FigureDefeated || id != Reference("defeat.figure")
            || !rules.DefeatedMarkers.TryGetValue(state.Trigger.Key, out var markers))
            return null;
        var index = Board.Figures.FindIndex(item => item.Id == id && StoryVisibility.CanSeeGroup(Board, item.GroupId, Seat));
        if (index < 0)
            return null;
        var figure = Board.Figures[index];
        return new(figure.Id, GroupDisplay.InSentence(rules.Room, Board, figure), Reference("defeat.figure.owner"),
            FigureDamage.Audience(Board, figure.Id), markers, index, IsDefeatSnapshot: true);
    }

    private MarkerHolder? FindMarkerGroup(string? id)
    {
        var index = Board.Groups.FindIndex(group => group.Id == id && StoryVisibility.CanSeeGroup(Board, group.Id, Seat));
        if (index < 0)
            return null;
        var group = Board.Groups[index];
        var audience = StoryVisibility.CanSeeGroup(Board, group.Id, "p2") ? null : StoryVisibility.Only("p1");
        return new(group.Id, GroupDisplay.Group(Board, group), group.Owner, audience, group.Markers, index,
            IsDeploymentGroup: true);
    }

    private MarkerHolder? FindMarkerToken(string? id)
    {
        var index = Board.Tokens.FindIndex(token => token.Id == id
            && (Board.Story is null || StoryVisibility.CanSeeToken(Board.Story, token.Id, Seat)));
        if (index < 0)
            return null;
        var token = Board.Tokens[index];
        return new(token.Id, TokenFaces.PublicLabel(rules.Room, Board, token), token.Owner,
            Board.Story?.Tokens.GetValueOrDefault(token.Id)?.Audience, token.Markers, index, IsToken: true);
    }

    private MarkerHolder? SelectMarkerHolder(string targetKey, string cardKey, Func<MarkerHolder, bool>? legal = null,
        bool allowDefeatedSource = false, bool canStop = false)
    {
        if (ArgText(cardKey) is { } card)
        {
            var holder = FindMarkerCard(card);
            return holder is not null && (legal?.Invoke(holder) ?? true) ? holder : null;
        }
        var targetSpec = TargetSpecFor(targetKey);
        if (allowDefeatedSource
            && targetSpec is { Kind: "context", Selector: "defeat.figure" } spec
            && FindDefeatedMarkers(Reference("defeat.figure")) is { } defeated)
        {
            if (legal?.Invoke(defeated) == false)
                return null;
            var figure = Board.Figures[defeated.Index];
            var origin = SpatialAnchor("defeat.origin");
            var kind = Reference("defeat.kind") == "withdrawn" ? "hero" : "figure";
            var source = new EffectTarget(defeated.Id, defeated.Label, kind, defeated.Owner, default,
                EffectRuntime.FigureTags(rules.Room, Board, figure), figure, origin?.Cells ?? []);
            return Candidates(spec, limit: false, contextTarget: source, targetable: true).Length == 1 ? defeated : null;
        }
        var target = Target(targetKey, item => Holder(item) is { } holder && (legal?.Invoke(holder) ?? true),
            canStop ? "转交给谁？" : null, optional: canStop, skipLabel: "停止转交");
        return target is null ? null : Holder(target);

        MarkerHolder? Holder(EffectTarget item) => item.Kind == "deploymentGroup"
            ? FindMarkerGroup(item.Id)
            : item.Kind == "token" ? FindMarkerToken(item.Id)
            : FindMarkerFigure(item.Figure?.Id, targetSpec?.IncludeWithdrawn == true);
    }

    private MarkerHolder? MarkerPayer(MarkerCostSpec marker) => marker.Card is { } card
        ? FindMarkerCard(card) : FindMarkerFigure(Reference(marker.Figure));

    private bool MarkerCountMatches(ConditionExpr expression)
    {
        if (expression.Target is { } target)
        {
            // 待选数量上限不影响余额。
            var total = Candidates(target, limit: false).DistinctBy(candidate => candidate.Id)
                .Sum(candidate => MarkerTotal(candidate, expression.MarkerId!));
            return Compare(JsonSerializer.SerializeToElement(total), expression.Operator!, expression.Value!.Value);
        }

        var id = Reference(expression.Ref);
        var holder = expression.Card is { } card
            ? FindMarkerCard(card) : FindDefeatedMarkers(id) ?? FindMarkerFigure(id) ?? FindMarkerGroup(id) ?? FindMarkerToken(id);
        return holder is not null && Compare(
            JsonSerializer.SerializeToElement(InstanceMarkers.Count(holder.Markers, expression.MarkerId!)),
            expression.Operator!, expression.Value!.Value);
    }

    private void StoreMarkers(MarkerHolder holder, InstanceMarkerView[] markers)
    {
        var saved = markers.Length == 0 ? null : markers;
        if (holder.IsDefeatSnapshot)
            rules.DefeatedMarkers[state.Trigger.Key] = markers;
        else if (holder.Zone is { } zone)
            zone.Cards[holder.Index] = zone.Cards[holder.Index] with { Markers = saved };
        else if (holder.IsDeploymentGroup)
            Board.Groups[holder.Index] = Board.Groups[holder.Index] with { Markers = saved };
        else if (holder.IsToken)
            Board.Tokens[holder.Index] = Board.Tokens[holder.Index] with { Markers = saved };
        else
            Board.Figures[holder.Index] = Board.Figures[holder.Index] with { Markers = saved };
    }

    private void LogMarkerChange(MarkerHolder holder, string id, string label, int delta, string type = "effect.result")
    {
        var before = InstanceMarkers.Count(holder.Markers, id);
        var action = type == "effect.cost" ? "花费" : delta > 0 ? "获得" : "移除";
        var summary = BattleReport.Marker(holder.Label, label, before, before + delta);
        rules.Log(type, $"{EffectLabel}，{holder.Label} {action} {Math.Abs((long)delta)} 枚{label}，{before} → {before + (long)delta}。",
            StoryVisibility.Intersect(Audience, holder.Audience), summary: summary,
            resultOrder: type == "effect.cost" ? null : ResultOrder(summary));
    }

    private void SpendMarkers(MarkerHolder holder, string id, string label, int amount)
        => RemoveMarker(holder, id, label, amount, "effect.cost");

    private void RemoveMarker(MarkerHolder holder, string id, string label, int amount, string type)
    {
        StoreMarkers(holder, InstanceMarkers.Change(holder.Markers, id, label, -amount));
        LogMarkerChange(holder, id, label, -amount, type);
        NotifyMarkerDiscard(holder, id, amount);
    }

    private void NotifyMarkerDiscard(MarkerHolder holder, string id, int amount)
    {
        if (holder is { IsFigure: true, IsDefeatSnapshot: false, Owner: { } owner })
            EffectRuntime.EnqueueMarkerDiscard(rules, holder.Id, owner, id, amount,
                StoryVisibility.Intersect(Audience, holder.Audience));
    }

    private void SpendMarker()
    {
        var id = ArgText("markerId")!;
        var holder = SelectMarkerHolder("target", "card", item => InstanceMarkers.Count(item.Markers, id) > 0);
        if (rules.IsPaused)
            return;

        var amount = 0;
        if (holder is not null)
        {
            var label = InstanceMarkers.Label(holder.Markers, id);
            var prompt = $"{Source.PromptLabel}，{MarkerPromptLabel(holder, Seat)}要花几枚{label}？";
            var selected = PickMarkerAmount(InstanceMarkers.Count(holder.Markers, id), prompt);
            if (selected is null)
                return;
            amount = selected.Value;
            if (amount > 0)
            {
                SpendMarkers(holder, id, label, amount);
                state.Changed = true;
            }
        }
        state.Values[ArgText("storeAs")!] = JsonSerializer.SerializeToElement(amount);
    }

    private int? PickMarkerAmount(int balance, string prompt)
    {
        const int optionsPerChoice = 16;
        long first = 0;
        long last = balance;
        while (first < last)
        {
            // 大余额先选范围。每一步以范围起点和终点续跑，确认具体数量后才扣款。
            var width = (last - first) / optionsPerChoice + 1;
            var options = new List<ChoiceOptionView>();
            for (var start = first; start <= last; start += width)
            {
                var end = Math.Min(last, start + width - 1);
                var label = start == end ? $"{start} 枚" : $"{start}–{end} 枚";
                options.Add(new(start.ToString(CultureInfo.InvariantCulture), label));
            }
            if (Pick($"spendMarker:{first}:{last}", [.. options], prompt) is not { } selected)
                return null;
            first = int.Parse(selected, CultureInfo.InvariantCulture);
            last = Math.Min(last, first + width - 1);
        }
        return (int)first;
    }

    private void SpendMarkerForRoll()
    {
        const string choiceKey = "spendMarkerForRoll";
        var figure = ArgText("figure");
        if (state.Window.AttackId is null
            || figure == "attack.target" && EffectRuntime.Text(Value("attack.targetKind")) != "figure"
            || FindMarkerFigure(Reference(figure)) is not { } holder || holder.Owner != Seat)
            return;
        var id = ArgText("markerId")!;
        var remaining = InstanceMarkers.Count(holder.Markers, id);
        if (remaining == 0)
            return;

        var label = InstanceMarkers.Label(holder.Markers, id);
        if (state.Selections.Remove(choiceKey, out var selected))
        {
            if (selected == "finish")
                return;
            SpendMarkers(holder, id, label, 1);
            Output("modifyRoll", ("roll", "current"), ("field", selected), ("delta", 1));
            ApplyBeforeSurgeModifiers();
            state.Details.Add($"本次攻击的{RollFieldLabel(selected)} + 1。");
            remaining--;
        }
        if (remaining == 0)
            return;

        // 每次续跑只扣已确认的一枚。保留当前步骤，按扣款后的余额再询问。
        ChoiceOptionView[] options = [.. Read<string[]>("fields")!.Select(field => new ChoiceOptionView(field, $"{RollFieldLabel(field)} + 1")),
            new("finish", "结束")];
        Pick(choiceKey, options, $"{Source.PromptLabel}，{MarkerPromptLabel(holder, Seat)}可花{label}（剩余 {remaining} 枚）");
    }

    private IEnumerable<MarkerHolder> PlacedMarkers(string id)
    {
        foreach (var figure in Board.Figures)
            if (InstanceMarkers.Count(figure.Markers, id) > 0 && FindMarkerFigure(figure.Id) is { } actor)
                yield return actor;
        foreach (var group in Board.Groups)
            if (InstanceMarkers.Count(group.Markers, id) > 0 && FindMarkerGroup(group.Id) is { } deployment)
                yield return deployment;
        foreach (var token in Board.Tokens)
            if (InstanceMarkers.Count(token.Markers, id) > 0 && FindMarkerToken(token.Id) is { } tokenHolder)
                yield return tokenHolder;
        foreach (var zone in Board.Zones.Where(zone => zone.Kind == "play"))
            for (var index = 0; index < zone.Cards.Count; index++)
                if (InstanceMarkers.Count(zone.Cards[index].Markers, id) > 0)
                    yield return MarkerCard(zone, index);
    }

    private bool TakeFromSupply(MarkerHolder target, string id, string label, int limit)
    {
        // 全场共用供应。不可见的持有者也占用实物，但不能列进待选。
        var used = Board.Figures.Where(EffectRuntime.InPlay).Sum(f => (long)InstanceMarkers.Count(f.Markers, id))
            + Board.Groups.Sum(g => (long)InstanceMarkers.Count(g.Markers, id))
            + Board.Tokens.Sum(t => (long)InstanceMarkers.Count(t.Markers, id))
            + Board.Zones.Where(z => z.Kind == "play").SelectMany(z => z.Cards)
                .Sum(c => (long)InstanceMarkers.Count(c.Markers, id));
        var available = used < limit;
        if (!Read<bool>("moveExisting"))
            return available;

        // 已放置的标记只换位置。确认来源前不扣除，也不触发弃置响应。
        var sources = PlacedMarkers(id).Where(item => item.Id != target.Id && StoryVisibility.Allows(item.Audience, Seat)
            && (item.Zone is null || item.Zone.Cards[item.Index].FaceUp)).ToArray();
        if (sources.Length == 0)
            return available;
        var options = sources.Select(item =>
        {
            var name = item.IsToken ? TokenFaces.ChoiceLabel(Board, Seat, item.Id, item.Label) : MarkerPromptLabel(item, Seat);
            return new ChoiceOptionView(item.Id, $"从{name}挪1枚");
        }).ToList();
        if (available)
            options.Insert(0, new("@supply", "从供应拿1枚"));
        var selected = Pick("markerSupply", [.. options], $"{MarkerPromptLabel(target, Seat)}从哪里拿{label}？", optional: !available);
        if (selected == "@supply")
            return true;
        if (selected is null)
            return false;
        var source = sources.Single(item => item.Id == selected);
        StoreMarkers(source, InstanceMarkers.Change(source.Markers, id, label, -1));
        LogMarkerChange(source, id, label, -1);
        return true;
    }

    private void ChangeMarker()
    {
        var holder = SelectMarkerHolder("target", "card");
        if (holder is null)
            return;
        var id = ArgText("markerId")!;
        var delta = Number("delta", id == "power" ? 1 : int.MinValue);
        if (id == "power")
        {
            GainAnyPower(holder, delta);
            return;
        }
        delta = Math.Max(-InstanceMarkers.Count(holder.Markers, id), delta);
        if (delta == 0)
            return;
        var label = InstanceMarkers.Label(holder.Markers, id, ArgText("label"));
        if (Read<int?>("supplyLimit") is { } limit && !TakeFromSupply(holder, id, label, limit))
            return;
        var updated = InstanceMarkers.Change(holder.Markers, id, label, delta);
        if (holder.IsFigure && InstanceMarkers.IsPower(id))
            updated = LimitPower(holder, updated);
        if (rules.IsPaused)
            return;
        StoreMarkers(holder, updated);
        if (delta < 0)
            NotifyMarkerDiscard(holder, id, -delta);
        if (delta < 0 || !holder.IsFigure || !InstanceMarkers.IsPower(id))
            LogMarkerChange(holder, id, label, delta);
        else
            LogPowerGain(holder, $"获得 {delta} 枚{label}", updated);
        state.Changed = true;
    }

    private void TransferMarker()
    {
        var id = ArgText("markerId")!;
        var anyPower = id == "power";
        var all = ArgText("amount") == "all";
        var amount = all ? 1 : Number("amount", 1);
        bool HasMarkers(InstanceMarkerView[]? markers) => anyPower
            ? InstanceMarkers.Power.Any(marker => InstanceMarkers.Count(markers, marker.Id) >= amount)
            : InstanceMarkers.Count(markers, id) >= amount;

        var from = SelectMarkerHolder("target", "card", item => HasMarkers(item.Markers), allowDefeatedSource: true);
        if (from is null)
            return;
        var to = SelectMarkerHolder("destination", "destinationCard", canStop: Step.CanStopTransfer);
        if (to is null || (from.Id == to.Id && from.Zone == to.Zone && from.IsDeploymentGroup == to.IsDeploymentGroup))
            return;

        if (anyPower)
        {
            var options = InstanceMarkers.Power.Where(marker => InstanceMarkers.Count(from.Markers, marker.Id) >= amount)
                .Select(marker => new ChoiceOptionView(marker.Id, marker.Label)).ToArray();
            var selected = Pick("transferMarker:power", options, $"从{MarkerPromptLabel(from, Seat)}转交哪枚强化标记给{MarkerPromptLabel(to, Seat)}？");
            if (selected is null)
                return;
            id = selected;
        }
        var label = InstanceMarkers.Label(from.Markers, id);
        var updated = InstanceMarkers.Change(to.Markers, id, label, amount);
        if (to.IsFigure && InstanceMarkers.IsPower(id))
            updated = LimitPower(to, updated);
        if (rules.IsPaused)
            return;
        var fromMarkers = InstanceMarkers.Change(from.Markers, id, label, -amount);
        StoreMarkers(from, fromMarkers);
        StoreMarkers(to, updated);
        var remaining = InstanceMarkers.Count(updated, id);
        var result = to.IsFigure && InstanceMarkers.IsPower(id) ? PowerSummary(updated) : $"余 {remaining} 枚{label}";
        var summary = BattleReport.Marker(from.Label, label, InstanceMarkers.Count(from.Markers, id), InstanceMarkers.Count(fromMarkers, id))
            + "，" + (to.IsFigure && InstanceMarkers.IsPower(id) ? BattleReport.Power(to.Label, to.Markers, updated)
                : BattleReport.Marker(to.Label, label, InstanceMarkers.Count(to.Markers, id), remaining));
        rules.Log("effect.result", $"{EffectLabel}，从 {from.Label} 给 {to.Label} 转交 {amount} 枚{label}。{to.Label} {result}。",
            StoryVisibility.Intersect(Audience, StoryVisibility.Intersect(from.Audience, to.Audience)),
            summary: summary, resultOrder: ResultOrder(summary));
        state.Changed = true;
        if (all && HasMarkers(fromMarkers))
        {
            // 保留已选来源，每枚标记仍可另选接收者。下一步可与其他待选一起保存和续跑。
            var operation = Step.Operation;
            if (from.Zone is null && !from.IsDefeatSnapshot)
            {
                var target = new TargetSpec("context")
                {
                    Selector = from.Id,
                    ObjectKind = from.IsDeploymentGroup ? "deploymentGroup" : from.IsToken ? "token" : "figure"
                };
                var arguments = new Dictionary<string, JsonElement>(operation.Arguments!)
                {
                    ["target"] = JsonSerializer.SerializeToElement(target, Database.Json)
                };
                operation = operation with { Arguments = arguments };
            }
            // 第一枚必须分出，只有续转时才允许保留余下的标记。
            state.Steps.Insert(1, Step with { Operation = operation, CanStopTransfer = Arg("allowStop").ValueKind == JsonValueKind.True });
        }
    }

    private void ReadMarker()
    {
        var holder = SelectMarkerHolder("target", "card", allowDefeatedSource: true);
        if (!rules.IsPaused)
            state.Values[ArgText("storeAs")!] = JsonSerializer.SerializeToElement(
                InstanceMarkers.Count(holder?.Markers, ArgText("markerId")!));
    }

    private void GainAnyPower(MarkerHolder holder, int amount)
    {
        if (amount > 32)
            throw new OperationError("一次最多选择 32 枚强化标记");
        var updated = holder.Markers ?? [];
        var chosen = new List<string>();
        var options = InstanceMarkers.Power.Select(marker => new ChoiceOptionView(marker.Id, marker.Label)).ToArray();
        for (var index = 0; index < amount; index++)
        {
            var id = Pick($"power.gain.{index}", options, $"{MarkerPromptLabel(holder, holder.Owner ?? Seat)}第{index + 1}/{amount}枚强化选哪种？",
                choosingSeat: holder.Owner ?? Seat);
            if (id is null)
                return;
            chosen.Add(InstanceMarkers.Label(updated, id));
            updated = InstanceMarkers.Change(updated, id, chosen[^1], 1);
        }
        if (holder.IsFigure)
            updated = LimitPower(holder, updated);
        if (rules.IsPaused)
            return;
        StoreMarkers(holder, updated);
        LogPowerGain(holder, $"获得 {amount} 枚自选强化标记，选了{string.Join("、", chosen)}", updated);
        state.Changed = true;
    }

    internal bool HasRequiredPowerRecipient() =>
        state.Steps.FirstOrDefault()?.Operation.Type != "distributePowerMarkers"
        || Read<Dictionary<string, string>>("powerByDefenseDie") is not { } mapping
        || PowerRecipients(mapping).Any();

    private IEnumerable<(MarkerHolder Holder, ChoiceOptionView[] Types)> PowerRecipients(Dictionary<string, string>? mapping)
    {
        foreach (var candidate in TargetCandidates(TargetSpecFor("target")))
        {
            if (candidate.Figure is not { } figure || FindMarkerFigure(figure.Id) is not { } holder)
                continue;
            // 按当前面判定，避免把单次攻击临时增减的骰子带到激活结束后。
            var defense = FigureRules.CurrentFace(ActionEngine.Unit(rules.Room, figure), figure.IsWounded).Defense;
            var types = InstanceMarkers.Power
                .Where(marker => mapping is null || defense.Any(die => mapping.GetValueOrDefault(die) == marker.Id))
                .Select(marker => new ChoiceOptionView(marker.Id, marker.Label)).ToArray();
            if (types.Length > 0)
                yield return (holder, types);
        }
    }

    private void DistributePowerMarkers()
    {
        var fixedPower = ArgText("powerId");
        var amount = Math.Min(Number("amount"), fixedPower is null ? InstanceMarkers.Power.Length : InstanceMarkers.MaximumPowerLimit);
        if (amount == 0)
            return;
        var mapping = Read<Dictionary<string, string>>("powerByDefenseDie");
        var recipients = PowerRecipients(mapping).ToDictionary(item => item.Holder.Id, StringComparer.Ordinal);
        var recipientOptions = recipients.Values.Select(item => new ChoiceOptionView(item.Holder.Id, item.Holder.Label)).ToArray();
        var allowStop = Arg("allowStop").ValueKind == JsonValueKind.True;
        var used = new HashSet<string>(StringComparer.Ordinal);
        var grants = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var index = 0; index < amount; index++)
        {
            var recipient = Pick($"power.distribute.figure.{index}", recipientOptions,
                $"第{index + 1}/{amount}枚强化给谁？", optional: allowStop, skipLabel: "停止分配");
            if (recipient is null)
            {
                // 等待回复时不能提前写入。明确停止则结清已经选好的部分。
                if (rules.IsPaused || grants.Count == 0)
                    return;
                break;
            }
            // 普通分配要求种类各异，按防御骰分配时每枚独立选择。
            var types = recipients[recipient].Types.Where(option => !used.Contains(option.Id)).ToArray();
            var type = fixedPower ?? Pick($"power.distribute.type.{index}", types,
                $"第{index + 1}/{amount}枚强化选哪种？" + (mapping is null && amount > 1 ? "几枚不能重复" : ""));
            if (type is null)
                return;
            if (!grants.TryGetValue(recipient, out var granted))
                grants[recipient] = granted = [];
            granted.Add(type);
            if (mapping is null && fixedPower is null)
                used.Add(type);
        }

        // 待选会从本步开头恢复。所有接收者确认保留哪些标记后，再整批写入。
        var updates = new List<(MarkerHolder Holder, InstanceMarkerView[] Markers, int Amount)>();
        foreach (var (id, granted) in grants)
        {
            var holder = recipients[id].Holder;
            var updated = holder.Markers ?? [];
            foreach (var type in granted)
                updated = InstanceMarkers.Change(updated, type, InstanceMarkers.Label(updated, type), 1);
            updated = LimitPower(holder, updated, $"power.distribute.keep.{id}");
            if (rules.IsPaused)
                return;
            updates.Add((holder, updated, granted.Count));
        }
        foreach (var (holder, markers, count) in updates)
        {
            StoreMarkers(holder, markers);
            LogPowerGain(holder, $"获得 {count} 枚强化标记", markers);
        }
        state.Changed = true;
    }

    private InstanceMarkerView[] LimitPower(MarkerHolder holder, InstanceMarkerView[] updated, string choiceKey = "power.keep")
    {
        var power = updated.Where(marker => InstanceMarkers.IsPower(marker.Id)).ToArray();
        var limit = Math.Min(EffectRuntime.AdjustStat(Board, holder.Id, "powerLimit", InstanceMarkers.PowerLimit),
            InstanceMarkers.MaximumPowerLimit);
        if (power.Sum(marker => (long)marker.Count) <= limit)
            return updated;
        if (limit != InstanceMarkers.PowerLimit)
            return KeepPowerByType(holder, updated, power, limit, choiceKey);
        // 直接选保留的两枚。同类标记只生成一个选项，避免逐枚弃置时反复询问。
        var pairs = (from first in power
                     from second in power
                     where string.CompareOrdinal(first.Id, second.Id) < 0 || first.Id == second.Id && first.Count >= 2
                     select (first, second)).ToArray();
        var options = pairs.Select((pair, index) => new ChoiceOptionView(index.ToString(),
            pair.first.Id == pair.second.Id ? $"保留 2 枚{pair.first.Label}" : $"保留{pair.first.Label}和{pair.second.Label}")).ToArray();
        var selected = Pick(choiceKey, options, $"{MarkerPromptLabel(holder, holder.Owner ?? Seat)}最多留2枚强化标记，留哪2枚？",
            choosingSeat: holder.Owner ?? Seat);
        if (selected is null)
            return updated;
        var (firstKept, secondKept) = pairs[int.Parse(selected)];
        var other = updated.Where(marker => !InstanceMarkers.IsPower(marker.Id));
        return firstKept.Id == secondKept.Id
            ? [.. other, firstKept with { Count = 2 }]
            : [.. other, firstKept with { Count = 1 }, secondKept with { Count = 1 }];
    }

    private InstanceMarkerView[] KeepPowerByType(MarkerHolder holder, InstanceMarkerView[] updated,
        InstanceMarkerView[] power, int limit, string choiceKey)
    {
        var remaining = limit;
        var unprocessed = power.Sum(marker => (long)marker.Count);
        var kept = updated.Where(marker => !InstanceMarkers.IsPower(marker.Id)).ToList();
        // 按类别选保留数量，最多询问四次，避免列出所有组合。
        foreach (var marker in power)
        {
            unprocessed -= marker.Count;
            var minimum = (int)Math.Max(0, remaining - unprocessed);
            var maximum = Math.Min(remaining, marker.Count);
            var options = Enumerable.Range(minimum, maximum - minimum + 1)
                .Select(count => new ChoiceOptionView(count.ToString(), $"保留 {count} 枚{marker.Label}")).ToArray();
            var selected = Pick($"{choiceKey}.{marker.Id}", options,
                $"{MarkerPromptLabel(holder, holder.Owner ?? Seat)}最多持有 {limit} 枚强化标记，还可保留 {remaining} 枚",
                choosingSeat: holder.Owner ?? Seat);
            if (selected is null)
                return updated;
            var count = int.Parse(selected);
            if (count > 0)
                kept.Add(marker with { Count = count });
            remaining -= count;
        }
        return [.. kept];
    }

    private void LogPowerGain(MarkerHolder holder, string gain, InstanceMarkerView[] kept)
    {
        // 超限时可弃掉刚拿的那枚，按选择完成后的持有量报。
        var summary = BattleReport.Power(holder.Label, holder.Markers, kept);
        rules.Log("effect.result", $"{EffectLabel}，{holder.Label}{gain}。{holder.Label}{PowerSummary(kept)}。",
            StoryVisibility.Intersect(Audience, holder.Audience), summary: summary, resultOrder: ResultOrder(summary));
    }

    private static string PowerSummary(InstanceMarkerView[] markers) =>
        "持有" + string.Join("、", markers.Where(marker => InstanceMarkers.IsPower(marker.Id))
            .Select(marker => $" {marker.Count} 枚{marker.Label}"));
}
