using System;
using System.Collections.Generic;
using System.Linq;

namespace PcLockTools.Core
{
    /// <summary>Where the values the plans had before PC lock tools changed them are kept while it is in charge.</summary>
    public interface IOriginalValues
    {
        /// <summary>Null: nothing is taken over.</summary>
        IReadOnlyDictionary<Guid, WakeValue>? Load();

        void Save(IReadOnlyDictionary<Guid, WakeValue> values);

        void Clear();
    }

    /// <summary>
    /// Takes "ask for the password at every wake" over from Windows, and gives it back.
    ///
    /// Windows' lock and PC lock tools' cannot both be on: Windows asks at every wake or never, so
    /// for a short sleep not to ask, its own must be off. While it is off, only a running
    /// PC lock tools locks the PC, so it is off exactly while one is there to
    /// (<see cref="GuardRegistry"/>), and back the moment it is not.
    ///
    /// The plans' own values are saved before the first is changed, and forgotten only once all are
    /// back: whatever goes wrong halfway (a power cut, a crash), the next start of the service finds
    /// them and gives them back.
    /// </summary>
    public sealed class WakeHandover
    {
        private readonly object _sync = new();
        private readonly IWakeSetting _setting;
        private readonly IOriginalValues _originals;

        public WakeHandover(IWakeSetting setting, IOriginalValues originals)
        {
            _setting = setting ?? throw new ArgumentNullException(nameof(setting));
            _originals = originals ?? throw new ArgumentNullException(nameof(originals));
        }

        /// <summary>Windows asks for the password at every wake, on the active plan now.</summary>
        public bool WindowsAsks()
        {
            lock (_sync) return Asks();
        }

        /// <summary>Stops Windows asking. Returns why it still does; null once it does not.</summary>
        public string? TakeOver()
        {
            lock (_sync)
            {
                if (_setting.IsSetByPolicy && Asks())
                    return "A group policy makes Windows ask for the password at every wake. PC lock tools cannot change that.";

                if (_originals.Load() == null)
                {
                    var originals = Values();
                    if (originals.Count == 0) return "Windows' power plans could not be read.";
                    _originals.Save(originals);

                    int changed = 0;
                    foreach (var (plan, value) in originals)
                    {
                        if (value != WakeValue.DoesNotAsk && _setting.Write(plan, WakeValue.DoesNotAsk)) changed++;
                    }
                    _setting.Apply();
                    Log.Info($"WakeHandover: taken over; changed {changed} of {originals.Count} power plan(s).");
                }

                // Read back rather than trusted. A plan someone has changed since, or a new one, is
                // reported and not fought over: the user may have turned Windows' lock on on purpose.
                return Asks()
                    ? "Windows is set to ask for the password at every wake. Turn PC lock tools off and on again to take over."
                    : null;
            }
        }

        /// <summary>
        /// Gives every plan its own value back. False when one did not take it: the values are kept,
        /// to try again.
        /// </summary>
        public bool GiveBack()
        {
            lock (_sync)
            {
                IReadOnlyDictionary<Guid, WakeValue>? originals = _originals.Load();
                if (originals == null) return true;

                // A plan made meanwhile was copied from one that does not ask. It gets the strictest
                // of what the others had.
                WakeValue forNew = originals.Count == 0
                    ? WakeValue.Asks
                    : new WakeValue(originals.Values.Max(v => v.Ac), originals.Values.Max(v => v.Dc));

                bool allBack = true;
                var wanted = new Dictionary<Guid, WakeValue>();
                foreach (var (plan, now) in Values())
                {
                    WakeValue original = originals.TryGetValue(plan, out WakeValue? own) ? own : forNew;
                    // Only what is still off is ours. Anything else was set by someone since.
                    var target = new WakeValue(now.Ac == 0 ? original.Ac : now.Ac, now.Dc == 0 ? original.Dc : now.Dc);
                    if (target != now)
                    {
                        wanted[plan] = target;
                        _setting.Write(plan, target);
                    }
                }
                if (wanted.Count > 0) _setting.Apply();
                foreach (var (plan, target) in wanted)
                {
                    if (_setting.Read(plan) == target) continue;
                    allBack = false;
                    Log.Error($"WakeHandover: power plan {plan} did not take its own value back.");
                }

                if (allBack)
                {
                    _originals.Clear();
                    Log.Info($"WakeHandover: given back; changed {wanted.Count} power plan(s).");
                }
                return allBack;
            }
        }

        /// <summary>Makes Windows ask at every wake on every plan, its default, and forgets what they had. The setup uses it when it removes Sleep lock guard.</summary>
        public bool AskAlways()
        {
            lock (_sync)
            {
                foreach (var (plan, value) in Values())
                {
                    if (value != WakeValue.Asks) _setting.Write(plan, WakeValue.Asks);
                }
                _setting.Apply();
                _originals.Clear();
                return Values().Values.All(v => v == WakeValue.Asks);
            }
        }

        private bool Asks() => _setting.Read(_setting.ActivePlan()) != WakeValue.DoesNotAsk;

        private Dictionary<Guid, WakeValue> Values()
        {
            var values = new Dictionary<Guid, WakeValue>();
            foreach (Guid plan in _setting.Plans())
            {
                if (_setting.Read(plan) is { } value) values[plan] = value;
            }
            return values;
        }
    }
}
