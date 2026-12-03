using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AgentBeacon.Indicator;
using AgentBeacon.Indicator.Core;
using AgentBeacon.Shared;
using WinForms = System.Windows.Forms;

namespace AgentBeacon.Indicator.WindowsTests;

static class Program
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int z, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out NativeRect rect);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [StructLayout(LayoutKind.Sequential)] struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] record struct NativePoint(int X, int Y);

    static object Field(object obj, string name) => obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj)!;
    static object? Invoke(object obj, string name, params object?[] args) => obj.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(obj, args);
    static void Set(object obj, string name, object? value) => obj.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(obj, value);
    static Dictionary<string, CardWindow> Cards(MainWindow main) => (Dictionary<string, CardWindow>)Field(main, "_cards");
    static LampModuleView Lamp(MainWindow main, string id) => ((Dictionary<string, LampModuleView>)Field(main, "_modules"))[id];
    static Rect Bounds(Window window)
    {
        Require(GetWindowRect(new WindowInteropHelper(window).Handle, out var rect), "cannot read HWND bounds");
        return new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }
    static CardWindow Card(MainWindow main) => ((Dictionary<string, CardWindow>)Field(main, "_cards")).Values.Single();
    static object Timer(MainWindow main) => ((IDictionary)Field(main, "_cardTimers"))["native-card"]!;
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exit = 1;
        app.Startup += async (_, _) =>
        {
            MainWindow? main = null;
            try
            {
                main = new MainWindow();
                main.GetType().GetField("_userMoved", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, true);
                void Snapshot()
                {
                    var sessions = new[] { ("native-top", "running"), ("native-card", "completed"), ("native-bottom", "running") }
                        .Select(pair => SessionViewModel.FromSnapshot(new SessionSnapshot
                        {
                            SessionId = pair.Item1, Status = pair.Item2, Agent = "Multimon test", UpdatedAt = DateTimeOffset.UtcNow,
                            Message = pair.Item1 == "native-card" ? "Multi-monitor placement validation" : null,
                        }, DateTimeOffset.UtcNow)).ToArray();
                    main.OnSnapshotReceived(sessions);
                    main.OnCardEvent(new CardEvent { Kind = CardEventKind.Show, Session = sessions[1], AutoHideAfterMs = 30000 });
                }

                Snapshot();
                await Task.Delay(400);
                var screens = WinForms.Screen.AllScreens;
                Require(screens.Length >= 2, "two monitors required for this validation");
                foreach (var screen in screens) Console.WriteLine($"MONITOR {screen.DeviceName} work={screen.WorkingArea}");

                foreach (var screen in screens.OrderByDescending(s => s.Primary))
                {
                    foreach (var nearLeft in new[] { false, true })
                    {
                        var card = Card(main);
                        var timer = Timer(main);
                        var work = screen.WorkingArea;
                        int x = nearLeft ? work.Left + 20 : work.Right - 260;
                        var before = GetForegroundWindow();
                        SetWindowPos(new WindowInteropHelper(main).Handle, IntPtr.Zero,
                            x, work.Top + 150, 0, 0, 0x0001 | 0x0004 | 0x0010);
                        await Task.Delay(500);
                        Require(WinForms.Screen.FromHandle(new WindowInteropHelper(main).Handle).DeviceName == screen.DeviceName,
                            "lamp must be on requested monitor");
                        Require(ReferenceEquals(timer, Timer(main)), "cross-monitor move must not replace stay timer");
                        if (nearLeft) Require(!card.IsVisible, "no room: suppress without covering lamps");
                        else Check(main, card, screen, "move with room");
                        Require(before == GetForegroundWindow(), "window positioning stole foreground focus");
                    }

                    // Exercise initial measurement on each monitor, not only reanchoring.
                    var screenWork = screen.WorkingArea;
                    SetWindowPos(new WindowInteropHelper(main).Handle, IntPtr.Zero,
                        screenWork.Right - 260, screenWork.Top + 150, 0, 0, 0x0001 | 0x0004 | 0x0010);
                    var retired = Card(main);
                    main.OnCardEvent(new CardEvent { Kind = CardEventKind.Hide,
                        Session = new SessionViewModel { SessionId = "native-card" } });
                    await Task.Delay(300);
                    Snapshot();
                    await Task.Delay(400);
                    Check(main, Card(main), screen, "new card");
                }

                // Cross monitors while an existing card is retracting.
                var finalCard = Card(main);
                main.OnCardEvent(new CardEvent { Kind = CardEventKind.Hide,
                    Session = new SessionViewModel { SessionId = "native-card" } });
                var target = screens.First(s => s.Primary).WorkingArea;
                SetWindowPos(new WindowInteropHelper(main).Handle, IntPtr.Zero,
                    target.Right - 260, target.Top + 150, 0, 0, 0x0001 | 0x0004 | 0x0010);
                await Task.Delay(500);
                Require(!finalCard.IsVisible && finalCard.Phase == CardWindow.CardPhase.Hidden,
                    "retraction must finish after crossing monitors");
                Console.WriteLine("PASS retract across monitors");

                Snapshot();
                await Task.Delay(400);
                var reused = Card(main);
                main.OnCardEvent(new CardEvent { Kind = CardEventKind.Hide,
                    Session = new SessionViewModel { SessionId = "native-card" } });
                await Task.Delay(40);
                var failure = new SessionViewModel
                {
                    SessionId = "native-card", Agent = "Multimon test", Status = "failed",
                    UpdatedAt = DateTimeOffset.UtcNow, Host = "host visibility test",
                    Message = string.Join("\n", Enumerable.Repeat("Long multiline failure message", 8)),
                };
                main.OnCardEvent(new CardEvent { Kind = CardEventKind.Show, Session = failure, AutoHideAfterMs = 30000 });
                await Task.Delay(400);
                Require(ReferenceEquals(reused, Card(main)), "Show during retract must reuse the tracked instance");
                Check(main, reused, WinForms.Screen.FromHandle(new WindowInteropHelper(main).Handle), "Show during retract with remeasure");

                var bottom = new SessionViewModel { SessionId = "native-bottom", Agent = "Multimon test",
                    Status = "completed", UpdatedAt = DateTimeOffset.UtcNow, Message = "Newest card" };
                main.OnSnapshotReceived(new[]
                {
                    new SessionViewModel { SessionId = "native-top", Agent = "Multimon test", Status = "running" },
                    failure, bottom,
                });
                main.OnCardEvent(new CardEvent { Kind = CardEventKind.Show, Session = bottom, AutoHideAfterMs = 30000 });
                await Task.Delay(500);
                var newest = ((Dictionary<string, CardWindow>)Field(main, "_cards"))["native-bottom"];
                Require(!reused.IsVisible && newest.IsVisible, "newest-wins collision policy must hide the older tall card");
                Check(main, newest, WinForms.Screen.FromHandle(new WindowInteropHelper(main).Handle), "multi-card collision", "native-bottom");
                main.OnCardEvent(new CardEvent { Kind = CardEventKind.Hide, Session = bottom });
                await Task.Delay(550);
                Require(reused.IsVisible, "suppressed older card should return during its original stay period");
                await VerifyGroupedCardsAndPersistence(screens, args.Contains("--pointer"));
                Console.WriteLine("PASS all native multi-monitor checks");
                exit = 0;
            }
            catch (Exception ex) { Console.WriteLine("FAIL " + ex); }
            finally
            {
                main?.Close();
                app.Shutdown();
            }
        };
        app.Run();
        return exit;
    }

    static void Check(MainWindow main, CardWindow card, WinForms.Screen screen, string scenario, string moduleId = "native-card")
    {
        var work = screen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(main);
        var module = ((Dictionary<string, LampModuleView>)Field(main, "_modules"))[moduleId];
        var corner = module.PointToScreen(new Point());
        var center = module.PointToScreen(new Point(0, module.ActualHeight / 2));
        var width = card.ActualWidth * dpi.DpiScaleX;
        var height = card.ActualHeight * dpi.DpiScaleY;
        var expectedLeft = corner.X - 12 * dpi.DpiScaleX - Math.Ceiling(width);
        var expectedTop = Math.Min(Math.Max(work.Top + 64 * dpi.DpiScaleY, center.Y - height / 2), work.Bottom - height);
        GetWindowRect(new WindowInteropHelper(card).Handle, out var rect);
        Console.WriteLine($"CHECK {screen.DeviceName} {scenario} DPI={dpi.DpiScaleX} lamp={corner} card=({rect.Left},{rect.Top},{rect.Right},{rect.Bottom}) expected=({expectedLeft},{expectedTop}) phase={card.Phase}");
        Require(card.IsVisible && card.Opacity == 1, "card must be visible");
        Require(Math.Abs(rect.Left - expectedLeft) <= 3, "physical left coordinate mismatch");
        Require(Math.Abs(rect.Top - expectedTop) <= 3, "physical top coordinate mismatch");
        Require(Math.Abs((rect.Right - rect.Left) - width) <= 3, "card DPI/physical width mismatch");
        Require(rect.Left >= work.Left - 1 && rect.Right <= work.Right + 1,
            "card must stay in target monitor horizontally");
        Require(rect.Top >= work.Top && rect.Bottom <= work.Bottom + 1,
            "card must stay inside target work area vertically");
        Console.WriteLine("PASS " + scenario);
    }

    static async Task VerifyGroupedCardsAndPersistence(WinForms.Screen[] screens, bool usePointer)
    {
        using var temporary = new TemporaryStateDirectory();
        var store = new IndicatorStateStore(temporary.Path);
        var primary = screens.First(s => s.Primary).WorkingArea;
        var main = new MainWindow(stateStore: store);
        var a = Session("group-a");
        var b = Session("group-b");
        var c = Session("group-c");
        try
        {
            Set(main, "_userMoved", true);
            main.OnSnapshotReceived([a, b, c]);
            Move(main, primary.Right - 300, primary.Top + 180);
            await Task.Delay(100);

            void Drop(string id, Point point)
            {
                Set(main, "_dragSessionId", id);
                var target = Invoke(main, "FindDrop", point);
                Invoke(main, "CancelLampDrag");
                Invoke(main, "ApplyLampDrop", id, target);
            }

            Point LampPoint(string id, double x, double y) => Lamp(main, id).PointToScreen(new Point(x, y));
            double ColumnX(string id) => LampPoint(id, Lamp(main, id).ActualWidth / 2, 0).X;
            if (usePointer)
            {
                var before = GetForegroundWindow();
                await DragWithPointer(main, LampPoint(b.SessionId, 42, 53), LampPoint(a.SessionId, 58, 53));
                Require(GetForegroundWindow() == before, "single-lamp drag must preserve foreground focus");
                await DragWithPointer(main, LampPoint(b.SessionId, 42, 53), LampPoint(c.SessionId, 48, 53),
                    cancel: () => System.Windows.Input.Mouse.Capture(null));
                Require(LampPoint(a.SessionId, 0, 0).Y == LampPoint(b.SessionId, 0, 0).Y,
                    "losing pointer capture cancels a valid drop");
                var panelBefore = Bounds(main);
                var start = LampPoint(a.SessionId, 42, 53);
                await DragWithPointer(main, start, start + new Vector(-90, 50), shift: true);
                var panelAfter = Bounds(main);
                Require(Math.Abs(panelAfter.X - panelBefore.X + 90) <= 8
                    && Math.Abs(panelAfter.Y - panelBefore.Y - 50) <= 8,
                    $"Shift drag moves the entire panel: before {panelBefore}, after {panelAfter}");
                Require(GetForegroundWindow() == before, "panel drag must preserve foreground focus");
                Console.WriteLine("PASS native pointer drag, capture cancellation and Shift drag");
            }
            else Drop(b.SessionId, LampPoint(a.SessionId, 70, 40));
            Require(LampPoint(a.SessionId, 0, 0).Y == LampPoint(b.SessionId, 0, 0).Y, "drop joins target row");
            Require(LampPoint(a.SessionId, 0, 0).X < LampPoint(b.SessionId, 0, 0).X, "drop inserts right of lamp");
            Require(Math.Abs(ColumnX(b.SessionId) - ColumnX(c.SessionId)) <= 1,
                "a grouped row and a standalone row share the rightmost lamp center");
            var leftLamp = Lamp(main, a.SessionId);
            var rightLamp = Lamp(main, b.SessionId);
            var leftHousing = (FrameworkElement)leftLamp.FindName("LampHousing");
            var rightHousing = (FrameworkElement)rightLamp.FindName("LampHousing");
            var scale = VisualTreeHelper.GetDpi(main).DpiScaleX;
            double housingGap = (rightHousing.PointToScreen(new Point()).X
                - leftHousing.PointToScreen(new Point(leftHousing.ActualWidth, 0)).X) / scale;
            Require(Math.Abs(housingGap - 28) <= 1, $"grouped housing spacing should be 28 DIP, got {housingGap:F1}");
            Require(leftHousing.ActualWidth == 42 && rightHousing.ActualWidth == 42, "housing stays 42 DIP wide");
            Invoke(main, "OnModuleRenamed", leftLamp, "一个用来验证省略号的较长灯名");
            main.UpdateLayout();
            var badge = (System.Windows.Controls.Border)leftLamp.FindName("LabelBadge");
            Require(badge.ActualWidth <= 64 && badge.ToolTip is System.Windows.Controls.ToolTip,
                "long labels fit the compact slot and provide a tooltip");
            Drop(b.SessionId, LampPoint(a.SessionId, 10, 40));
            Require(LampPoint(b.SessionId, 0, 0).X < LampPoint(a.SessionId, 0, 0).X, "reorder within row");
            var gap = LampPoint(a.SessionId, 30, IndicatorUiConstants.ModuleHeight + 5);
            Drop(b.SessionId, gap);
            Require(LampPoint(b.SessionId, 0, 0).Y > LampPoint(a.SessionId, 0, 0).Y, "drop in actual row gap creates a new row");
            Require(Lamp(main, a.SessionId).ActualWidth == 84 && Lamp(main, b.SessionId).ActualWidth == 84,
                "splitting restores both standalone widths");
            Drop(b.SessionId, LampPoint(a.SessionId, 70, 40));
            main.OnSnapshotReceived([c, b, a]);
            Require(LampPoint(a.SessionId, 0, 0).Y == LampPoint(b.SessionId, 0, 0).Y, "snapshot retains manual grouping");

            void Show(SessionViewModel vm, int ms = 10000) => main.OnCardEvent(new CardEvent
                { Kind = CardEventKind.Show, Session = vm, AutoHideAfterMs = ms });
            void Hide(SessionViewModel vm) => main.OnCardEvent(new CardEvent { Kind = CardEventKind.Hide, Session = vm });
            Show(a);
            await Task.Delay(350);
            var cardA = Cards(main)[a.SessionId];
            var originalTimer = ((IDictionary)Field(main, "_cardTimers"))[a.SessionId];
            double originalLeft = Bounds(cardA).Left;
            Show(b);
            Require(!Cards(main)[b.SessionId].IsVisible, "new card waits for the old card to move aside");
            await Task.Delay(450);
            var cardB = Cards(main)[b.SessionId];
            Require(cardB.IsVisible && Bounds(cardA).Right < Bounds(cardB).Left && Bounds(cardA).Left < originalLeft,
                "grouped cards appear left of the lamps in lamp order");
            Require(Bounds(cardB).Right < LampPoint(a.SessionId, 0, 0).X, "group anchor is the leftmost lamp");

            Hide(b);
            await Task.Delay(300);
            Show(b);
            Show(b); // A second Show supersedes the in-flight move-aside callback.
            await Task.Delay(450);
            cardB = Cards(main)[b.SessionId];
            Require(cardB.IsVisible && Bounds(cardA).Right < Bounds(cardB).Left,
                "consecutive Shows settle in order without a stale animation hiding either card");

            // Move the group so only one card fits, then free its slot.
            var dpi = VisualTreeHelper.GetDpi(main);
            Move(main, primary.Left + (int)(478 * dpi.DpiScaleX), primary.Top + 180);
            await Task.Delay(350);
            Require(!cardA.IsVisible && cardB.IsVisible, "width overflow prefers newest");
            Hide(b);
            await Task.Delay(550);
            Require(cardA.IsVisible && ReferenceEquals(originalTimer, ((IDictionary)Field(main, "_cardTimers"))[a.SessionId]),
                "overflowed card returns with original timer");
            Move(main, primary.Left + 20, primary.Top + 180);
            Show(a, 80);
            await Task.Delay(350);
            Move(main, primary.Right - 350, primary.Top + 180);
            await Task.Delay(350);
            Require(!Cards(main).ContainsKey(a.SessionId), "expired suppressed card never reappears");

            var other = screens.First(s => !s.Primary);
            if (usePointer)
            {
                var start = LampPoint(a.SessionId, 42, 53);
                await DragWithPointer(main, start,
                    new Point(other.WorkingArea.Right - 390, other.WorkingArea.Top + 220), shift: true);
                Require(WinForms.Screen.FromHandle(new WindowInteropHelper(main).Handle).DeviceName == other.DeviceName,
                    "Shift drag crosses monitors");
            }
            else Move(main, other.WorkingArea.Right - 340, other.WorkingArea.Top + 120);
            await Task.Delay(350);
            Invoke(main, "OnModuleRenamed", Lamp(main, a.SessionId), "主题A");
            Invoke(main, "SavePanelPosition");
            var saved = Bounds(main);
            main.Close();
            main = new MainWindow(stateStore: store);
            main.OnSnapshotReceived([c, b, a]);
            await Task.Delay(450);
            Require(Lamp(main, a.SessionId).AgentLabelText == "主题A", "name restored from combined file");
            Require(LampPoint(a.SessionId, 0, 0).Y == LampPoint(b.SessionId, 0, 0).Y, "group restored from combined file");
            Require(Math.Abs(ColumnX(b.SessionId) - ColumnX(c.SessionId)) <= 1,
                "rightmost lamp centers still align after restoring on the other monitor");
            Require(Math.Abs(Bounds(main).Right - saved.Right) <= 4 && Math.Abs(Bounds(main).Top - saved.Top) <= 4,
                $"panel restores on secondary screen: expected {saved}, actual {Bounds(main)}");
            Console.WriteLine("PASS grouping, ordered cards, overflow, timers and persistence");
        }
        finally { main.Close(); }
    }

    static SessionViewModel Session(string id) => new()
    {
        SessionId = id, Agent = "Grouping test", Status = "completed", UpdatedAt = DateTimeOffset.UtcNow,
    };

    static void Move(MainWindow main, int x, int y) => SetWindowPos(new WindowInteropHelper(main).Handle,
        IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);

    static async Task DragWithPointer(MainWindow main, Point from, Point to, bool shift = false,
        Action? cancel = null)
    {
        // Optional desktop check: only click if the test window owns the target pixel.
        Require(GetCursorPos(out var saved), "cannot read pointer position");
        var start = new NativePoint((int)from.X, (int)from.Y);
        Require(WindowFromPoint(start) == new WindowInteropHelper(main).Handle, "test lamp is covered");
        try
        {
            SetCursorPos(start.X, start.Y);
            await Task.Delay(50);
            if (shift) keybd_event(0x10, 0, 0, UIntPtr.Zero);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            await Task.Delay(100);
            for (int i = 1; i <= 5; i++)
            {
                var point = from + (to - from) * (i / 5.0);
                SetCursorPos((int)point.X, (int)point.Y);
                await Task.Delay(45);
            }
            if (cancel is not null)
            {
                cancel();
                await Task.Delay(80);
                Require(Field(main, "_dragSessionId") is null, "capture loss clears the pending gesture");
            }
        }
        finally
        {
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
            if (shift) keybd_event(0x10, 0, 2, UIntPtr.Zero);
            await Task.Delay(150);
            SetCursorPos(saved.X, saved.Y);
        }
    }

    sealed class TemporaryStateDirectory : IDisposable
    {
        private readonly System.IO.DirectoryInfo _directory = System.IO.Directory.CreateTempSubdirectory("agentbeacon-native-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
