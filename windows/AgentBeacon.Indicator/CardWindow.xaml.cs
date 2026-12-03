using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using AgentBeacon.Indicator.Core;

namespace AgentBeacon.Indicator;

public partial class CardWindow : Window
{
    // Reflow uses physical screen pixels. The slide in/out stays clipped
    // inside its slot, so it never slides across another card or a lamp.
    private static readonly DependencyProperty ScreenLeftProperty = DependencyProperty.Register(
        nameof(ScreenLeft), typeof(double), typeof(CardWindow),
        new PropertyMetadata(0.0, (d, _) => ((CardWindow)d).ApplyScreenPosition()));

    private double ScreenLeft
    {
        get => (double)GetValue(ScreenLeftProperty);
        set => SetValue(ScreenLeftProperty, value);
    }

    private readonly System.Windows.Media.TranslateTransform _slide = new();
    private int _animationVersion;
    private double _screenTop;

    public enum CardPhase { Hidden, Showing, Visible, Retracting }

    public string SessionId { get; private set; } = "";
    public CardPhase Phase { get; private set; }
    public event EventHandler? RetractCompleted;
    public event EventHandler? CloseRequested;

    public CardWindow()
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        CardBorder.RenderTransform = _slide;
        CloseButton.MouseLeftButtonUp += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyScreenPosition() => WindowScreenGeometry.Move(this, ScreenLeft, _screenTop);

    private void StopAnimations()
    {
        ++_animationVersion;
        BeginAnimation(ScreenLeftProperty, null);
        _slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        _slide.X = 0;
    }

    public void UpdateFrom(SessionViewModel vm)
    {
        SessionId = vm.SessionId;
        AgentText.Text = vm.Agent;
        StatusText.Text = StatusLabel(vm.Status);

        // 状态色装饰：左侧色条 + 圆点用灯的原色 hex；状态文字用加深变体
        // 保证浅色底上的可读性（黄色原色在白底上对比度不足）。
        var (lampHex, deepHex) = StatusColors(vm.Status);
        var lampBrush = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(lampHex));
        var deepBrush = new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(deepHex));
        AccentBar.Background = lampBrush;
        StatusDot.Fill = lampBrush;
        StatusText.Foreground = deepBrush;

        MessageText.Text = vm.Message ?? "";
        MessageText.Visibility = string.IsNullOrEmpty(vm.Message) ? Visibility.Collapsed : Visibility.Visible;
        SessionIdText.Text = "会话：" + vm.SessionId;
        HostText.Text = string.IsNullOrEmpty(vm.Host) ? "" : "主机：" + vm.Host;
        HostText.Visibility = string.IsNullOrEmpty(vm.Host) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>状态中文文案（卡片显示用；协议值本身不变）。</summary>
    private static string StatusLabel(string status) => status switch
    {
        "running" => "运行中",
        "approval" => "等待授权",
        "completed" => "已完成",
        "failed" => "失败",
        _ => throw new ArgumentException(
            $"unknown AgentBeacon status '{status}'; expected running/approval/completed/failed",
            nameof(status)),
    };

    /// <summary>
    /// Per-status decoration colors: (lampHex, deepHex). lampHex matches
    /// the traffic light exactly; deepHex is a darkened variant that stays
    /// readable on the light card background. Unknown status throws
    /// (fail-fast, same rule as everywhere else).
    /// </summary>
    private static (string LampHex, string DeepHex) StatusColors(string status) => status switch
    {
        "running" => ("#2F81F7", "#0969DA"),
        "approval" => ("#D29922", "#9A6700"),
        "completed" => ("#3FB950", "#1A7F37"),
        "failed" => ("#F85149", "#CF222E"),
        _ => throw new ArgumentException(
            $"unknown AgentBeacon status '{status}'; expected running/approval/completed/failed",
            nameof(status)),
    };

    public Size MeasureCard()
    {
        CardBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return CardBorder.DesiredSize;
    }

    public void Park()
    {
        StopAnimations();
        Hide();
        Phase = CardPhase.Hidden;
    }

    public void RestartShow(CardRectangle slot)
    {
        StopAnimations();
        SetSlot(slot);
        Phase = CardPhase.Showing;
        _slide.X = MeasureCard().Width;
        new WindowInteropHelper(this).EnsureHandle();
        ApplyScreenPosition();
        Show();
        NoActivateHelper.EnsureNoActivate(this);
        MoveToSlot(slot);
        SlideContent(_slide.X, 0, IndicatorUiConstants.CardSlideOutDurationMs,
            () => Phase = CardPhase.Visible);
    }

    public void MoveToSlot(CardRectangle slot)
    {
        SetSlot(slot);
        ApplyScreenPosition();
    }

    public void ReanchorTo(CardRectangle slot)
    {
        StopAnimations();
        MoveToSlot(slot);
        Phase = CardPhase.Visible;
    }

    public void MoveAside(CardRectangle slot, Action completed)
    {
        double current = ScreenLeft;
        ReanchorTo(slot);
        var version = _animationVersion;
        var animation = MakeAnimation(current, slot.Left, IndicatorUiConstants.CardReflowDurationMs);
        animation.Completed += (_, _) =>
        {
            if (version == _animationVersion) completed();
        };
        BeginAnimation(ScreenLeftProperty, animation);
    }

    public void SlideBackToRightOfModule()
    {
        if (Phase == CardPhase.Retracting) return;
        if (!IsVisible)
        {
            RetractImmediate();
            return;
        }
        double currentSlide = _slide.X;
        double currentLeft = ScreenLeft;
        StopAnimations();
        ScreenLeft = currentLeft;
        Phase = CardPhase.Retracting;
        SlideContent(currentSlide, MeasureCard().Width, IndicatorUiConstants.CardSlideBackDurationMs,
            RetractImmediate);
    }

    public void RetractImmediate()
    {
        Park();
        RetractCompleted?.Invoke(this, EventArgs.Empty);
    }

    private void SetSlot(CardRectangle slot)
    {
        _screenTop = slot.Top;
        ScreenLeft = slot.Left;
    }

    private void SlideContent(double from, double to, int duration, Action completed)
    {
        var version = _animationVersion;
        _slide.X = to;
        var animation = MakeAnimation(from, to, duration);
        animation.Completed += (_, _) =>
        {
            if (version == _animationVersion) completed();
        };
        _slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, animation);
    }

    private static DoubleAnimation MakeAnimation(double from, double to, int duration) => new()
    {
        From = from,
        To = to,
        Duration = TimeSpan.FromMilliseconds(duration),
        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        FillBehavior = FillBehavior.Stop,
    };
}
