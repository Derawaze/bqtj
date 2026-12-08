using System.Windows;
using System.Windows.Controls;
using BqtjLauncher.Application;
using BqtjLauncher.Runtime.Flash;

namespace BqtjLauncher.Desktop;

/// <summary>面板与编辑器共用窗口选择；只列本面板现有窗口，选中后打开同一套快捷参数面板。</summary>
internal static class WindowScriptPicker
{
    private static readonly Dictionary<WindowScriptTarget, WindowScriptWindow> Windows = [];

    public static async Task OpenAsync(Window owner, WindowScriptEndpoint? endpoint, WindowScriptRequest? script = null, Guid? profile = null)
    {
        if (endpoint is null) throw new InvalidOperationException("窗口脚本入口尚未就绪。");
        var windows = await endpoint.WindowsAsync();
        var selected = profile is { } id ? windows.FirstOrDefault(window => window.Target.ProfileId == id) : windows.Count == 1 ? windows[0] : null;
        if (selected is null && windows.Count == 0) throw new InvalidOperationException("请先启动游戏并进入存档。");
        if (selected is null)
        {
            var choices = new ComboBox { ItemsSource = windows, DisplayMemberPath = "Name", SelectedIndex = 0, Margin = new Thickness(0, 12, 0, 18) };
            var start = new Button { Content = "使用这个窗口", Padding = new Thickness(14, 7, 14, 7), HorizontalAlignment = HorizontalAlignment.Right };
            var content = new StackPanel { Margin = new Thickness(20) };
            content.Children.Add(new TextBlock { Text = "目标游戏窗口" }); content.Children.Add(choices); content.Children.Add(start);
            var picker = new Window { Title = "选择窗口", Owner = owner, Content = content, Width = 360, Height = 205, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            start.Click += (_, _) => { selected = (ScriptWindowInfo)choices.SelectedItem; picker.DialogResult = true; };
            if (picker.ShowDialog() != true) return;
        }
        var target = selected!.Target;
        if (!Windows.TryGetValue(target, out var panel))
        {
            // 独立顶层窗口不设置Owner，账号面板最小化时仍可查看和控制脚本。
            panel = new WindowScriptWindow(endpoint.Client(target), selected.Name, script);
            Windows[target] = panel;
            panel.Closed += (_, _) => Windows.Remove(target);
        }
        else if (script is not null) panel.AcceptScript(script);
        panel.Show();
        if (panel.WindowState == WindowState.Minimized) panel.WindowState = WindowState.Normal;
        panel.Activate();
    }
}
