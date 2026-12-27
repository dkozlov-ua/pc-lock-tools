using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using PcLockTools.Services;
using PcLockTools.ViewModels;

namespace PcLockTools
{
    /// <summary>
    /// The settings, and the app's own (Start with Windows, updates, the data folder, Exit) in the
    /// footer: a second flyout, owned by the main one (<see cref="MainWindow"/>) and opened beside
    /// it by its gear. Esc or its close button hides only it; the main flyout hides both.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly MainViewModel _viewModel;
        private bool _placed;
        private bool _closing;

        public SettingsWindow(MainViewModel viewModel)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            InitializeComponent();
            DataContext = viewModel;

            SourceInitialized += (_, _) => NativeMethods.TryRoundCorners(new WindowInteropHelper(this).Handle);

            // An explanation behind an (i) makes it taller while it is open: downwards, by itself,
            // and off the screen.
            SizeChanged += (_, _) =>
            {
                if (_placed) MoveBesideOwner();
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Dismiss();
            };
        }

        /// <summary>Opens beside <paramref name="main"/>, as G-Helper opens its extra settings.</summary>
        public void ShowBeside(Window main)
        {
            ArgumentNullException.ThrowIfNull(main);
            // Owned by the main flyout: always above it. Set only now: WPF takes as owner only a window that has been shown.
            if (Owner == null) Owner = main;
            if (!IsVisible)
            {
                Left = -32000;
                Top = -32000;
                Show();
                if (FlyoutPlacement.TryGetAreas(this, out Rect workArea, out _))
                {
                    MaxHeight = FlyoutPlacement.MaxHeight(workArea);
                    UpdateLayout();
                    MoveBesideOwner();
                    _placed = true;
                }
            }
            Activate();
        }

        private void MoveBesideOwner()
        {
            if (Owner is not { } main || !FlyoutPlacement.TryGetAreas(this, out Rect workArea, out _)) return;
            Point position = FlyoutPlacement.Beside(workArea, new Rect(main.Left, main.Top, main.ActualWidth, main.ActualHeight),
                new Size(ActualWidth, ActualHeight));
            Left = position.X;
            Top = position.Y;
        }

        public void HideFlyout()
        {
            if (!IsVisible) return;
            _placed = false;
            Hide();
            _viewModel.OnHidden();
        }

        /// <summary>Esc or the close button: back to the main flyout.</summary>
        private void Dismiss()
        {
            HideFlyout();
            Owner?.Activate();
        }

        /// <summary>Lets the window close: only when the app exits.</summary>
        public void CloseForExit()
        {
            _closing = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Alt+F4 hides the settings flyout like any other way of dismissing it.
            if (!_closing)
            {
                e.Cancel = true;
                HideFlyout();
            }
            base.OnClosing(e);
        }

        private void Hide_Click(object sender, RoutedEventArgs e) => Dismiss();
    }
}
