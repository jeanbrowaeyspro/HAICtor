using HAICtor.Core.Activity;
using HAICtor.Core.Extensions;
using HAICtor.Core.Model;
using HAICtor.Core.Sessions;

namespace HAICtor.Tests;

public class PluginReloadTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 17, 10, 0, 0, TimeSpan.Zero);

    private static SessionActivity Activity(SessionState state, TerminalScreen? screen = null) =>
        new(new HookSnapshot(state, Now.AddMinutes(-1), false)) { StartedAt = Now.AddMinutes(-5), Screen = screen };

    [Fact]
    public void Nothing_to_send_without_a_request()
        => Assert.Null(new PluginReload().Next(Activity(SessionState.Idle), inputReady: true, Now));

    [Fact]
    public void Plugins_then_skills_once_idle_with_a_gap()
    {
        var reload = new PluginReload();
        reload.Request();
        reload.Request();
        Assert.Equal([PluginReload.PluginsCommand, PluginReload.SkillsCommand], reload.Commands);
        Assert.Equal(PluginReload.PluginsCommand, reload.Next(Activity(SessionState.Finished), true, Now));
        reload.Sent(PluginReload.PluginsCommand, Now);
        Assert.Null(reload.Next(Activity(SessionState.Idle), true, Now.AddSeconds(1)));
        Assert.Equal(PluginReload.SkillsCommand, reload.Next(Activity(SessionState.Idle), true, Now + PluginReload.CommandGap));
        reload.Sent(PluginReload.SkillsCommand, Now.AddSeconds(3));
        Assert.Empty(reload.Commands);
    }

    [Fact]
    public void Waits_while_Claude_works_asks_or_does_not_read_the_keyboard()
    {
        var reload = new PluginReload();
        reload.Request();
        Assert.Null(reload.Next(Activity(SessionState.Running), true, Now));
        Assert.Null(reload.Next(Activity(SessionState.Idle, new TerminalScreen(Menu: true)), true, Now));
        Assert.Null(reload.Next(Activity(SessionState.Idle), inputReady: false, Now));
        Assert.Null(reload.Next(new SessionActivity(), true, Now));
        Assert.Null(reload.Next(Activity(SessionState.Idle) with { Starting = true }, true, Now));
    }

    [Fact]
    public void Held_reload_is_sent_again_after_the_next_response()
    {
        var reload = new PluginReload();
        reload.Request();
        reload.Sent(PluginReload.PluginsCommand, Now);
        Assert.False(reload.CheckAnswer("⎿  Reloaded: 3 plugins"));
        Assert.True(reload.CheckAnswer("⎿  " + PluginReload.HeldMessage));
        Assert.Equal(PluginReload.PluginsCommand, reload.Commands[0]);
        var later = Now.AddMinutes(1);
        Assert.Null(reload.Next(Activity(SessionState.Finished), true, later));
        reload.OnResponseFinished();
        Assert.Equal(PluginReload.PluginsCommand, reload.Next(Activity(SessionState.Finished), true, later));
    }

    [Fact]
    public void Held_reload_is_retried_a_limited_number_of_times()
    {
        var reload = new PluginReload();
        reload.Request();
        for (var attempt = 0; attempt < PluginReload.MaxHeld; attempt++)
            Assert.True(reload.CheckAnswer(PluginReload.HeldMessage));
        Assert.False(reload.CheckAnswer(PluginReload.HeldMessage));
    }

    [Fact]
    public async Task Watcher_reports_a_changed_plugin_list_only()
    {
        using var config = new TempDirectory();
        var plugins = Directory.CreateDirectory(Path.Combine(config.Path, "plugins")).FullName;
        var file = Path.Combine(plugins, PluginInstallWatcher.FileName);
        File.WriteAllText(file, "{\"plugins\":{}}");
        using var watcher = new PluginInstallWatcher { SettleDelay = TimeSpan.FromMilliseconds(100) };
        var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        watcher.Changed += directory =>
        {
            Interlocked.Increment(ref count);
            changed.TrySetResult(directory);
        };
        watcher.Watch(config.Path);
        watcher.Watch(config.Path);

        // Même contenu réécrit : rien.
        File.WriteAllText(file, "{\"plugins\":{}}");
        await Task.Delay(500);
        Assert.Equal(0, count);

        File.WriteAllText(file, "{\"plugins\":{\"codesys@jbr\":[]}}");
        Assert.Equal(config.Path, await changed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(300);
        Assert.Equal(1, count);
    }
}
