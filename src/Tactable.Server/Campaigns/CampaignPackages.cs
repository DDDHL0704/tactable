using Tactable.Server.Content;

namespace Tactable.Server.Campaigns;

// 最近用到的几场战役的内容包快照。每份解析要几百毫秒，占几十 MB，所以只留几份。
internal static class CampaignPackages
{
    private const int Limit = 4;
    private static readonly List<(string CampaignId, PackageDef Package)> recent = [];

    public static PackageDef? Find(string campaignId)
    {
        lock (recent)
        {
            var index = recent.FindIndex(item => item.CampaignId == campaignId);
            if (index < 0)
                return null;
            var found = recent[index];
            recent.RemoveAt(index);
            recent.Insert(0, found);
            return found.Package;
        }
    }

    public static void Remember(string campaignId, PackageDef package)
    {
        lock (recent)
        {
            recent.RemoveAll(item => item.CampaignId == campaignId);
            recent.Insert(0, (campaignId, package));
            if (recent.Count > Limit)
                recent.RemoveAt(Limit);
        }
    }
}
