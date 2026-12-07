using System.Text.Json.Serialization;

namespace Tactable.Server.Plans;

internal sealed record Plan(string Id, string Name, string PackageId, PlanGroup[] Groups, PlanCard[] Cards);
internal sealed record SavePlan(string Name, string PackageId, PlanGroup[] Groups, PlanCard[] Cards);
internal sealed record PlanGroup(string UnitDefId, int Count,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label);
internal sealed record PlanCard(string CardDefId, int Count);
