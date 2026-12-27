using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace PcLockTools.ViewModels
{
    /// <summary>One of the big buttons: Off, a time, or the custom time.</summary>
    public sealed class ChoiceViewModel(string key, string label, Action<string> choose) : ObservableObject
    {
        /// <summary>"Off", the minutes, or "Custom".</summary>
        public string Key { get; } = key;

        public string Label { get; } = label;

        private string _hint = string.Empty;
        public string Hint
        {
            get => _hint;
            set => SetProperty(ref _hint, value);
        }

        private bool _isChosen;
        /// <summary>Set by the button; the saved settings then come back through <see cref="ShowChosen"/>.</summary>
        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                // A radio button also unchecks the others itself: only the one being checked says something.
                if (SetProperty(ref _isChosen, value) && value) choose(Key);
            }
        }

        public void ShowChosen(bool chosen) => SetProperty(ref _isChosen, chosen, nameof(IsChosen));
    }

    /// <summary>A line of the Recent list.</summary>
    public sealed record EventLine(string Time, string Text, bool IsProblem);
}
