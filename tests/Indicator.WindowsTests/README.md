# Windows Multi-Monitor Regression

Run on an interactive Windows desktop with at least two monitors. Keep
the current foreground application unchanged while the focus checks run.
Different monitor scaling (for example 175% and 100%) exercises DPI transitions.

```powershell
dotnet run --project tests/Indicator.WindowsTests/AgentBeacon.Indicator.WindowsTests.csproj -c Release
```

The test opens its own temporary lamp/card windows and closes them on exit.
It does not connect to Receiver or replace the installed Indicator.
It checks physical HWND bounds, screen-edge clamping, fresh-card measurement,
cross-monitor moves without stay-timer replacement or focus theft, retraction,
Show during retract with multiline content, newest-wins collisions, grouped
card order, overflow recovery, and restoring saved names and panel position.

The grouping test exercises hit testing and drop handling on real WPF controls.
Append `-- --pointer` to the command to also run actual mouse input on the test
windows. Keep your hands off the mouse and keyboard for that run. This checks
regular drag, lost pointer capture, and Shift drag without stealing focus.
To check Esc and the preview manually, start dragging a lamp and press Esc
before releasing it. The lamp should remain in its original row and the drag
preview should disappear.

Use a Windows-local source directory, as for other native Windows builds.
