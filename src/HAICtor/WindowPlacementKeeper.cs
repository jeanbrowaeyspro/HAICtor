using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using HAICtor.Core.Settings;

namespace HAICtor;

/// <summary>
/// Position, taille et agrandissement d'une fenêtre gardés dans les réglages (<see cref="AppSettings.Window"/>) et
/// rendus au lancement suivant, sur le même écran.
/// </summary>
internal sealed class WindowPlacementKeeper(Window window, AppSettings settings)
{
    /// <summary>Taille et position en unités WPF, avant la création de la fenêtre Windows.</summary>
    public void Restore()
    {
        var placement = settings.Window;
        window.Width = placement.Width;
        window.Height = placement.Height;
        if (placement.Left is double left && placement.Top is double top)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = left;
            window.Top = top;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    /// <summary>
    /// Position en pixels et agrandissement appliqués une fois la fenêtre Windows créée, avant son affichage :
    /// agrandie avant, elle le serait sur l'écran principal.
    /// </summary>
    public void ApplyOnSourceInitialized()
    {
        var placement = settings.Window;
        if (placement.Normal is { } normal)
        {
            var rect = new NativeMethods.Rect { Left = normal.Left, Top = normal.Top, Right = normal.Right, Bottom = normal.Bottom };
            if (NativeMethods.IsOnAScreen(rect))
            {
                var native = new NativeMethods.WindowPlacement
                {
                    Length = Marshal.SizeOf<NativeMethods.WindowPlacement>(),
                    ShowCmd = placement.Maximized ? NativeMethods.ShowMaximized : NativeMethods.ShowNormal,
                    NormalPosition = rect,
                };
                NativeMethods.SetWindowPlacement(new WindowInteropHelper(window).Handle, ref native);
                return;
            }
        }
        if (placement.Maximized)
            window.WindowState = WindowState.Maximized;
    }

    /// <summary>Placement du moment gardé dans les réglages, position normale comprise si la fenêtre est agrandie.</summary>
    public void Save()
    {
        var bounds = window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
        var native = new NativeMethods.WindowPlacement { Length = Marshal.SizeOf<NativeMethods.WindowPlacement>() };
        var hasNative = NativeMethods.GetWindowPlacement(new WindowInteropHelper(window).Handle, ref native);
        var normal = native.NormalPosition;
        settings.Window = new WindowPlacement
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            Maximized = window.WindowState == WindowState.Maximized,
            Normal = hasNative ? new PixelRect(normal.Left, normal.Top, normal.Right, normal.Bottom) : null,
        };
    }
}
