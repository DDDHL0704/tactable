using Tactable.Server.Content;
using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal StoryLog DeployFromEffect(string reference, string? regionId)
    {
        if (script.Setup?.Groups.Any(group => group.Ref == reference) == true)
            return Deploy(reference, regionId);

        var group = board.Groups.Find(item => item.Id == reference);
        if (group is null || group.Owner != "p1")
            throw new OperationError("找不到效果使用的指挥官方部署组");
        var unit = room.Package.Units.Single(item => item.Id == group.UnitDefId);
        var figures = board.Figures.Where(figure => figure.GroupId == group.Id).ToArray();
        if (!StatusDeployment.Options(board, room.Package, group, unit, figures).Deploy)
            throw new OperationError("所选部署组当前不能从预备部署区部署");

        var region = Regions.FirstOrDefault(item => item.Id == regionId)
            ?? throw new OperationError("当前地图找不到效果指定的部署区");
        return PlaceGroup(group, region.Cells, ContentName.Display(region.Name, region.NameZh));
    }
}
