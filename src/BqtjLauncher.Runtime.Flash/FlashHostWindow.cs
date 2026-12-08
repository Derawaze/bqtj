using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BqtjLauncher.Application;
using BqtjLauncher.Domain;
using WinFormsDockStyle = System.Windows.Forms.DockStyle;
using WinFormsPanel = System.Windows.Forms.Panel;
using WinFormsScreen = System.Windows.Forms.Screen;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfContextMenu = System.Windows.Controls.ContextMenu;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMenuItem = System.Windows.Controls.MenuItem;
using WpfMessageBox = System.Windows.MessageBox;
using WpfSeparator = System.Windows.Controls.Separator;

namespace BqtjLauncher.Runtime.Flash;

/// <summary>承载单账号游戏、工具栏与加载层；窗口档位只改变客户区，游戏缩放交给原生宿主。</summary>
public sealed class FlashHostWindow : Window, IDisposable
{
    private WindowScriptTarget? _windowScriptTarget;
    private WindowScriptWindow? _windowScriptWindow;
    private readonly WindowCloseGuard _closeGuard;
    private AutomationSessionServer? _automationServer;
    private readonly bool _backgroundAutomation;
    private readonly bool _supportsDirectMode;
    private bool _automationWindowLocked;
    private bool _directFlashMode;
    private bool _changingFlashMode;
    private readonly Guid _accountId;
    internal const int NativeGameWidth = 950;
    internal const int NativeGameHeight = 600;
    private readonly NativeFlashHostController _flashHost;
    private readonly BqtjLauncher.Application.AccountCredential? _credential;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SpeedPreferenceStore _speedPreferenceStore;
    private readonly SpeedSelectionHistory _speedHistory;
    private readonly GameRuntimePreferenceStore _runtimePreferenceStore;
    private readonly Action<string>? _reportStartupDetail;
    private readonly Action<string>? _reportDiagnostic;
    private readonly WinFormsPanel _surface = new()
    {
        Dock = WinFormsDockStyle.Fill,
        BackColor = System.Drawing.Color.Black,
    };
    private readonly int _panelProcessId;
    private readonly string _baseTitle;
    private readonly bool _layoutProbeEnabled;
    private readonly Dictionary<decimal, WpfMenuItem> _speedItems = [];
    private readonly Dictionary<decimal, WpfMenuItem> _scaleItems = [];
    private WpfButton? _speedButton;
    private WpfButton? _scaleButton;
    private WpfButton? _muteButton;
    private WpfButton? _reloadButton;
    private WpfButton? _directModeButton;
    private WpfButton? _scriptsButton;
    private WindowsFormsHost? _gameHost;
    private TextBlock? _loadingText;
    private Grid? _gameArea;
    private WpfMenuItem? _recentSpeedItem;
    private GameRuntimePreferences _runtimePreferences;
    private decimal _windowScale;
    private decimal _startupAppliedScale;
    private bool _isFullScreen;
    private bool _keyboardSwapPending;
    private long _lastSpeedSwapTicks;
    private bool _disposed;

