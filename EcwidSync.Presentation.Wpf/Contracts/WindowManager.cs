// Services/WindowManager.cs
using System;
using System.Collections.Generic;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;

public sealed class WindowManager : IWindowManager
{
    private readonly IServiceProvider _sp;
    private readonly Dictionary<Type, Window> _open = new();

    public WindowManager(IServiceProvider sp) => _sp = sp;

    public void ShowSingleton<TWindow>() where TWindow : Window
    {
        var t = typeof(TWindow);

        if (_open.TryGetValue(t, out var w) && w.IsLoaded)
        {
            if (w.WindowState == WindowState.Minimized)
                w.WindowState = WindowState.Normal;

            // traz para a frente
            w.Activate();
            w.Focus();
            return;
        }

        var win = _sp.GetRequiredService<TWindow>();
        win.Owner = Application.Current.MainWindow; // 1 ícone na taskbar
        win.Closed += (_, __) => _open.Remove(t);
        _open[t] = win;
        win.Show();
    }
}
