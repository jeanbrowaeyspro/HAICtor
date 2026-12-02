using System.Windows;
using System.Windows.Threading;

namespace HAICtor.Panels;

/// <summary>
/// Minuterie qui ne tourne que tant que la vue est visible : elle démarre (avec un premier appel immédiat) quand la
/// vue s'affiche et s'arrête quand elle se cache ou se décharge. Sa durée de vie est celle de la vue.
/// </summary>
internal sealed class VisibleTimer
{
    private readonly FrameworkElement _owner;
    private readonly DispatcherTimer _timer;
    private readonly Action _tick;

    public VisibleTimer(FrameworkElement owner, TimeSpan interval, Action tick)
    {
        _owner = owner;
        _tick = tick;
        _timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = interval };
        _timer.Tick += (_, _) => _tick();
        owner.Loaded += (_, _) => Update();
        owner.IsVisibleChanged += (_, _) => Update();
        owner.Unloaded += (_, _) => _timer.Stop();
    }

    private void Update()
    {
        if (!_owner.IsVisible)
        {
            _timer.Stop();
        }
        else if (!_timer.IsEnabled)
        {
            _tick();
            _timer.Start();
        }
    }
}
