namespace BqtjLauncher.Application;

/// <summary>官方材料准备脚本。切换P1为小白，再穿戴飞行和视距装备。</summary>
public static class MaterialPreparationScript
{
    public const string Name = "辅助刷材料脚本";
    public const string Source = """
        《辅助刷材料脚本》
        购买,龙首,纪念币,1
        切换P1,小白
        上装备,p1,龙首
        上装备,p1,远视镜
        上装备,p1,超远视镜
        """;
}
