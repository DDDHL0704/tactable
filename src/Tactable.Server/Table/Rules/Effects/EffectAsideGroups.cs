namespace Tactable.Server.Table.Rules.Effects;

// 任务把部署组放在一旁，之后再部署。沿用留组：不上场、不激活、不参与全灭判负。
internal sealed partial class EffectExecution
{
    private void SetAsideGroup()
    {
        bool Undeployed(GroupView group) => !group.SetAside && !group.IsCompanion
            && Board.Figures.Where(figure => figure.GroupId == group.Id).All(figure => figure is { X: null, Defeated: false });
        if (rules.Room.Mode != "skirmish" || Board.SkirmishSetupCompleted
            || Target(legal: item => Board.Groups.Find(group => group.Id == item.Id) is { } group && Undeployed(group)) is not { } target)
            return;
        var index = Board.Groups.FindIndex(group => group.Id == target.Id);
        Board.Groups[index] = Board.Groups[index] with { SetAside = true };
        rules.Log("group.setAside", $"{EffectLabel}，{target.Label} 放在一旁，稍后部署");
        state.Changed = true;
    }

    private void DeployAsideGroup()
    {
        if (Target(legal: item => Board.Groups.Find(group => group.Id == item.Id)?.SetAside == true) is not { } target)
            return;
        // 逐枚选格会停下来等玩家，排在当前效果后面。
        SkirmishGroupDeployment.DeployAside(rules, Board.Groups.Single(group => group.Id == target.Id), ArgText("regionId")!);
        state.Changed = true;
    }
}