    /// <summary>创建单账号容器，读取显示偏好并保留启动自动登录所需凭据。</summary>
    public FlashHostWindow(
        Guid accountId,
        string accountName,
        FlashRuntimeOptions options,
        int panelProcessId,
        bool layoutProbeEnabled = false,
        bool isolationCompatibilityAudioDisabled = false,
        BqtjLauncher.Application.AccountCredential? credential = null,
        Guid? automationSessionId = null,
        Guid? controlSessionId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        ArgumentOutOfRangeException.ThrowIfLessThan(panelProcessId, 1);
        options.Validate();
        _accountId = accountId;
        _backgroundAutomation = automationSessionId.HasValue;
        _supportsDirectMode = (options.GamePageUri.Host is "sbai.4399.com" or "sda.4399.com")
            && GamePageHtml.TryValidate(options.GamePageUri.AbsoluteUri, out _)
            && options.GamePageUri.AbsolutePath == "/4399swf/upload_swf/ftp15/linxy/20150324/gun/v3740aa.htm";
        _directFlashMode = _supportsDirectMode;
        _automationWindowLocked = _backgroundAutomation;
        _credential = credential;
        _flashHost = new NativeFlashHostController(
            options.GamePageUri,
            audioControlEnabled: !isolationCompatibilityAudioDisabled);
        _speedPreferenceStore = new SpeedPreferenceStore(accountId);
        _speedHistory = new SpeedSelectionHistory(_speedPreferenceStore.LoadRecent());
        _runtimePreferenceStore = new GameRuntimePreferenceStore();
        _reportStartupDetail = options.ReportStartupDetail;
        _reportDiagnostic = options.ReportDiagnostic;
        _reportDiagnostic?.Invoke(
            $"容器就绪：账号={accountId:D} 已保存的上一档={_speedHistory.Previous?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "无"}");
        _runtimePreferences = _runtimePreferenceStore.Load();
        // 自动化只调整本次窗口，不覆盖用户共享的窗口档位和静音偏好。
        if (_backgroundAutomation)
            _runtimePreferences = _runtimePreferences with { WindowMode = GameWindowMode.Original };
        _panelProcessId = panelProcessId;
        _baseTitle = $"爆枪突击 - {accountName}";
        _layoutProbeEnabled = layoutProbeEnabled;
        Title = _baseTitle;
        var workArea = WinFormsScreen.FromPoint(System.Windows.Forms.Control.MousePosition).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var startupLayout = GameWindowStartupLayout.Calculate(
            _runtimePreferences.WindowMode,
            options.WindowWidth,
            options.WindowHeight,
            workArea.Width,
            workArea.Height,
            dpi.DpiScaleX,
            dpi.DpiScaleY);
        _windowScale = startupLayout.RequestedScale;
        // 脚本坐标使用真实950×600像素，不沿用屏幕自适应缩小档位。
        _startupAppliedScale = _automationWindowLocked ? 1m : startupLayout.AppliedScale;
        _isFullScreen = startupLayout.IsFullScreen;
        Width = startupLayout.Width;
        Height = startupLayout.Height;
        MinWidth = 500;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = WpfBrushes.Black;
        ResizeMode = _automationWindowLocked ? ResizeMode.CanMinimize : ResizeMode.CanResize;
        if (_isFullScreen)
        {
            // 在 Show() 前进入最大化无边框状态，避免先绘制普通窗口再切换全屏。
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }

        _surface.Resize += (_, _) =>
        {
            _flashHost.Resize(_surface.ClientSize.Width, _surface.ClientSize.Height);
            UpdateLayoutProbeTitle();
        };
        PreviewKeyDown += OnPreviewKeyDown;
        DpiChanged += OnAutomationDpiChanged;
        StateChanged += OnAutomationWindowRestored;
        // 窗口级热键在 OnSourceInitialized 注册；宿主输出行只用于现场日志。
        _flashHost.LineObserver = line =>
            _reportDiagnostic?.Invoke($"宿主输出：{line}");
        _flashHost.LoginDiagnosticObserver = message => _reportDiagnostic?.Invoke(message);

        if ((controlSessionId ?? automationSessionId) is { } windowSession) _windowScriptTarget = new(accountId, windowSession);
        _closeGuard = new(this,
            () => Task.FromResult<string?>(_automationWindowLocked ? "脚本正在运行，关闭游戏窗口会中断这个账号的任务。确定关闭？" : null),
            warning => WpfMessageBox.Show(this, warning, "关闭游戏窗口", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes);
        Content = BuildLayout();
        if ((controlSessionId ?? automationSessionId) is { } sessionId) EnableAutomation(sessionId);
    }

    /// <summary>容器仅开放自身会话的目标及临时倍率；宿主访问回到容器调度器执行。</summary>
    private void EnableAutomation(Guid sessionId)
    {
        _automationServer = new AutomationSessionServer(sessionId, _panelProcessId, async (request, token) =>
            await Dispatcher.InvokeAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (request.Command == "allow-close")
                {
                    // 已认证的面板正常收尾或退出，不再触发手动关窗确认。
                    _closeGuard.Approve();
                    return new AutomationSessionPipe.Response(sessionId);
                }
                if (_changingFlashMode && (request.Command is "target" or "lock-window"))
                    return new AutomationSessionPipe.Response(sessionId, Error: "unavailable");
                if (request.Command == "target")
                    return new AutomationSessionPipe.Response(sessionId,
                        AutomationTargetScanner.Read(sessionId, _accountId, _flashHost.AutomationProcessId, _surface.Handle));
                if (request.Command == "speed" && request.Speed.HasValue)
                {
                    var previous = await _flashHost.ApplySpeedAsync(SpeedMultiplier.Create(request.Speed.Value), token);
                    UpdateSpeedChecks();
                    return new AutomationSessionPipe.Response(sessionId, PreviousSpeed: previous.Value);
                }
                if (request.Command == "unlock-window")
                {
                    await ReleaseAutomationWindowLockAsync();
                    return new AutomationSessionPipe.Response(sessionId);
                }
                if (request.Command == "lock-window")
                {
                    await AcquireAutomationWindowLockAsync();
                    return new AutomationSessionPipe.Response(sessionId);
                }
                throw new InvalidOperationException("未知的自动化请求。");
            }, DispatcherPriority.Normal, token).Task.Unwrap().ConfigureAwait(false));
    }

    /// <summary>先校准真实客户区，显示加载提示，页面就绪后才显示原生游戏表面。</summary>
    public async Task StartAsync()
    {
        _surface.CreateControl();

        if (_isFullScreen)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (_surface.ClientSize.Width > 0 && _surface.ClientSize.Height > 0)
            {
                _startupAppliedScale = Math.Min(
                    (decimal)_surface.ClientSize.Width / NativeGameWidth,
                    (decimal)_surface.ClientSize.Height / NativeGameHeight);
            }
        }
        else
        {
            /*
             * 构造期只能预估 WPF 窗框；高 DPI 下 WindowsFormsHost 的真实像素尺寸可能不同。
             * 必须在创建原生浏览器前校准，否则固定 950×600 页面会在右侧和底部留下白边。
             */
            var targetWidth = Math.Max(
                1,
                (int)Math.Floor(NativeGameWidth * _startupAppliedScale));
            var targetHeight = Math.Max(
                1,
                (int)Math.Floor(NativeGameHeight * _startupAppliedScale));
            var actualSize = await FitClientAreaAsync(targetWidth, targetHeight);
            _startupAppliedScale = GameWindowSizing.CalculateContainedScale(
                actualSize.Width,
                actualSize.Height,
                NativeGameWidth,
                NativeGameHeight,
                _startupAppliedScale);
        }

        _flashHost.Start(
            _surface.Handle,
            _surface.ClientSize.Width,
            _surface.ClientSize.Height,
            _reportStartupDetail);

        _flashHost.ConfigureCredential(_credential);
        _flashHost.SetMuted(_runtimePreferences.IsMuted);

        // 加载阶段隐藏整个 HwndHost，而非用 WPF 遮罩盖住会穿透的 ActiveX 子窗口。
        Opacity = 1;
        ShowActivated = !_backgroundAutomation;
        if (!_backgroundAutomation) Activate();
        try
        {
            await StabilizeAndShowAsync(_lifetime.Token);
            if (!_disposed && _reloadButton is not null)
            {
                _reloadButton.IsEnabled = true;
                UpdateRenderingControls();
            }
        }
        catch (Exception exception) when (
            _lifetime.IsCancellationRequested
            && exception is OperationCanceledException
                or ObjectDisposedException
                or InvalidOperationException
                or IOException)
        {
            // 用户在加载期关闭窗口属于正常取消，不应误报“启动器初始化失败”。
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        RegisterRecentSpeedHotKey();
    }

    /// <summary>
    /// 把 F3 注册成容器窗口热键。窗口级热键由系统在该窗口处于前台时投递 WM_HOTKEY，
    /// 不依赖键盘焦点落在哪一个子窗口，因此游戏画面或 Flash 控件持有焦点时同样有效。
    /// 原生宿主的线程钩子只能看到部分消息，实测在 Flash 控件取走按键时收不到，
    /// 这里保留为兜底，两者共用同一段互换逻辑且不会互相触发。
    /// </summary>
    private void RegisterRecentSpeedHotKey()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            _reportDiagnostic?.Invoke("F3 热键未注册：容器窗口句柄尚未创建。");
            return;
        }

        if (RegisterHotKey(handle, RecentSpeedHotKeyId, NoRepeatModifier, VirtualKeyF3))
        {
            HwndSource.FromHwnd(handle)?.AddHook(OnContainerMessage);
            _reportDiagnostic?.Invoke("F3 热键已注册（窗口级，不依赖焦点）。");
            return;
        }

        // 注册失败（例如被其它程序占用）不阻止游戏启动，退回原生宿主钩子的旧行为。
        _reportDiagnostic?.Invoke(
            $"F3 热键注册失败，退回宿主钩子：win32={Marshal.GetLastWin32Error()}");
    }

    private IntPtr OnContainerMessage(IntPtr window, int message, IntPtr word, IntPtr value, ref bool handled)
    {
        if (message != WmHotKey || word.ToInt64() != RecentSpeedHotKeyId)
        {
            return IntPtr.Zero;
        }

        handled = true;
        OnF3HotKey();
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    private const int RecentSpeedHotKeyId = 0x0B03;
    private const int WmHotKey = 0x0312;
    private const uint NoRepeatModifier = 0x4000;
    private const uint VirtualKeyF3 = 0x72;

    protected override void OnClosed(EventArgs e)
    {
        Dispose();
        base.OnClosed(e);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _automationServer?.Dispose();
        _windowScriptWindow?.Close();
        _flashHost.Dispose();
        // 热键是系统级资源，窗口关闭时必须释放，否则同一账号再次启动容器会注册失败。
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            _ = UnregisterHotKey(handle, RecentSpeedHotKeyId);
        }
        _surface.Dispose();
        // 异步的启动/刷新收尾可能仍会读取取消状态；窗口关闭时只发出取消信号，
        // 避免提前释放令牌源导致异常筛选器在关闭路径上再次抛错。
        GC.SuppressFinalize(this);
    }

    private void UpdateLayoutProbeTitle()
    {
        if (_surface.ClientSize.Width <= 0 || _surface.ClientSize.Height <= 0)
        {
            return;
        }

        if (_layoutProbeEnabled)
        {
            Title = $"{_baseTitle} [layout:{_surface.ClientSize.Width}x{_surface.ClientSize.Height}]";
        }
    }

    /// <summary>组装游戏工具栏和加载区域；账号信息由启动器面板管理。</summary>
    private DockPanel BuildLayout()
    {
        _reloadButton = CreateButton("刷新游戏");
        _reloadButton.IsEnabled = false;
        _reloadButton.Click += async (_, _) => await RefreshFromToolbarAsync(_directFlashMode);

        _speedButton = CreateButton("变速");
        _speedButton.ToolTip = "本地播放倍率；F3 与上一档倍率互换";
        var speedMenu = CreateSpeedMenu();
        _speedButton.Click += (_, _) =>
        {
            speedMenu.PlacementTarget = _speedButton;
            speedMenu.IsOpen = true;
        };

        var scale = _scaleButton = CreateButton("窗口");
        scale.IsEnabled = !_automationWindowLocked;
        ToolTipService.SetShowOnDisabled(scale, true);
        scale.ToolTip = _automationWindowLocked ? "脚本运行中固定100%画面；结束或停止后可调整" : "按游戏原生 950×600 等比调整画面和窗口";
        var scaleMenu = CreateScaleMenu();
        scale.Click += (_, _) =>
        {
            scaleMenu.PlacementTarget = scale;
            scaleMenu.IsOpen = true;
        };

        var back = CreateButton("返回面板");
        back.Click += async (_, _) =>
        {
            await ActivatePanelAsync();
            Close();
        };

        _muteButton = CreateButton(string.Empty);
        _muteButton.ToolTip = "仅静音游戏，不影响系统和其他程序";
        _muteButton.Click += (_, _) => ToggleMuted();
        UpdateMuteButton();

        // 各入口随窗口宽度等分，窄窗口也保持一行。
        var buttons = new System.Windows.Controls.Primitives.UniformGrid
        {
            Rows = 1,
        };
        buttons.Children.Add(_reloadButton);
        if (_supportsDirectMode)
        {
            _directModeButton = CreateButton("开启 3D");
            ToolTipService.SetShowOnDisabled(_directModeButton, true);
            _directModeButton.Click += async (_, _) => await RefreshFromToolbarAsync(!_directFlashMode);
            buttons.Children.Add(_directModeButton);
        }
        buttons.Children.Add(_speedButton);
        buttons.Children.Add(scale);
        buttons.Children.Add(_muteButton);
        _scriptsButton = CreateButton("窗口脚本");
        ToolTipService.SetShowOnDisabled(_scriptsButton, true);
        _scriptsButton.Click += (_, _) => OpenWindowScript();
        buttons.Children.Add(_scriptsButton);
        buttons.Children.Add(back);
        UpdateRenderingControls();

        var toolbar = new Grid
        {
            MinHeight = 42,
            Background = new SolidColorBrush(WpfColor.FromRgb(28, 33, 43)),
        };
        toolbar.Children.Add(buttons);
        // Flash画面由独立原生子窗口承载，拖放接收区放在WPF工具栏，避免原生窗口吞掉拖放事件。
        toolbar.AllowDrop = true;
        toolbar.DragOver += (_, args) =>
        {
            args.Effects = args.Data.GetDataPresent(WindowScriptRequest.DragFormat) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            args.Handled = true;
        };
        toolbar.Drop += (_, args) =>
        {
            if (args.Data.GetData(WindowScriptRequest.DragFormat) is not string json) return;
            try
            {
                var script = System.Text.Json.JsonSerializer.Deserialize<WindowScriptRequest>(json)
                    ?? throw new InvalidDataException("脚本内容为空。");
                OpenWindowScript(script); args.Handled = true;
            }
            catch (Exception error) { WpfMessageBox.Show(this, error.Message, "窗口脚本"); }
        };

        _gameHost = new WindowsFormsHost { Child = _surface, Visibility = Visibility.Hidden };
        _loadingText = new TextBlock
        {
            Text = "正在加载游戏…",
            Foreground = WpfBrushes.LightGray,
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 16,
        };
        _gameArea = new Grid { Background = new SolidColorBrush(WpfColor.FromRgb(20, 25, 34)) };
        _gameArea.Children.Add(_loadingText);
        _gameArea.Children.Add(_gameHost);
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(_gameArea);
        return root;
    }

    /// <summary>菜单与拖放共用参数窗口；绑定构造时签发的会话，不读取面板当前选中账号。</summary>
    private void OpenWindowScript(WindowScriptRequest? script = null)
    {
        if (_windowScriptTarget is null) return;
        if (_changingFlashMode) throw new InvalidOperationException("游戏正在刷新，等画面出现后再运行脚本。");
        if (_windowScriptWindow is null)
        {
            _windowScriptWindow = new(new WindowScriptClient(_panelProcessId, _windowScriptTarget), _baseTitle, script) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            _windowScriptWindow.Closed += (_, _) => _windowScriptWindow = null;
        }
        else if (script is not null) _windowScriptWindow.AcceptScript(script);
        _windowScriptWindow.Show(); _windowScriptWindow.Activate();
    }

    /// <summary>两种渲染模式都能运行脚本，切换时等游戏重载完成再接管新控件。</summary>
    private void UpdateRenderingControls()
    {
        if (_directModeButton is not null)
        {
            _directModeButton.Content = _directFlashMode ? "关闭 3D" : "开启 3D";
            _directModeButton.IsEnabled = _reloadButton?.IsEnabled == true && !_automationWindowLocked;
            _directModeButton.ToolTip = _automationWindowLocked ? "请先结束本窗口脚本"
                : _directFlashMode ? "刷新并关闭 3D" : "刷新并开启 3D";
        }
        if (_scriptsButton is not null)
        {
            _scriptsButton.IsEnabled = _windowScriptTarget is not null && !_changingFlashMode;
            _scriptsButton.ToolTip = _changingFlashMode
                ? "等游戏刷新完成后运行脚本" : "将脚本管理中的操作拖到这里，确认参数后开始";
        }
    }

    /// <summary>普通刷新沿用当前模式，只有 3D 按钮改变此窗口的模式。</summary>
    private async Task RefreshFromToolbarAsync(bool directMode)
    {
        if (_reloadButton?.IsEnabled != true) return;
        if (_automationWindowLocked && directMode != _directFlashMode) return;
        _changingFlashMode = directMode != _directFlashMode;
        _reloadButton.IsEnabled = false;
        UpdateRenderingControls();
        try
        {
            await ReloadAndRevealAsync(directMode, _lifetime.Token);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or IOException or TimeoutException)
        {
            if (!_lifetime.IsCancellationRequested)
                WpfMessageBox.Show(this, exception.Message, "刷新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _changingFlashMode = false;
            if (!_disposed)
            {
                _reloadButton.IsEnabled = true;
                UpdateRenderingControls();
            }
        }
    }

    /// <summary>串行完成“等待稳定并显示”，防止旧刷新计时器提前显示新浏览器。</summary>
    private async Task StabilizeAndShowAsync(CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            await _flashHost.WaitForDisplayReadyAsync(cancellationToken);
            await HoldBlackFrameAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await _flashHost.ShowAsync(cancellationToken);
            SetLoading(false);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>刷新与其稳定等待属于同一事务；下一次刷新必须等本次显示完成。</summary>
    private async Task ReloadAndRevealAsync(bool directMode, CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            SetLoading(true);
            await _flashHost.ReloadAsync(directMode, cancellationToken);
            _directFlashMode = directMode;
            await _flashHost.WaitForDisplayReadyAsync(cancellationToken);
            await HoldBlackFrameAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await _flashHost.ShowAsync(cancellationToken);
            SetLoading(false);
        }
        catch (Exception exception) when (
            cancellationToken.IsCancellationRequested
            && exception is OperationCanceledException
                or ObjectDisposedException
                or InvalidOperationException
                or IOException)
        {
            // 关闭窗口会终止原生宿主和管道；此时安静结束刷新事务。
        }
        finally
        {
            if (!_disposed) SetLoading(false);
            _loadGate.Release();
        }
    }

    /// <summary>按用户要求在揭开画面前固定展示一秒黑底，冷启动与刷新共用且支持关闭取消。</summary>
    private async Task HoldBlackFrameAsync(CancellationToken cancellationToken)
    {
        if (_gameArea is not null) _gameArea.Background = WpfBrushes.Black;
        if (_loadingText is not null) _loadingText.Visibility = Visibility.Collapsed;
        // 先让黑底真正参与一次渲染，再开始计时；原生父窗口继续隐藏，避免 ActiveX 穿透。
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle, cancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
    }

    /// <summary>隐藏原生窗口期间保留布局尺寸；网络加载提示与揭开前的一秒黑底分别处理。</summary>
    private void SetLoading(bool loading)
    {
        if (_gameHost is not null) _gameHost.Visibility = loading ? Visibility.Hidden : Visibility.Visible;
        if (_loadingText is not null) _loadingText.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        if (loading && _gameArea is not null) _gameArea.Background = new SolidColorBrush(WpfColor.FromRgb(20, 25, 34));
    }

    private WpfContextMenu CreateSpeedMenu()
    {
        var menu = new WpfContextMenu();
        AddSpeedMenuItem(menu, "原速", SpeedMultiplier.Original);
        AddSpeedMenuItem(menu, "0.03倍", SpeedMultiplier.Create(0.03m));
        AddSpeedMenuItem(menu, "0.1倍", SpeedMultiplier.Create(0.1m));
        AddSpeedMenuItem(menu, "0.2倍", SpeedMultiplier.Create(0.2m));
        AddSpeedMenuItem(menu, "2倍", SpeedMultiplier.Create(2m));
        AddSpeedMenuItem(menu, "5倍", SpeedMultiplier.Create(5m));
        AddSpeedMenuItem(menu, "20倍", SpeedMultiplier.Create(20m));
        AddSpeedMenuItem(menu, "100倍", SpeedMultiplier.Create(100m));
        menu.Items.Add(new WpfSeparator());

        _recentSpeedItem = new WpfMenuItem();
        _recentSpeedItem.Click += async (_, _) =>
        {
            if (_speedHistory.Previous is { } previous)
            {
                await TryApplySpeedAsync(previous);
            }
        };
        menu.Items.Add(_recentSpeedItem);
        UpdateRecentSpeedItem();

        var custom = new WpfMenuItem { Header = "自定义…（0.01～100倍）" };
        custom.Click += async (_, _) =>
        {
            var initial = _flashHost.Current;
            var dialog = new CustomSpeedDialog(this, initial);
            if (dialog.ShowDialog() == true)
            {
                await TryApplySpeedAsync(dialog.SelectedMultiplier);
            }
        };
        menu.Items.Add(custom);
        UpdateSpeedChecks();
        return menu;
    }

    private void AddSpeedMenuItem(
        WpfContextMenu menu,
        string label,
        SpeedMultiplier multiplier)
    {
        var item = new WpfMenuItem
        {
            Header = label,
            IsCheckable = true,
        };
        item.Click += async (_, _) => await TryApplySpeedAsync(multiplier);
        _speedItems[multiplier.Value] = item;
        menu.Items.Add(item);
    }

    private async Task TryApplySpeedAsync(SpeedMultiplier multiplier)
    {
        try
        {
            var previous = await _flashHost.ApplySpeedAsync(multiplier, _lifetime.Token);
            _speedHistory.RecordSuccessfulTransition(previous, multiplier);
            if (_speedHistory.Previous is { } recent)
            {
                _speedPreferenceStore.SaveRecent(recent);
            }

            UpdateSpeedChecks();
            UpdateRecentSpeedItem();
            if (_speedButton is not null)
            {
                _speedButton.ToolTip =
                    $"当前：{multiplier.DisplayText}；F3 与上一档倍率互换";
            }
        }
        catch (Exception exception) when (_lifetime.IsCancellationRequested
            && exception is OperationCanceledException or ObjectDisposedException or InvalidOperationException or IOException)
        {
            // 窗口关闭取消变速请求，不再弹出已关闭窗口的提示。
        }
        catch (Exception exception) when (
            exception is FileNotFoundException
                or InvalidOperationException
                or UnauthorizedAccessException
                or IOException
                or TimeoutException)
        {
            WpfMessageBox.Show(
                this,
                exception.Message,
                "变速不可用",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void UpdateSpeedChecks()
    {
        foreach (var (value, item) in _speedItems)
        {
            item.IsChecked = value == _flashHost.Current.Value;
        }
    }

    private void UpdateRecentSpeedItem()
    {
        if (_recentSpeedItem is null)
        {
            return;
        }

        _recentSpeedItem.Header = _speedHistory.Previous is { } previous
            ? $"最近变速（{previous.DisplayText}，F3）"
            : "最近变速（暂无上一档，F3）";
        _recentSpeedItem.IsEnabled = _speedHistory.Previous is not null;
    }

    private async void OnPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key != Key.F3)
        {
            return;
        }

        e.Handled = true;
        _reportDiagnostic?.Invoke("容器窗口收到 F3（焦点在 WPF 侧）。");
        await ApplyRecentSpeedAsync();
    }

    /// <summary>
    /// F3 触发入口：窗口级热键与 WPF 焦点路径共用。两条路径可能在同一时刻到达，
    /// 因此这里做去重，实际互换在 UI 线程执行。
    /// </summary>
    private void OnF3HotKey()
    {
        // 窗口热键按住时会连续投递；用一个短保护窗口避免连续跳档。
        var now = Environment.TickCount64;
        if (now - _lastSpeedSwapTicks < SpeedSwapGuardMilliseconds)
        {
            return;
        }

        _lastSpeedSwapTicks = now;
        _reportDiagnostic?.Invoke(
            $"收到 F3：pending={_keyboardSwapPending} disposed={_disposed} previous={_speedHistory.Previous?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "无"}");
        if (_disposed || _keyboardSwapPending)
        {
            return;
        }

        _keyboardSwapPending = true;
        _ = Dispatcher.InvokeAsync(
            async () =>
            {
                try
                {
                    await ApplyRecentSpeedAsync();
                }
                finally
                {
                    _keyboardSwapPending = false;
                }
            });
    }

    private const long SpeedSwapGuardMilliseconds = 300;

    /// <summary>把当前档位换成上一档；没有上一档时保持原样。</summary>
    private async Task ApplyRecentSpeedAsync()
    {
        if (_speedHistory.Previous is not { } previous)
        {
            _reportDiagnostic?.Invoke("F3 互换已跳过：还没有上一档可换，请先在变速菜单里选一次档位。");
            return;
        }

        _reportDiagnostic?.Invoke(
            $"F3 互换：{_flashHost.Current.DisplayText} → {previous.DisplayText}");
        await TryApplySpeedAsync(previous);
    }

    /// <summary>跨显示器DPI变化后重新校准脚本画面的物理像素；锁定期间不能要求用户再点100%。</summary>
    private async void OnAutomationDpiChanged(object sender, System.Windows.DpiChangedEventArgs args)
        => await RefitLockedViewportAsync();

    private async void OnAutomationWindowRestored(object? sender, EventArgs args)
    {
        if (WindowState == WindowState.Normal) await RefitLockedViewportAsync();
    }

    /// <summary>最小化时保留等待，恢复可见后重新校准实际像素。</summary>
    private async Task RefitLockedViewportAsync()
    {
        if (!_automationWindowLocked || WindowState == WindowState.Minimized) return;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (_disposed || !_automationWindowLocked || WindowState == WindowState.Minimized) return;
        await FitWindowToGameScaleAsync(1m);
        SynchronizeViewport();
    }
    /// <summary>接管已有窗口时校准为100%，不写偏好、不激活；最小化保留暂停状态。</summary>
    private async Task AcquireAutomationWindowLockAsync()
    {
        if (_automationWindowLocked)
        {
            await RefitLockedViewportAsync();
            return;
        }
        _automationWindowLocked = true;
        UpdateRenderingControls();
        _isFullScreen = false;
        _windowScale = 1m;
        _startupAppliedScale = 1m;
        var minimized = WindowState == WindowState.Minimized;
        if (!minimized) WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanMinimize;
        if (_scaleButton is not null)
        {
            _scaleButton.IsEnabled = false;
            _scaleButton.ToolTip = "脚本运行中固定100%画面";
        }
        if (!minimized)
        {
            await FitWindowToGameScaleAsync(1m);
            SynchronizeViewport();
        }
        UpdateScaleChecks();
    }

    /// <summary>只在本账号的外部自动操作已结束后解除锁定；保持100%画面，供用户继续手动操作。</summary>
    private async Task ReleaseAutomationWindowLockAsync()
    {
        if (!_automationWindowLocked) return;
        _automationWindowLocked = false;
        UpdateRenderingControls();
        if (_scaleButton is not null)
        {
            _scaleButton.IsEnabled = true;
            _scaleButton.ToolTip = "按游戏原生 950×600 等比调整画面和窗口";
        }
        ResizeMode = ResizeMode.CanResize;
        // 停止时不把用户最小化的游戏弹回桌面；普通窗口只补偿边框变化，不改变位置。
        if (WindowState == WindowState.Normal)
        {
            await FitClientAreaAsync(NativeGameWidth, NativeGameHeight);
            SynchronizeViewport();
        }
    }

    private WpfContextMenu CreateScaleMenu()
    {
        var menu = new WpfContextMenu();
        AddScaleMenuItem(menu, "100%", 1m, GameWindowMode.Original);
        AddScaleMenuItem(menu, "150%", 1.5m, GameWindowMode.Scale150);
        AddScaleMenuItem(menu, "200%", 2m, GameWindowMode.Scale200);
        menu.Items.Add(new WpfSeparator());
        var fullScreen = new WpfMenuItem { Header = "全屏" };
        fullScreen.Click += async (_, _) =>
        {
            await ApplyFullScreenAsync();
            SaveWindowMode(GameWindowMode.FullScreen);
        };
        menu.Items.Add(fullScreen);
        UpdateScaleChecks();
        return menu;
    }

    private async Task ApplyWindowScaleAsync(decimal scale)
    {
        if (_automationWindowLocked) return;
        _isFullScreen = false;
        _windowScale = scale;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        await FitWindowToGameScaleAsync(scale);
        SynchronizeViewport();
        UpdateScaleChecks();
    }

    /// <summary>调整到请求档位；若屏幕限制尺寸，则回退到不裁切内容的最大等比客户区。</summary>
    private async Task FitWindowToGameScaleAsync(decimal scale)
    {
        var targetWidth = checked((int)(NativeGameWidth * scale));
        var targetHeight = checked((int)(NativeGameHeight * scale));
        var actualSize = await FitClientAreaAsync(targetWidth, targetHeight);
        // 锁定时保持目标档位，普通显示才允许回退到屏幕可容纳的较小档位。
        var reachedRequestedSize = _automationWindowLocked
            || GameWindowSizing.IsClientAreaFitted(actualSize.Width, actualSize.Height, targetWidth, targetHeight, scale == 1m);
        var appliedScale = reachedRequestedSize
            ? scale
            : GameWindowSizing.CalculateContainedScale(
                actualSize.Width,
                actualSize.Height,
                NativeGameWidth,
                NativeGameHeight,
                scale);

        if (Math.Abs(appliedScale - scale) > 0.001m)
        {
            /* 高分辨率档位超过桌面上限时，缩窄另一边以保持游戏原生宽高比。 */
            targetWidth = Math.Max(1, (int)Math.Floor(NativeGameWidth * appliedScale));
            targetHeight = Math.Max(1, (int)Math.Floor(NativeGameHeight * appliedScale));
            actualSize = await FitClientAreaAsync(targetWidth, targetHeight);
            appliedScale = GameWindowSizing.CalculateContainedScale(
                actualSize.Width,
                actualSize.Height,
                NativeGameWidth,
                NativeGameHeight,
                scale);
        }

        CenterOnCurrentScreen();
        UpdateLayoutProbeTitle();
    }

    /// <summary>迭代补偿 WPF 窗框与 DPI，返回最终实际客户区像素。</summary>
    private async Task<(int Width, int Height)> FitClientAreaAsync(
        int targetWidth,
        int targetHeight)
    {
        var requireFullViewport = targetWidth == NativeGameWidth && targetHeight == NativeGameHeight;
        var previous = (Width: 0, Height: 0);
        for (var attempt = 0; attempt < 4 && !_disposed; attempt++)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var clientWidth = _surface.ClientSize.Width;
            var clientHeight = _surface.ClientSize.Height;
            if (clientWidth <= 0 || clientHeight <= 0)
            {
                return (Math.Max(1, clientWidth), Math.Max(1, clientHeight));
            }

            if (GameWindowSizing.IsClientAreaFitted(clientWidth, clientHeight, targetWidth, targetHeight, requireFullViewport))
            {
                return (clientWidth, clientHeight);
            }

            var dpi = VisualTreeHelper.GetDpi(this);
            // 同一个欠尺寸结果重复时，多留一个物理像素，跨过分数DPI的布局舍入点。
            var repeated = requireFullViewport && previous == (clientWidth, clientHeight);
            previous = (clientWidth, clientHeight);
            var newWidth = GameWindowSizing.AdjustWindowDimension(
                ActualWidth,
                clientWidth,
                repeated && clientWidth < targetWidth ? targetWidth + 1 : targetWidth,
                dpi.DpiScaleX);
            var newHeight = GameWindowSizing.AdjustWindowDimension(
                ActualHeight,
                clientHeight,
                repeated && clientHeight < targetHeight ? targetHeight + 1 : targetHeight,
                dpi.DpiScaleY);
            Width = Math.Max(MinWidth, newWidth);
            Height = Math.Max(MinHeight, newHeight);
        }

        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        return (
            Math.Max(1, _surface.ClientSize.Width),
            Math.Max(1, _surface.ClientSize.Height));
    }

    private async Task ApplyFullScreenAsync()
    {
        if (_automationWindowLocked) return;
        _isFullScreen = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (_surface.ClientSize.Width <= 0 || _surface.ClientSize.Height <= 0)
        {
            return;
        }

        SynchronizeViewport();
        UpdateScaleChecks();
        UpdateLayoutProbeTitle();
    }

    /// <summary>档位切换完成后发送最终像素尺寸；补齐同尺寸切换、全屏和跨屏的布局通知。</summary>
    private void SynchronizeViewport() =>
        _flashHost.Resize(_surface.ClientSize.Width, _surface.ClientSize.Height);

    private void AddScaleMenuItem(
        WpfContextMenu menu,
        string label,
        decimal scale,
        GameWindowMode windowMode)
    {
        var item = new WpfMenuItem
        {
            Header = label,
            IsCheckable = true,
        };
        item.Click += async (_, _) =>
        {
            await ApplyWindowScaleAsync(scale);
            SaveWindowMode(windowMode);
        };
        _scaleItems[scale] = item;
        menu.Items.Add(item);
    }

    private void ToggleMuted()
    {
        var isMuted = !_runtimePreferences.IsMuted;
        _flashHost.SetMuted(isMuted);
        _runtimePreferences = _runtimePreferences with { IsMuted = isMuted };
        UpdateMuteButton();
        try
        {
            _runtimePreferenceStore.SetMuted(isMuted);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowPreferenceSaveWarning(exception);
        }
    }

    private void UpdateMuteButton()
    {
        if (_muteButton is not null)
        {
            _muteButton.Content = _runtimePreferences.IsMuted ? "取消静音" : "游戏静音";
        }
    }

    private void SaveWindowMode(GameWindowMode windowMode)
    {
        _runtimePreferences = _runtimePreferences with { WindowMode = windowMode };
        try
        {
            _runtimePreferenceStore.SetWindowMode(windowMode);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowPreferenceSaveWarning(exception);
        }
    }

    private void ShowPreferenceSaveWarning(Exception exception) => WpfMessageBox.Show(
        this,
        $"当前设置已经生效，但无法保存到本地：{exception.Message}",
        "设置未保存",
        MessageBoxButton.OK,
        MessageBoxImage.Warning);

    private void UpdateScaleChecks()
    {
        foreach (var (scale, item) in _scaleItems)
        {
            item.IsChecked = !_isFullScreen && scale == _windowScale;
        }
    }

    private void CenterOnCurrentScreen()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var workArea = WinFormsScreen.FromHandle(handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var position = GameWindowPlacement.CenterInWorkArea(
            workArea.Left,
            workArea.Top,
            workArea.Width,
            workArea.Height,
            ActualWidth,
            ActualHeight,
            dpi.DpiScaleX,
            dpi.DpiScaleY);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = position.Left;
        Top = position.Top;
    }

    private async Task ActivatePanelAsync()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var panel = Process.GetProcessById(_panelProcessId);
                if (panel.HasExited)
                {
                    return;
                }

                panel.Refresh();
                if (panel.MainWindowHandle != IntPtr.Zero)
                {
                    _ = ShowWindowAsync(panel.MainWindowHandle, 9);
                    _ = SetForegroundWindow(panel.MainWindowHandle);
                    return;
                }
            }
            catch (ArgumentException)
            {
                return;
            }

            await Task.Delay(100);
        }
    }

    private static WpfButton CreateButton(string text) => new()
    {
        Content = text,
        Width = double.NaN,
        Height = 30,
        MinHeight = 30,
        Margin = new Thickness(4, 6, 4, 6),
        Padding = new Thickness(8, 2, 8, 2),
        Background = new SolidColorBrush(WpfColor.FromRgb(55, 65, 82)),
        Foreground = WpfBrushes.White,
        BorderThickness = new Thickness(0),
    };

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr windowHandle, int command);

}

