namespace BqtjLauncher.Application;

/// <summary>修罗逐关任务的冻结参数；未指定等级时选择各关当前可用的最高难度，最高为修罗九。</summary>
public sealed record ShuraFarmOptions(int? Difficulty)
{
    private const string Numerals = "一二三四五六七八九";
    public static IReadOnlyList<string> Difficulties { get; } = new[] { "最高可选" }
        .Concat(Enumerable.Range(1, 9).Select(Name)).ToArray();
    public string Label => Difficulty is { } value ? Name(value) : "最高可选";
    public static string Name(int value) => "修罗" + Numerals[value - 1];

    /// <summary>编译阶段只接受已确认的九档难度，非法值不能进入游戏执行链。</summary>
    public static ShuraFarmOptions Parse(string difficulty)
    {
        if (difficulty == "最高可选") return new(Difficulty: null);
        var index = difficulty.StartsWith("修罗", StringComparison.Ordinal) && difficulty.Length == 3
            ? Numerals.IndexOf(difficulty[2]) : -1;
        if (index < 0) throw new InvalidDataException("修罗难度为最高可选，或修罗一至修罗九。");
        return new(index + 1);
    }
}
