using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PcLockTools.Core;
using PcLockTools.Services;
using PcLockTools.ViewModels;
using Xunit;

namespace PcLockTools.Tests
{
    public sealed class TrayIconTests
    {
        private static readonly byte[] White = [0xFF, 0xFF, 0xFF, 0xFF];
        private static readonly byte[] Black = [0, 0, 0, 0xFF];
        // BGRA, as in TrayIconRenderer.
        private static readonly byte[] Indigo = [0xE5, 0x46, 0x4F, 0xFF];
        private static readonly byte[] Slate = [0x8B, 0x74, 0x64, 0xFF];
        private static readonly byte[] Amber = [0x0B, 0x9E, 0xF5, 0xFF];

        [Fact]
        public void On_is_a_closed_padlock_on_the_apps_colour()
        {
            WpfTestHost.Run(() =>
            {
                byte[] pixels = Pixels(TrayIconRenderer.Render(LockState.On, 32));

                Assert.Equal(Indigo, Pixel(pixels, 32, 16, 1));
                Assert.Equal(0, Pixel(pixels, 32, 0, 0)[3]); // the corner is rounded away
                Assert.Equal(White, Pixel(pixels, 32, 10, 20)); // the body
                Assert.Equal(Indigo, Pixel(pixels, 32, 15, 20)); // the keyhole
                Assert.Equal(White, Pixel(pixels, 32, 11, 12)); // the shackle, left
                Assert.Equal(White, Pixel(pixels, 32, 20, 12)); // and right, down to the body
                Assert.Equal(Indigo, Pixel(pixels, 32, 16, 11)); // and what it goes around
            });
        }

        [Fact]
        public void Off_is_open_and_grey()
        {
            WpfTestHost.Run(() =>
            {
                byte[] pixels = Pixels(TrayIconRenderer.Render(LockState.Off, 32));

                Assert.Equal(Slate, Pixel(pixels, 32, 16, 0));
                Assert.Equal(White, Pixel(pixels, 32, 11, 12));
                Assert.Equal(Slate, Pixel(pixels, 32, 20, 12)); // the shackle ends above the body
            });
        }

        [Fact]
        public void A_problem_is_amber_with_a_black_padlock()
        {
            WpfTestHost.Run(() =>
            {
                byte[] pixels = Pixels(TrayIconRenderer.Render(LockState.Attention, 32));

                Assert.Equal(Amber, Pixel(pixels, 32, 16, 1));
                Assert.Equal(Black, Pixel(pixels, 32, 10, 20));
            });
        }

        [Fact]
        public void The_ico_holds_each_size_and_loads_as_an_icon()
        {
            WpfTestHost.Run(() =>
            {
                byte[] ico = TrayIconRenderer.RenderIco(LockState.On, [16, 24, 32, 24]);

                Assert.Equal(3, BitConverter.ToUInt16(ico, 4));
                Assert.Equal(new[] { 16, 24, 32 }, Enumerable.Range(0, 3).Select(i => (int)ico[6 + 16 * i]));

                using System.Drawing.Icon icon = TrayIconRenderer.CreateIcon(LockState.On, 24);
                Assert.Equal(24, icon.Width);
                using System.Drawing.Bitmap bitmap = icon.ToBitmap();
                System.Drawing.Color top = bitmap.GetPixel(12, 1);
                Assert.Equal((0x4F, 0x46, 0xE5), (top.R, top.G, top.B));
            });
        }

        [Fact]
        public void The_apps_own_icon_is_drawn_from_the_same_padlock()
        {
            string script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "New-AppIcon.ps1"));

            Assert.Contains($"$PadlockPath = '{TrayIconRenderer.ClosedPath}'", script, StringComparison.Ordinal);
            Assert.DoesNotContain(script, c => c > 127); // Windows PowerShell reads it in the ANSI codepage
        }

        [Fact]
        public void The_icon_and_its_menu_follow_the_settings()
        {
            WpfTestHost.Run(() =>
            {
                using var data = new TempDataScope();
                var settings = new SettingsStore();
                var service = new FakeServiceLink();
                using var viewModel = new MainViewModel(settings, new FakeGuard(), service, new FakeUpdater(), new FakeStartupRegistration(),
                    post: action => action(), exit: () => { });
                viewModel.Start();
                bool exited = false;
                using var tray = new TrayIcon(viewModel, () => { }, () => { }, () => exited = true);

                Assert.Equal(LockState.On, tray.ShownState);
                var items = tray.Icon.ContextMenu.Items.OfType<MenuItem>().ToList();
                Assert.Equal(
                    ["Open PC lock tools", "Off", "Lock after 15 minutes", "Lock after 30 minutes", "Lock after 1 hour", "Lock after 2 hours",
                        "Lock after 4 hours (custom)", "Exit"],
                    items.Select(i => (string)i.Header));
                Assert.Equal("Lock after 1 hour", items.Single(i => i.IsChecked).Header);

                Click(items[1]);
                Assert.False(settings.Current.Enabled);
                Assert.Equal(LockState.Off, tray.ShownState);
                Assert.Equal("PC lock tools · off", tray.Icon.ToolTipText);

                Click(items[3]);
                Assert.Equal(30, settings.Current.AwayMinutes);
                Assert.Equal(LockState.On, tray.ShownState);

                service.Set(null, missing: true);
                Assert.Equal(LockState.Attention, tray.ShownState);

                Click(items[^1]);
                Assert.True(exited);
            });
        }

        private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        private static byte[] Pixels(BitmapSource bitmap)
        {
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            return pixels;
        }

        private static byte[] Pixel(byte[] pixels, int width, int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();
    }
}
