using System.Text.Json;
using Tactable.Geometry;
using Tactable.Server.Storage;
using Tactable.Server.Stories;
using Tactable.Server.Table.Rules;
using Tactable.Server.Table.Rules.Effects;

namespace Tactable.Server.Table;

internal sealed record ObjectGuard(AttackTarget Target, string? DoorInstance, int Damage, string Source,
    string? Audience, string Seat, string? Attacker, string? PrimaryAttackId, string Attribute, string[] Heroes, int Index = 0,
    string? AttackId = null, DamageCause Cause = default);

internal sealed partial class BoardActions
{
    internal const string GuardObject = "object.guard";

    private bool QueueObjectGuard(RuleBatchContext context, TokenView? token, StoryDoor? door, AttackTarget target,
        int damage, string source, string? audience, string? attacker, string? primaryAttackId, string attribute,
        string? attackId = null, DamageCause cause = default)
    {
        // 按本次伤害确定相邻者。大底座和多格目标都不能让同一英雄重复检定。
        var cells = door is null ? [] : DoorObjects.Cells(board, door);
        var heroes = board.Figures.Where(f => FigureDamage.IsHero(room, board, f) && CanBeAttacked(f)
            && !f.IsWounded && StoryVisibility.CanSeeFigure(board, f.Id, null)
            && FigureRules.CanTestAttribute(ActionEngine.Unit(room, f), attribute) && Adjacent(f))
            .Select(f => f.Id).ToArray();
        if (heroes.Length == 0)
            return false;

        var guard = new ObjectGuard(target, door is null ? null : board.DoorObjects[door.Id].InstanceId,
            damage, source, audience, seat, attacker, primaryAttackId, attribute, heroes, AttackId: attackId, Cause: cause);
        context.EnqueueContinuation(GuardObject, JsonSerializer.SerializeToElement(guard, Database.Json));
        return true;

        bool Adjacent(FigureView hero)
        {
            if (token is null)
                return cells.Any(cell => Occupies(hero, cell));
            var geometry = TableGeometry.For(board, room.Package, hero, ignoredTokenId: token.Id);
            return AttackParts(token).Any(part => geometry.IsAdjacent(MeasureTarget.ForFigure(hero.Id),
                MeasureTarget.At(new(part.X, part.Y))));
        }
    }

    private void ResumeGuardedAttack(RuleBatchContext rules, int damage)
    {
        board.Attack = CurrentAttack with { GuardedDamage = damage };
        OfferCleave(rules, FinalAttackResolution());
    }

    internal static void BeginObjectGuard(RuleBatchContext context, RuleTrigger trigger) =>
        ContinueObjectGuard(context, trigger.Data!.Value.Deserialize<ObjectGuard>(Database.Json)!, null);

    internal static void ContinueObjectGuard(RuleBatchContext context, ObjectGuard guard, bool? passed)
    {
        var board = context.Board;
        var primary = board.Attack is { Completion: null } current && current.Id == guard.PrimaryAttackId;
        var actions = new BoardActions(context.Room, board, guard.Seat, default, context);
        if (guard.Target.Kind == "token"
            ? !board.Tokens.Any(t => t.Id == guard.Target.Id && !t.IsIncapacitated)
            : board.DoorObjects.GetValueOrDefault(guard.Target.Id)?.InstanceId != guard.DoorInstance)
        {
            if (primary)
                actions.ResumeGuardedAttack(context, 0);
            return;
        }

        if (passed == true)
        {
            var hero = FigureDamage.RequireFigure(board, guard.Heroes[guard.Index - 1]);
            var tokens = board.Groups.Single(g => g.Id == hero.GroupId).ActivationTokens;
            var reduction = Math.Min(tokens, guard.Damage);
            context.Log(GuardObject, $"{GroupDisplay.InSentence(context.Room, board, hero)}检定成功，物件伤害减少 {reduction} 点。", guard.Audience);
            guard = guard with { Damage = guard.Damage - reduction };
        }

        // 即使先前的检定全额抵消伤害，其余健康英雄仍各检定一次。
        while (guard.Index < guard.Heroes.Length)
        {
            var hero = board.Figures.Find(f => f.Id == guard.Heroes[guard.Index]);
            guard = guard with { Index = guard.Index + 1 };
            if (hero is null || !CanBeAttacked(hero) || hero.IsWounded)
                continue;
            EffectExecution.TestObjectGuard(context, hero, guard);
            return;
        }

        if (primary)
        {
            actions.ResumeGuardedAttack(context, guard.Damage);
            return;
        }
        var actual = actions.ApplyObjectAttackDamage(context, guard.Target, guard.Damage, guard.Source,
            guard.Audience, guard.Attacker, guard.PrimaryAttackId, guarded: true, attackId: guard.AttackId, cause: guard.Cause);
        // 只改本次攻击主目标的实伤。爆破和顺劈不能覆盖主目标，也不改骰面合计。
        if (board.Attack is { Completion: { } completion } attack && attack.Id == guard.PrimaryAttackId)
        {
            completion.Window.Values!["attack.damageSuffered"] = JsonSerializer.SerializeToElement(actual);
            board.Attack = attack with { Completion = completion with { DamageSuffered = actual } };
        }
    }
}
