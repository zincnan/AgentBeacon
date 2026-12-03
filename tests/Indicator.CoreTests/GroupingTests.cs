using AgentBeacon.Indicator.Core;

namespace AgentBeacon.Indicator.CoreTests;

public static partial class Program
{
    private static Task LampGroupingStableOrder()
    {
        var state = new IndicatorState();
        var layout = new LampGroupLayout(state);
        Assert(layout.EnsureSessions(["a", "b", "c"]), "new sessions create rows");
        Assert(state.Groups.Count == 3, "one row per new session");
        string group = state.Groups[0].Id;
        Assert(layout.Join("b", group, "a"), "join before a");
        Assert(layout.Join("b", group, null), "reorder b to the right");
        Assert(!layout.EnsureSessions(["c", "b", "a"]), "snapshot cannot reorder lamps");
        Assert(layout.EnsureSessions(["d"]), "new session at bottom");
        Assert(state.Groups.Select(g => string.Join(",", g.Sessions)).SequenceEqual(["a,b", "c", "d"]),
            "stable rows and order");
        return Task.CompletedTask;
    }

    private static Task LampGroupingSplitAndRestore()
    {
        var state = new IndicatorState();
        var layout = new LampGroupLayout(state);
        layout.EnsureSessions(["a", "b", "c"]);
        string group = state.Groups[0].Id;
        string next = state.Groups[2].Id;
        layout.Join("b", group, null);
        Assert(layout.VisibleGroups(["c"]).Single().Id == next, "empty rows take no space");
        Assert(layout.VisibleGroups(["b", "a"]).Single().Sessions.SequenceEqual(["a", "b"]), "restore original row");
        Assert(layout.Split("b", next), "create a new row in the gap");
        Assert(state.Groups.Select(g => g.Sessions.Single()).SequenceEqual(["a", "b", "c"]), "split before c");
        return Task.CompletedTask;
    }

    private static Task GroupedCardsInsertAndCompact()
    {
        var work = new CardRectangle(0, 64, 1400, 800);
        var a = new GroupedCardInput("a", "row", 0, 1100, 300, 260, 130, 1);
        var b = new GroupedCardInput("b", "row", 1, 1100, 300, 300, 100, 2);
        var single = AnchoredCardLayout.Compute([a], work, 12, 12);
        var both = AnchoredCardLayout.Compute([b, a], work, 12, 12);
        Assert(single["a"].Right == 1088 && both["b"].Right == 1088, "group's nearest slot is fixed");
        Assert(both["a"].Right == both["b"].Left - 12, "a shifts left to make space for b");
        Assert(both["a"].Top == 235 && both["b"].Top == 250, "different measured heights share a center");
        var remaining = AnchoredCardLayout.Compute([a], work, 12, 12);
        Assert(remaining["a"] == single["a"], "a compacts when b closes");
        return Task.CompletedTask;
    }

    private static Task GroupedCardsPreferNewestAndStayOnScreen()
    {
        var work = new CardRectangle(-1920, 529, 1920, 968);
        var old = new GroupedCardInput("old", "row", 1, -1430, 550, 300, 130, 1);
        var newer = old with { SessionId = "new", LampOrder = 0, ShowOrdinal = 2 };
        var overflow = AnchoredCardLayout.Compute([old, newer], work, 12, 12);
        Assert(overflow.Keys.SequenceEqual(["new"]), "recent Show wins regardless of lamp order");
        Assert(overflow["new"] == new CardRectangle(-1742, 529, 300, 130), "physical coordinates and safe top");
        Assert(AnchoredCardLayout.Compute([old], work, 12, 12).ContainsKey("old"), "older can fit after new disappears");
        Assert(AnchoredCardLayout.Compute([old with { GroupLeft = -1800 }], work, 12, 12).Count == 0,
            "no left-edge clamp over the lamp");
        Assert(AnchoredCardLayout.Compute([old with { Height = 1000 }], work, 12, 12).Count == 0,
            "a card taller than the work area is suppressed");
        return Task.CompletedTask;
    }

