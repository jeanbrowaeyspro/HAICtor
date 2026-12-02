using HAICtor.Core.Activity;
using HAICtor.Core.Localization;
using HAICtor.Core.Model;
using HAICtor.Core.Settings;

namespace HAICtor.Tests;

/// <summary>Heure de dernière activité : texte affiché et échange retenu par la session.</summary>
public sealed class ActivityTimeTextTests
{
    private static readonly DateTimeOffset Now = new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Local);

    [Fact]
    public void FormatsRelativeThenClockThenDate()
    {
        Localizer.Instance.SetLanguage(LanguageChoice.French);
        try
        {
            Assert.Equal("il y a 42 s", ActivityTimeText.Format(Now.AddSeconds(-42), Now));
            Assert.Equal("il y a 9 min", ActivityTimeText.Format(Now.AddMinutes(-9.5), Now));
            Assert.Equal("à 14:32", ActivityTimeText.Format(Now.AddMinutes(-28), Now));
            Assert.Equal("hier à 23:10", ActivityTimeText.Format(Now.AddHours(-15).AddMinutes(-50), Now));
            Assert.Equal("le 18 novembre 2026 à 09:05", ActivityTimeText.Format(new DateTime(2026, 11, 18, 9, 5, 0, DateTimeKind.Local), Now));
        }
        finally
        {
            Localizer.Instance.SetLanguage(LanguageChoice.English);
        }
        Assert.Equal("yesterday at 23:10", ActivityTimeText.Format(Now.AddHours(-15).AddMinutes(-50), Now));
        Assert.Equal("on 18 November 2026 at 09:05", ActivityTimeText.Format(new DateTime(2026, 11, 18, 9, 5, 0, DateTimeKind.Local), Now));
    }

    [Fact]
    public void ExchangeIgnoresIdleStatesAndKeepsTheLatest()
    {
        var started = new SessionActivity(Hooks: new HookSnapshot(SessionState.Idle, Now, PermissionPending: false));
        Assert.Null(started.LastExchangeAt);

        var answered = started with
        {
            PromptSentAt = Now.AddMinutes(-3),
            Hooks = new HookSnapshot(SessionState.Finished, Now.AddMinutes(-1), PermissionPending: false),
        };
        Assert.Equal(Now.AddMinutes(-1), answered.LastExchangeAt);

        var session = new Session();
        Assert.True(session.NoteExchange(answered.LastExchangeAt));
        Assert.False(session.NoteExchange(Now.AddMinutes(-2)));
        Assert.Equal(Now.AddMinutes(-1), session.LastExchangeAt);
    }
}
