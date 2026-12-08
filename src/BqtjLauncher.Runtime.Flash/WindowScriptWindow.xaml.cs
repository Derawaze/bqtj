using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BqtjLauncher.Application;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>窗口快捷脚本的统一参数与监控面板；关闭面板只停止轮询，不停止游戏任务。</summary>
public partial class WindowScriptWindow : Window, IDisposable
{
    private readonly IWindowScriptClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Dictionary<string, string>? _constants;
    private WindowScriptRequest? _sequence;
    private string? _scriptName;
    private bool _refreshing;
    private bool _disposed;
    private string? _notice;

    public WindowScriptWindow(IWindowScriptClient client, string accountName, WindowScriptRequest? script = null)
    {
        _client = client;
        InitializeComponent();
        UpdateMaterialDifficulties();
        WindowName.Text = accountName + " · 快捷脚本";
        Operation.ItemsSource = new[] { "刷取每日材料", "修罗刷图", "日常操作" };
        ShuraDifficulty.ItemsSource = ShuraFarmOptions.Difficulties;
        ShuraDifficulty.SelectedItem = "修罗九";
        Operation.SelectedIndex = 0;
        if (script is not null) LoadScript(script);
        Loaded += async (_, _) => { await RefreshAsync(); if (!_disposed) _timer.Start(); };
        _timer.Tick += async (_, _) => await RefreshAsync();
        Closed += (_, _) => Dispose();
    }

    private void Operation_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (MaterialFields is null) return;
        _sequence = null; _scriptName = null;
        UpdateFields();
    }

    private void Map_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (Difficulty is not null) UpdateMaterialDifficulties();
    }

    private string SelectedMaterialMap => ((ComboBoxItem)Map.SelectedItem).Content.ToString()!;
    private void UpdateMaterialDifficulties()
    {
        var choices = DailyMaterialFarmOptions.DifficultiesFor(SelectedMaterialMap);
        Difficulty.ItemsSource = choices;
        Difficulty.SelectedItem = choices[^1];
    }

    private void UpdateFields()
    {
        MaterialFields.Visibility = _sequence is null && (string?)Operation.SelectedItem == "刷取每日材料" ? Visibility.Visible : Visibility.Collapsed;
        ShuraFields.Visibility = _sequence is null && (string?)Operation.SelectedItem == "修罗刷图" ? Visibility.Visible : Visibility.Collapsed;
        DailyFields.Visibility = _sequence is null && (string?)Operation.SelectedItem == "日常操作" ? Visibility.Visible : Visibility.Collapsed;
        SequenceFields.Visibility = _sequence is not null ? Visibility.Visible : Visibility.Collapsed;
        OperationPicker.Visibility = _sequence is null ? Visibility.Visible : Visibility.Collapsed;
        SequenceHeading.Visibility = _sequence is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChangeOperation_Click(object sender, RoutedEventArgs args)
    {
        _sequence = null; _scriptName = null; Operation.SelectedIndex = 0; UpdateFields();
    }

    /// <summary>表单和拖入操作使用同一参数结构，目标账号及存档由绑定窗口提供。</summary>
    private WindowScriptRequest ReadScript()
    {
        if (!decimal.TryParse(Speed.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var speed)) throw new InvalidDataException("请填写有效倍率。");
        if (_sequence is not null) return _sequence with { Speed = speed };
        var source = (string?)Operation.SelectedItem switch
        {
            "刷取每日材料" => ScriptSyntax.Statement("刷取每日材料", SelectedMaterialMap, (string)Difficulty.SelectedItem, Target.Text.Trim()),
            "修罗刷图" => ScriptSyntax.Statement("修罗刷图", (string)ShuraDifficulty.SelectedItem),
            "日常操作" => string.IsNullOrWhiteSpace(DailyName.Text) ? "日常操作" : ScriptSyntax.Statement("日常操作", DailyName.Text.Trim()),
            _ => throw new InvalidDataException("请选择操作。")
        };
        return new(_scriptName ?? (string)Operation.SelectedItem, source, speed, _constants);
    }

    private void LoadScript(WindowScriptRequest script)
    {
        _constants = script.Constants is null ? null : new(script.Constants);
        Speed.Text = script.Speed.ToString(CultureInfo.InvariantCulture);
        var operations = script.ReadOperations();
        _sequence = null;
        if (operations.Count == 1)
        {
            var operation = operations[0];
            Operation.SelectedItem = operation.Name;
            if (operation.Farming is { } farming)
            { Map.SelectedIndex = farming.Map == "苍木道" ? 1 : 0; Difficulty.SelectedItem = farming.Difficulty; Target.Text = farming.TargetArgument; }
            else if (operation.Shura is { } shura) ShuraDifficulty.SelectedItem = shura.Label;
            else DailyName.Text = operation.OfficialScriptName ?? "";
        }
        else
        {
            _sequence = script;
            SequenceList.ItemsSource = operations;
        }
        _scriptName = script.Name;
        UpdateFields();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _lifetime.IsCancellationRequested) return;
        _refreshing = true;
        try { Apply((await _client.SendAsync("status", token: _lifetime.Token)).Status); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Status.Text = _notice = error.Message; }
        finally { _refreshing = false; }
    }

    private void Apply(WindowScriptStatus? status)
    {
        if (status is null) return;
        StartButton.IsEnabled = !status.Running;
        PauseButton.IsEnabled = status.Running && !status.Paused;
        ContinueButton.IsEnabled = status.CanContinue;
        StopButton.IsEnabled = status.Running;
        Progress.ItemsSource = status.Updates;
        Status.Text = _notice ?? (status.Paused ? "已暂停" : status.Running ? "正在运行：" + status.Name
            : status.CanContinue ? "已中断，可继续未完成的语句。" : status.Updates.Count > 0 ? "运行完成，窗口保留。" : "从脚本管理拖入操作，确认参数后点击开始。");
    }

    private async Task SendControlAsync(string action, WindowScriptRequest? script = null)
    {
        try { _notice = null; Apply((await _client.SendAsync(action, script, token: _lifetime.Token)).Status); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Status.Text = _notice = error.Message; }
    }
    private async void Start_Click(object sender, RoutedEventArgs args)
    {
        try { await SendControlAsync("run", ReadScript()); }
        catch (Exception error) { Status.Text = _notice = error.Message; }
    }
    private async void Pause_Click(object sender, RoutedEventArgs args) => await SendControlAsync("pause");
    private async void Continue_Click(object sender, RoutedEventArgs args) => await SendControlAsync("continue");
    private async void Stop_Click(object sender, RoutedEventArgs args) => await SendControlAsync("stop");

    /// <summary>拖入内容只作为参数预览，点击开始后才接管窗口。</summary>
    public void AcceptScript(WindowScriptRequest script) { _notice = null; LoadScript(script); Activate(); }
    private void Script_Drop(object sender, System.Windows.DragEventArgs args)
    {
        try
        {
            if (args.Data.GetData(WindowScriptRequest.DragFormat) is not string json) return;
            var script = JsonSerializer.Deserialize<WindowScriptRequest>(json) ?? throw new InvalidDataException("脚本内容为空。");
            AcceptScript(script); args.Handled = true;
        }
        catch (Exception error) { Status.Text = _notice = error.Message; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop(); _lifetime.Cancel(); _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
