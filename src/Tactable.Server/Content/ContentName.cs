namespace Tactable.Server.Content;

internal static class ContentName
{
    public static string Display(string name, string? nameZh) =>
        string.IsNullOrWhiteSpace(nameZh) ? name : nameZh.Trim();
}
