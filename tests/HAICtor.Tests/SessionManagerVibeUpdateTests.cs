using HAICtor.Chat;
using HAICtor.Core.Model;
using HAICtor.Core.Prerequisites;
using HAICtor.Sessions;

namespace HAICtor.Tests;

/// <summary>Mistral Vibe libéré avant sa mise à jour : sessions au repos arrêtées, lancements bloqués, refus sans rien couper.</summary>
public sealed partial class SessionManagerTests
{
    private static UpdateClearance FreeVibe(Fixture fixture)
    {
        var freeing = fixture.Manager.FreeAgentAsync(SessionProvider.Mistral);
        PumpUntil(() => freeing.IsCompleted);
        return freeing.Result;
    }

    [Fact]
    public void VibeUpdate_StopsIdleSessionsAndBlocksLaunches()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeVibe();
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), vibeAcp: () => agent.Executable, vibeProcessIds: () => []);
            var hidden = StartMistral(fixture, "a");
            hidden.Chat.SetDraft("à finir");
            var shown = StartMistral(fixture, "b");
            var processIds = hidden.ProcessIds.Concat(shown.ProcessIds).ToList();

            using (var clearance = FreeVibe(fixture))
            {
                Assert.Null(clearance.Refusal);
                Assert.Empty(fixture.Manager.Vibe);
                AssertAllExited(processIds);
                fixture.Manager.Start(shown.Session);
                Assert.Null(fixture.Manager.FindRunning(shown.Session));
            }

            fixture.Manager.Start(hidden.Session);
            var resumed = Assert.IsType<VibeSession>(fixture.Manager.FindRunning(hidden.Session));
            Assert.Equal("à finir", resumed.Chat.DraftMessage);
        });
    }

    [Fact]
    public void VibeUpdate_RefusedWhileWorkingOrRunningOutside_StopsNothing()
    {
        UiThread.Run(() =>
        {
            using var agent = new FakeVibe();
            IReadOnlyList<int> outside = [];
            using var fixture = new Fixture(_ => Command("ping -n 60 127.0.0.1"), vibeAcp: () => agent.Executable, vibeProcessIds: () => outside);
            var idle = StartMistral(fixture, "a");
            outside = [-1];
            Assert.Contains("outside HAICtor", FreeVibe(fixture).Refusal);

            outside = [];
            var asking = StartMistral(fixture, "b");
            _ = asking.SendTextAsync("autorise", submit: true);
            PumpUntil(() => asking.Session.State == SessionState.WaitingForInput);
            Assert.Contains("\"b\"", FreeVibe(fixture).Refusal);

            Assert.NotNull(fixture.Manager.FindRunning(idle.Session));
            Assert.NotNull(fixture.Manager.FindRunning(asking.Session));
            Assert.False(fixture.Manager.VibeGate.IsClosed);
        });
    }
}
