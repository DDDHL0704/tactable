using System.Text.Json.Serialization;
using Tactable.Geometry;

namespace Tactable.Server.Table;

public sealed record RollView(
    string Id, long Seq, string Seat, string Kind, string? Label, string? AttackerFigureId,
    string? TargetFigureId, AttackMeasure? Measure, RollDie[] Dice, RollModifiers Modifiers,
    AttackTally? Tally, bool Applied)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackSteps? Steps { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTally? Estimate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AttackTarget? Target { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetInstanceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WeaponCardId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetAudience { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Automatic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Cell? TargetCell { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetLabel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TargetMultiCell { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Seed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionTestView? Test { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? AttackDetails { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DamageSuffered { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MissReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RequiredAccuracy { get; init; }
}
public sealed record InteractionTestView(string RuleId, int Required, int Rolled, int Total, int Retained, bool Passed)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Penalty { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AutomaticSuccesses { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PriorRetained { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SuccessModifier { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Operation { get; init; }
}
public sealed record AttackTarget(string Kind, string Id)
{
    internal static AttackTarget Read(OperationInput input)
    {
        var candidate = new OperationInput(input.Property("target"));
        return new(candidate.Text("kind"), candidate.Text("id"));
    }
}
public sealed record AttackMeasure(int? Distance, bool Los, bool Ranged);
public sealed record RollDie(string DieId, string Pool, int Face, bool Rerolled = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ResultRemoved { get; init; }
    public int RerollCount => Rerolled ? 1 : 0;
}
public sealed record RollModifiers(
    int Damage, int Surge, int Accuracy, int Block, int Evade, int Pierce, int SurgeSpent, string[] Notes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Dodge = 0);
public sealed record AttackTally(
    int Damage, int Surge, int Accuracy, int Block, int Evade, int Dodge, int NetSurge, int NetDamage, bool? Hit);