    private static Task GroupedCardsAvoidOtherRows()
    {
        var work = new CardRectangle(0, 64, 1250, 650);
        var old = new GroupedCardInput("old", "one", 0, 1100, 240, 300, 250, 1);
        var fresh = old with { SessionId = "fresh", GroupId = "two", GroupCenterY = 360,
            Height = 110, ShowOrdinal = 2 };
        Assert(AnchoredCardLayout.Compute([old, fresh], work, 12, 12).Keys.SequenceEqual(["fresh"]),
            "across rows the newer card wins a collision");
        var wideRow = new CardRectangle(850, 300, 350, 108);
        Assert(AnchoredCardLayout.Compute([old], work, 12, 12, [wideRow]).Count == 0,
            "a tall card cannot cover another row's lamps");
        var clamped = AnchoredCardLayout.Compute([fresh with { GroupCenterY = 800 }], work, 12, 12);
        Assert(clamped["fresh"].Bottom == work.Bottom, "bottom clamp");
        return Task.CompletedTask;
    }

    private static Task IndicatorStateMigrationAndRoundTrip()
    {
        var root = Directory.CreateTempSubdirectory("agentbeacon-grouping-");
        try
        {
            var exe = root.CreateSubdirectory("indicator");
            var cwd = root.CreateSubdirectory("cwd");
            File.WriteAllText(Path.Combine(root.FullName, "agentbeacon.json"), "{}");
            File.WriteAllText(Path.Combine(cwd.FullName, "agentbeacon.json"), "{}");
            Assert(IndicatorStateStore.ResolveRoot(exe.FullName, cwd.FullName) == root.FullName, "root beats working directory");
            string legacy = Path.Combine(root.FullName, "lamp-labels.json");
            File.WriteAllText(legacy, """{"a":"核心任务"}""");
            File.WriteAllText(Path.Combine(exe.FullName, "lamp-labels.json"), """{"a":"old","b":"测试"}""");
            File.WriteAllText(Path.Combine(cwd.FullName, "lamp-labels.json"), """{"b":"older","c":"cwd"}""");
            var store = new IndicatorStateStore(root.FullName, exe.FullName, cwd.FullName);
            var state = store.Load();
            Assert(File.Exists(store.DataPath) && File.Exists(legacy), "migration preserves source and writes combined file");
            Assert(state.Labels["a"] == "核心任务" && state.Labels["b"] == "测试" && state.Labels["c"] == "cwd",
                "migration preserves label precedence");
            var layout = new LampGroupLayout(state);
            layout.EnsureSessions(["a", "b"]);
            layout.Join("b", state.Groups[0].Id, "a");
            state.Panel = new PanelPosition { Monitor = "left", RightDip = 20, TopDip = 80 };
            Assert(store.Save(state), "atomic replacement");
            File.WriteAllText(legacy, """{"a":"ignored"}""");
            var restored = store.Load();
            Assert(restored.Groups.Single().Sessions.SequenceEqual(["b", "a"]), "group order survives reload");
            Assert(restored.Labels["a"] == "核心任务" && restored.Panel is { Monitor: "left", RightDip: 20, TopDip: 80 },
                "name and position survive reload with no second migration");
        }
        finally { root.Delete(recursive: true); }
        return Task.CompletedTask;
    }

    private static Task IndicatorStateProtectsUnreadableFile()
    {
        var root = Directory.CreateTempSubdirectory("agentbeacon-grouping-");
        try
        {
            foreach (var data in new[] { "{", "[]", "{}", """{"version":2}""" })
            {
                var store = new IndicatorStateStore(root.FullName);
                File.WriteAllText(store.DataPath, data);
                var state = store.Load();
                Assert(!store.Save(state) && File.ReadAllText(store.DataPath) == data,
                    "invalid or unsupported file is preserved");
            }
        }
        finally { root.Delete(recursive: true); }
        return Task.CompletedTask;
    }
}
