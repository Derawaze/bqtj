using System.Text.RegularExpressions;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

public sealed partial class OfficialScriptExecutor
{
    private static readonly ScriptRect MaterialAssistantHeader = new(400, 0, 150, 50);
    private static readonly ScriptRect MaterialScriptList = new(90, 70, 210, 340);
    private static readonly ScriptRect MaterialEditButton = new(550, 70, 100, 45);
    private static readonly ScriptRect MaterialEditorScene = new(0, 0, 950, 600);
    private static readonly string[] MaterialPresetCommands = MaterialPreparationScript.Source.Split('\n').Skip(1).Select(EditorCommandKey).ToArray();

    /// <summary>继续刷材料时先接上已经打开的辅助编辑器，再回地图检查限额。</summary>
    private async Task RecoverOpenMaterialEditorAsync(Context context)
    {
        var header = await context.ReadAsync(MaterialAssistantHeader).ConfigureAwait(false);
        if (Unique(header, text => text == "助理") is null) return;
        var button = await context.ReadAsync(MaterialEditButton, header.SnapshotId).ConfigureAwait(false);
        if (Unique(button, IsFinishEditing) is not null)
            await CompleteMaterialHelperEditorAsync(context).ConfigureAwait(false);
        else if (Unique(button, text => text == "编辑") is null)
            throw new InvalidOperationException("未确认助理当前的编辑状态，已保留窗口。");
        await CloseMaterialAssistantAsync(context).ConfigureAwait(false);
    }

    /// <summary>材料语句每次会话只准备一次；准确同名即复用，新建时不改动已有脚本。</summary>
    private async Task PrepareMaterialScriptAsync(Context context)
    {
        await DismissSystemAsync(context).ConfigureAwait(false);
        context.Stage("准备飞行拾取：打开官方辅助脚本");
        await context.ClickTextAsync(new(0, 0, 950, 100), text => text == "助理", 0, -20).ConfigureAwait(false);
        await context.WaitTextAsync(MaterialAssistantHeader, text => text == "助理").ConfigureAwait(false);
        var list = await context.ReadAsync(MaterialScriptList).ConfigureAwait(false);
        if (Unique(list, text => text == MaterialPreparationScript.Name) is null)
        {
            if (!vision.SupportsTextInput) throw new NotSupportedException("首次创建辅助刷材料脚本需要协议9视觉组件。");
            await context.ClickAsync(82, 100).ConfigureAwait(false);
            await context.ClickTextAsync(MaterialEditButton, text => text == "编辑").ConfigureAwait(false);
            await CompleteMaterialHelperEditorAsync(context).ConfigureAwait(false);
        }
        // StartOfficial会自行打开助理，先收起本次编辑面板，再复用日常的运行确认与完成观察。
        await CloseMaterialAssistantAsync(context).ConfigureAwait(false);
        await StartOfficialAsync(context, MaterialPreparationScript.Name).ConfigureAwait(false);
        await WaitCompletionAsync(context).ConfigureAwait(false);
        // 上装备会留下背包；只关闭已确认的背包，不让它遮住后续城市入口。
        var bag = await context.ReadAsync(BagTitle).ConfigureAwait(false);
        if (Unique(bag, text => text == "背包") is not null)
        {
            await context.ClickAsync(885, 36).ConfigureAwait(false);
            await Task.Delay(250, context.Token).ConfigureAwait(false);
        }
        await DismissDailyPanelsAsync(context).ConfigureAwait(false);
    }

    /// <summary>填写只有默认标题的草稿；已经写完整的辅助脚本可以直接接着保存。</summary>
    private async Task CompleteMaterialHelperEditorAsync(Context context)
    {
        context.Stage("填写并保存官方辅助脚本");
        await context.WaitTextAsync(MaterialEditButton, IsFinishEditing).ConfigureAwait(false);
        // 窄裁剪会把《脚本6》读成“脚本6#”。从整屏取识别结果，仍只认编辑区内的标题及行数。
        var frame = await context.ReadAsync(MaterialEditorScene).ConfigureAwait(false);
        if (FindMaterialPresetTitle(frame) is null)
        {
            var title = FindBlankMaterialDraftTitle(frame)
                ?? throw new InvalidOperationException("未确认空白辅助脚本草稿，已保留编辑框。");
            if (!vision.SupportsTextInput) throw new NotSupportedException("填写辅助刷材料脚本需要协议9视觉组件。");
            // 单行已确认是默认标题，点击行右侧使光标落到末尾，再定向替换。
            await context.ClickAsync(615, 132).ConfigureAwait(false);
            await context.CaptureAsync().ConfigureAwait(false);
            await context.TypeTextAsync(new string('\b', Compact(title.Text).Length) + MaterialPreparationScript.Source).ConfigureAwait(false);
            await context.WaitMatchingFrameAsync(MaterialEditorScene, FindMaterialPresetTitle, 12).ConfigureAwait(false);
        }
        await context.ClickTextAsync(MaterialEditButton, IsFinishEditing).ConfigureAwait(false);
        await context.WaitTextAsync(MaterialEditButton, text => text == "编辑", 12).ConfigureAwait(false);
    }

    /// <summary>标题和一行计数须同时成立，避免接管时清掉用户已有脚本正文。</summary>
    internal static ScriptText? FindBlankMaterialDraftTitle(ScriptVisionFrame frame)
        => HasEditorLineCount(frame, 1) ? FindEditorTitle(frame, text => Regex.IsMatch(text, "^[《〈]脚本[0-9]*[》〉]$")) : null;

    /// <summary>核对已写入的预设；游戏行数漏读时，按原顺序核对可见指令，忽略OCR中的标点误差。</summary>
    internal static ScriptText? FindMaterialPresetTitle(ScriptVisionFrame frame)
    {
        var title = FindEditorTitle(frame, text => text.Trim('《', '》', '〈', '〉') == MaterialPreparationScript.Name);
        if (title is null || HasEditorLineCount(frame, MaterialPresetCommands.Length + 1)) return title;
        var commands = frame.Text.Where(line => line.Bounds.X is >= 330 and < 640
            && line.Bounds.Y > title.Bounds.Y + 12 && line.Bounds.Y < 285)
            .OrderBy(line => line.Bounds.Y).Select(line => EditorCommandKey(line.Text));
        return commands.SequenceEqual(MaterialPresetCommands) ? title : null;
    }

    private static bool HasEditorLineCount(ScriptVisionFrame frame, int lines)
        => frame.Text.Any(line => line.Bounds.X is >= 300 and < 470 && line.Bounds.Y is >= 70 and < 110
            && Compact(line.Text) == $"编辑中{lines}行");

    private static ScriptText? FindEditorTitle(ScriptVisionFrame frame, Func<string, bool> match)
        => Unique(frame with
        {
            Text = frame.Text.Where(line => line.Bounds.X is >= 330 and < 640
            && line.Bounds.Y is >= 115 and < 155).ToArray()
        }, match);

    private static string EditorCommandKey(string text)
        => string.Concat(Compact(text).ToUpperInvariant().Where(char.IsLetterOrDigit));

    private static bool IsFinishEditing(string text) => text is "完成编辑" or "完成";
    private static Task CloseMaterialAssistantAsync(Context context)
        => CloseObservedPanelAsync(context, MaterialAssistantHeader, frame => Unique(frame, text => text == "助理") is not null,
            (872, 27), "助理面板");
}
