using System;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PcLockTools.Core;
using PcLockTools.Service;
using Xunit;

namespace PcLockTools.Tests
{
    /// <summary>The app's and the service's ends of the pipe, joined for real, over simulated power plans.</summary>
    public sealed class ServicePipeTests : IDisposable
    {
        private readonly TempDataScope _data = new();
        private readonly string _pipe = "PcLockTools-test-" + Guid.NewGuid().ToString("N");
        private readonly SettingsStore _settings = new();
        private readonly FakeWakeSetting _windows = new();
        private readonly GuardRegistry _registry;
        private readonly uint _session;
        private ServiceServer _server;

        public ServicePipeTests()
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            _session = (uint)self.SessionId;
            _registry = new GuardRegistry(new WakeHandover(_windows, new FakeOriginalValues()), () => _session);
            _registry.Start();
            _server = new ServiceServer(_registry, _pipe);
            _server.Start();
        }

        public void Dispose()
        {
            _server.Dispose();
            _registry.Dispose();
            _data.Dispose();
        }

        private bool WindowsAsks => _windows.Values[FakeWakeSetting.Balanced] == WakeValue.Asks;

        private static void Until(Func<bool> condition, string what)
        {
            if (!SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10))) throw new TimeoutException("Timed out waiting for " + what);
        }

        [Fact]
        public void The_app_on_keeps_windows_from_asking_until_it_leaves()
        {
            var link = new ServiceLink(_pipe, _settings);
            link.Start();
            Until(() => link.State == new HandoverState(false, null), "the service's answer");
            Assert.False(WindowsAsks);

            link.Dispose();
            Until(() => WindowsAsks, "Windows to ask again");
        }

        [Fact]
        public void Off_and_on_again_are_passed_on()
        {
            using var link = new ServiceLink(_pipe, _settings);
            link.Start();
            Until(() => link.State is { WindowsAsks: false }, "the service's answer");

            _settings.TryUpdate(s => s with { Enabled = false });
            Until(() => link.State is { WindowsAsks: true }, "off");
            Assert.True(WindowsAsks);

            _settings.TryUpdate(s => s with { Enabled = true });
            Until(() => link.State is { WindowsAsks: false }, "on");
        }

        [Fact]
        public void The_app_finds_the_service_again_after_a_restart()
        {
            using var link = new ServiceLink(_pipe, _settings);
            link.Start();
            Until(() => link.State != null, "the service's answer");

            _server.Dispose();
            Until(() => link.State == null, "the app to notice");
            Until(() => link.IsMissing, "the app to say so");

            _server = new ServiceServer(_registry, _pipe);
            _server.Start();
            Until(() => link.State is { WindowsAsks: false } && !link.IsMissing, "the app to be back");
        }

        [Theory]
        [InlineData("not json\n")]
        [InlineData("null\n")]
        public async Task A_client_that_talks_nonsense_is_cut_off(string line) => await IsCutOff(Encoding.UTF8.GetBytes(line));

        [Fact]
        public async Task A_client_that_never_ends_its_line_is_cut_off() =>
            await IsCutOff(Encoding.UTF8.GetBytes(new string('x', ServicePipe.MaxLineBytes)));

        private async Task IsCutOff(byte[] bytes)
        {
            using var pipe = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000);
            await pipe.WriteAsync(bytes);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.Equal(0, await pipe.ReadAsync(new byte[16], timeout.Token));
            Assert.True(WindowsAsks);
        }

        [Fact]
        public void The_runtime_gives_the_simulated_plans_back_when_it_stops()
        {
            string plans = System.IO.Path.Combine(_data.Dir, "plans.json");
            var setting = new SimulatedWakeSetting(plans);
            using (ServiceRuntime runtime = ServiceRuntime.ForSimulator(plans, pipe: false))
            {
                runtime.Start();
                runtime.Registry.Set("app", _session, true);
                Assert.Equal(WakeValue.DoesNotAsk, setting.Read(setting.ActivePlan()));
            }

            Assert.Equal(WakeValue.Asks, setting.Read(setting.ActivePlan()));
        }
    }
}
