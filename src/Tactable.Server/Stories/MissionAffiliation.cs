using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal static class MissionAffiliation
{
    public static string? Seat(PackageDef package, FigureView figure) =>
        IgnoresAffiliation(Unit(package, figure)) ? null : figure.Owner;

    public static string? Faction(PackageDef package, FigureView figure)
    {
        var unit = Unit(package, figure);
        return IgnoresAffiliation(unit) ? null : unit?.Faction;
    }

    private static UnitDef? Unit(PackageDef package, FigureView figure) =>
        package.Units.FirstOrDefault(unit => unit.Id == figure.UnitDefId);

    private static bool IgnoresAffiliation(UnitDef? unit) => unit?.IgnoreMissionAffiliation == true;
}
