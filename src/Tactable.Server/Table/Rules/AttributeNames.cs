namespace Tactable.Server.Table.Rules;

internal static class AttributeNames
{
    internal static string Display(string attribute) => string.Join(" + ",
        attribute.Split(" + ", StringSplitOptions.None).Select(DisplaySingle));

    private static string DisplaySingle(string attribute) => attribute switch
    {
        "strength" => "力量",
        "insight" => "洞察",
        "tech" => "技术",
        _ => attribute
    };
}
