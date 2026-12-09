using Tactable.Server.Table;

namespace Tactable.Server.Stories;

internal sealed partial class StoryEngine
{
    internal StoryLog DeployFromEffect(string reference, string? regionId)
    {
        if (script.Setup?.Groups.Any(group => group.Ref == reference) != true)
            throw new OperationError("找不到效果使用的剧本部署组");
        return Deploy(reference, regionId);
    }
}
