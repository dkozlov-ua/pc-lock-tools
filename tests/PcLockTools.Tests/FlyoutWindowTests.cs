using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PcLockTools.Core;
using PcLockTools.TestSupport;
using PcLockTools.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace PcLockTools.Tests
{
    /// <summary>
    /// The real flyout and the settings flyout, built from their XAML under the app's Fluent
    /// resources and bound to a view model over fakes. They render every section (a binding or
    /// resource error shows as a missing control or a blank window) and are saved as
    /// %TEMP%\PcLockToolsFlyout.png and %TEMP%\PcLockToolsSettings.png for review.
    /// </summary>
    /// <remarks>Needs an interactive desktop session, like the other WPF tests.</remarks>
    public sealed class FlyoutWindowTests(ITestOutputHelper output)
    {
        [Fact]
        public void Flyout_renders_every_section_with_its_controls()
        {
            // The window takes the foreground; the UI tests' app must not be on screen then.
            using var desktop = DesktopLock.Take();
            WpfTestHost.Run(() =>
            {
                using var data = new TempDataScope();
                var settings = new SettingsStore();
                var guard = new FakeGuard();
                var time = TimeProvider.System;
                using var vm = new MainViewModel(settings, guard, new FakeServiceLink(), new FakeUpdater(), new FakeStartupRegistration(),
                    post: action => action(), exit: () => { }, time: time);
                vm.Start();
                DateTime now = time.GetUtcNow().UtcDateTime;
                guard.Set(null,
                    new GuardEvent(now.AddMinutes(-4), GuardEventKind.StayedUnlocked, TimeSpan.FromMinutes(22), true),
                    new GuardEvent(now.AddHours(-3), GuardEventKind.Locked, TimeSpan.FromMinutes(95), true),
                    new GuardEvent(now.AddDays(-1), GuardEventKind.Locked, TimeSpan.FromMinutes(60), false));

                WpfTestHost.EnsureApp();

                var window = new MainWindow(vm) { Left = -20000, Top = -20000 };
                window.Show();
                var settingsWindow = new SettingsWindow(vm) { Left = -20000, Top = -20000 };
                settingsWindow.Show();
                WpfTestHost.Pump(TimeSpan.FromMilliseconds(300));
                try
                {
                    AssertHas(window, "Away_Off", "Away_15", "Away_30", "Away_60", "Away_120", "Away_Custom", "Status", "Event",
                        "OpenSettings", "Close", "Version");
                    AssertHas(settingsWindow, "CustomMinutes", "LockWhileAwake", "AwakeInfo", "WakeStatus", "WakeInfo",
                        "StartWithWindows", "Update", "OpenDataFolder", "Exit", "CloseSettings");
                    // The settings live in their own flyout, not the main one.
                    foreach (string id in new[] { "CustomMinutes", "StartWithWindows", "Update", "OpenDataFolder", "Exit" })
                        Assert.DoesNotContain(id, Ids(window));
                    Assert.False(Find<FrameworkElement>(window, "Problem").IsVisible);
                    Assert.False(Find<FrameworkElement>(window, "NoEvents").IsVisible);

                    // Explanations wait behind their (i) until asked for.
                    var help = Find<FrameworkElement>(settingsWindow, "WakeHelp");
                    Assert.False(help.IsVisible);
                    Find<System.Windows.Controls.Primitives.ToggleButton>(settingsWindow, "WakeInfo").IsChecked = true;
                    Find<System.Windows.Controls.Primitives.ToggleButton>(settingsWindow, "AwakeInfo").IsChecked = true;
                    settingsWindow.UpdateLayout();
                    Assert.True(help.IsVisible);

                    SaveAndCheck(window, "PcLockToolsFlyout.png");
                    SaveAndCheck(settingsWindow, "PcLockToolsSettings.png");
                }
                finally
                {
                    window.CloseForExit();
                    settingsWindow.CloseForExit();
                }
            });
        }

        [Fact]
        public void The_flyouts_stay_on_the_screen_when_they_grow()
        {
            using var desktop = DesktopLock.Take();
            WpfTestHost.Run(() =>
            {
                using var data = new TempDataScope();
                var guard = new FakeGuard();
                using var vm = new MainViewModel(new SettingsStore(), guard, new FakeServiceLink(), new FakeUpdater(), new FakeStartupRegistration(),
                    post: action => action(), exit: () => { });
                vm.Start();
                WpfTestHost.EnsureApp();

                var window = new MainWindow(vm);
                try
                {
                    window.ShowFlyout();
                    window.ToggleSettings();
                    WpfTestHost.Pump(TimeSpan.FromMilliseconds(300));
                    double before = window.ActualHeight, settingsBefore = window.Settings.ActualHeight;
                    AssertOnScreen(window);
                    AssertOnScreen(window.Settings);

                    foreach (string id in new[] { "WakeInfo", "AwakeInfo" })
                        Find<System.Windows.Controls.Primitives.ToggleButton>(window.Settings, id).IsChecked = true;
                    guard.Set("A problem that takes a line of its own.",
                        [.. Enumerable.Range(1, 5).Select(i => new GuardEvent(DateTime.UtcNow, GuardEventKind.Locked, TimeSpan.FromMinutes(60 + i), true))]);
                    WpfTestHost.Pump(TimeSpan.FromMilliseconds(300));

                    Assert.True(window.ActualHeight > before + 50, "the flyout did not grow");
                    Assert.True(window.Settings.ActualHeight > settingsBefore + 50, "the settings did not grow");
                    AssertOnScreen(window);
                    AssertOnScreen(window.Settings);
                }
                finally
                {
                    window.CloseForExit();
                }
            });
        }

        [Fact]
        public void The_tests_never_start_the_real_app()
        {
            using var desktop = DesktopLock.Take();
            WpfTestHost.Run(() =>
            {
                WpfTestHost.EnsureApp();
                WpfTestHost.Pump(TimeSpan.FromMilliseconds(300));

                // Every test closes its own windows: one that is left was opened by App.OnStartup.
                Assert.Empty(Application.Current.Windows.OfType<MainWindow>());
            });
        }

        private static void AssertOnScreen(Window window)
        {
            Assert.True(window.IsVisible, $"{window.Title} is hidden.");
            Assert.True(Services.FlyoutPlacement.TryGetAreas(window, out Rect workArea, out _));
            var at = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            workArea.Inflate(1, 1); // whole pixels
            Assert.True(workArea.Contains(at), $"{window.Title} at {at} is outside {workArea}.");
        }

        private static HashSet<string> Ids(Window window) =>
            Descendants(window).Select(AutomationProperties.GetAutomationId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet();

        private static void AssertHas(Window window, params string[] ids)
        {
            HashSet<string> present = Ids(window);
            foreach (string id in ids) Assert.Contains(id, present);
        }

        private static T Find<T>(Window window, string id) where T : DependencyObject =>
            Descendants(window).OfType<T>().First(e => AutomationProperties.GetAutomationId(e) == id);

        private void SaveAndCheck(Window window, string name)
        {
            if (!window.IsVisible) window.Show();
            window.UpdateLayout();
            var bitmap = Render(window);
            string path = Path.Combine(Path.GetTempPath(), name);
            using (var file = File.Create(path))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(file);
            }
            output.WriteLine($"{window.Title} rendered to {path}");

            // Text and controls were drawn: plenty of pixels differ from the background.
            Assert.True(DistinctFromCorner(bitmap) > 0.03, $"{name} rendered (almost) blank.");
        }

        private static RenderTargetBitmap Render(Window window)
        {
            var root = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap(
                (int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                var bounds = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
                // The whole root: by default the brush crops to what is drawn and stretches that, without the margins.
                context.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds }, null, bounds);
            }
            bitmap.Render(visual);
            return bitmap;
        }

        private static double DistinctFromCorner(BitmapSource bitmap)
        {
            int stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            uint corner = BitConverter.ToUInt32(pixels, 0);
            int differing = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (BitConverter.ToUInt32(pixels, i) != corner) differing++;
            }
            return differing / (double)(pixels.Length / 4);
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (DependencyObject grandchild in Descendants(child))
                    yield return grandchild;
            }
        }
    }
}
