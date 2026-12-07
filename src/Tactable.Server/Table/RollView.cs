namespace Tactable.Server.Table;

public sealed record RollView(
    string Id, long Seq, string Seat, string Kind, string? Label, string? AttackerFigureId,
    string? TargetFigureId, AttackMeasure? Measure, RollDie[] Dice, RollModifiers Modifiers,
    AttackTally? Tally, bool Applied);
public sealed record AttackMeasure(int? Distance, bool Los, bool Ranged);
public sealed record RollDie(string DieId, string Pool, int Face, bool Rerolled = false);
public sealed record RollModifiers(
    int Damage, int Surge, int Accuracy, int Block, int Evade, int Pierce, int SurgeSpent, string[] Notes);
public sealed record AttackTally(
    int Damage, int Surge, int Accuracy, int Block, int Evade, int Dodge, int NetSurge, int NetDamage, bool? Hit);
