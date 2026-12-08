namespace Tactable.Server.Table;

internal static class CellLabel
{
    public static string For(int x, int y) => $"第 {y + 1} 行第 {x + 1} 列";
}
