using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.Input;
using Hardcodet.Wpf.TaskbarNotification;
using PcLockTools.ViewModels;

namespace PcLockTools.Services
{
    /// <summary>
    /// The notification-area icon: a closed padlock while PC lock tools locks the PC, an open grey one
    /// while it is off, an amber one when something keeps it from working. A left click opens or
    /// closes the window; the right-click menu has the window's choices and Exit.
    /// </summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly TaskbarIcon _icon;
        private readonly MainViewModel _viewModel;
        private readonly List<(MenuItem Item, ChoiceViewModel Choice)> _choices = [];
        private LockState? _shown;
        private System.Drawing.Icon? _drawn;

        public TrayIcon(MainViewModel viewModel, Action toggleWindow, Action showWindow, Action exit)
        {
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            var menu = new ContextMenu();
            var open = new MenuItem { Header = "Open PC lock tools", FontWeight = FontWeights.SemiBold };
            open.Click += (_, _) => showWindow();
            menu.Items.Add(open);
            menu.Items.Add(new Separator());
            foreach (ChoiceViewModel choice in viewModel.Choices)
            {
                // Not IsCheckable: a click would flip the mark itself.
                var item = new MenuItem();
                item.Click += (_, _) => viewModel.Choose(choice.Key);
                _choices.Add((item, choice));
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var leave = new MenuItem { Header = "Exit" };
            leave.Click += (_, _) => exit();
            menu.Items.Add(leave);
            menu.Opened += (_, _) => ShowChoices();

            _icon = new TaskbarIcon
            {
                ToolTipText = "PC lock tools",
                ContextMenu = menu,
                MenuActivation = PopupActivationMode.RightClick,
                // A single click acts at once instead of waiting out the double-click time.
                NoLeftClickDelay = true,
                LeftClickCommand = new RelayCommand(toggleWindow),
            };
            // No hover tooltip. Hardcodet does not let the shell draw one: it opens a WPF ToolTip
            // at the mouse each time Explorer sends NIN_POPUPOPEN, and Explorer sends those
            // spuriously after a wake or an unlock (Display tools found that). ToolTipText still goes to the
            // shell, as the icon's name for Narrator and the taskbar settings.
            _icon.PreviewTrayToolTipOpen += (_, e) => e.Handled = true;
            viewModel.PropertyChanged += OnPropertyChanged;
            ShowChoices();
            ShowState();
        }

        internal TaskbarIcon Icon => _icon;

        internal LockState? ShownState => _shown;

        private void OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.State)) ShowState();
        }

        private void ShowChoices()
        {
            foreach (var (item, choice) in _choices)
            {
                item.Header = choice.Key switch
                {
                    MainViewModel.OffKey => "Off",
                    MainViewModel.CustomKey => $"Lock after {choice.Hint} (custom)",
                    _ => $"Lock after {choice.Label}",
                };
                item.IsChecked = choice.IsChosen;
            }
        }

        private void ShowState()
        {
            LockState state = _viewModel.State;
            // Only on a change: a new icon makes the shell redraw it.
            if (state == _shown) return;
            _icon.ToolTipText = state switch
            {
                LockState.On => "PC lock tools · on",
                LockState.Off => "PC lock tools · off",
                _ => "PC lock tools · needs attention",
            };
            System.Drawing.Icon drawn = TrayIconRenderer.CreateIcon(state, NativeMethods.SmallIconSize);
            _icon.Icon = drawn;
            _drawn?.Dispose();
            _drawn = drawn;
            _shown = state;
        }

        public void Dispose()
        {
            _viewModel.PropertyChanged -= OnPropertyChanged;
            _icon.Dispose();
            _drawn?.Dispose();
        }
    }
}