/// <summary>
/// 描述游戏窗口首次显示前需要应用的几何状态；纯计算 seam 用于锁定首帧尺寸回归。
/// </summary>
internal readonly record struct GameWindowStartupLayout(
    bool IsFullScreen,
    decimal RequestedScale,
    decimal AppliedScale,
    double Width,
    double Height)
{
    public static GameWindowStartupLayout Calculate(
        GameWindowMode windowMode,
        double originalWindowWidth,
        double originalWindowHeight,
        int workAreaWidth,
        int workAreaHeight,
        double dpiScaleX,
        double dpiScaleY)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(originalWindowWidth, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(originalWindowHeight, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(workAreaWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(workAreaHeight, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(dpiScaleX, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(dpiScaleY, 0);

        if (windowMode == GameWindowMode.FullScreen)
        {
            return new(true, 1m, 1m, originalWindowWidth, originalWindowHeight);
        }

        var requestedScale = windowMode switch
        {
            GameWindowMode.Scale150 => 1.5m,
            GameWindowMode.Scale200 => 2m,
            _ => 1m,
        };

        /*
         * WindowWidth/Height 是 96 DPI 下的 100% 外框基线。先剥离游戏区得到工具栏与窗框开销，
         * 再用物理工作区反推可容纳倍率，使首次 Show() 前就得到最终尺寸。
         */
        var chromeWidthDip = Math.Max(0, originalWindowWidth - FlashHostWindow.NativeGameWidth);
        var chromeHeightDip = Math.Max(0, originalWindowHeight - FlashHostWindow.NativeGameHeight);
        var availableGameWidth = Math.Max(1d, workAreaWidth - (chromeWidthDip * dpiScaleX));
        var availableGameHeight = Math.Max(1d, workAreaHeight - (chromeHeightDip * dpiScaleY));
        var containedScale = Math.Min(
            (double)requestedScale,
            Math.Min(
                availableGameWidth / FlashHostWindow.NativeGameWidth,
                availableGameHeight / FlashHostWindow.NativeGameHeight));
        var appliedScale = Math.Max(0.01m, (decimal)containedScale);
        var width = ((double)appliedScale * FlashHostWindow.NativeGameWidth / dpiScaleX)
            + chromeWidthDip;
        var height = ((double)appliedScale * FlashHostWindow.NativeGameHeight / dpiScaleY)
            + chromeHeightDip;

        return new(false, requestedScale, appliedScale, width, height);
    }
}
