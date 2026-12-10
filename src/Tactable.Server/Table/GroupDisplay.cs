using Tactable.Server.Stories;

namespace Tactable.Server.Table;

internal static class GroupDisplay
{
    public static string Group(BoardState board, GroupView group) => WithNumber(board, group, group.Label);

    public static string Figure(BoardState board, FigureView figure) =>
        board.Groups.Find(group => group.Id == figure.GroupId) is { } group
            ? WithNumber(board, group, figure.Label) : figure.Label;

    private static string WithNumber(BoardState board, GroupView group, string label)
    {
        var publicGroup = StoryVisibility.CanSeeGroup(board, group.Id, null);
        // 公开名称只按公开组数。私有组排在后面，避免通过公开编号看出预备组。
        var peers = board.Groups.Where(other => other.Owner == group.Owner && other.Label == group.Label
                && (!publicGroup || StoryVisibility.CanSeeGroup(board, other.Id, null)))
            .OrderByDescending(other => StoryVisibility.CanSeeGroup(board, other.Id, null)).ToArray();
        return peers.Length < 2 ? label : $"{label}（第 {Array.FindIndex(peers, other => other.Id == group.Id) + 1} 组）";
    }
}
