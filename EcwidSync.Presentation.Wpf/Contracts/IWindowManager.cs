// Contracts/IWindowManager.cs
using System;
using System.Windows;

public interface IWindowManager
{
    void ShowSingleton<TWindow>() where TWindow : Window;
}
