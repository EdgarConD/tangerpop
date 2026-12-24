using System.Windows;
using System.Windows.Controls;

namespace ChineseView.Presentation;

/// <summary>What the tour explains inside of the pages.</summary>
public enum TourSpot
{
    Power,
    Ways,
    Search,
    Saved,
    Sample
}

/// <summary>A section of the main window. It is created when the user goes to it.</summary>
public abstract class AppPage : UserControl
{
    /// <summary>The window has the keyboard, at first and when the user returns from another application.</summary>
    public virtual void OnWindowActivated()
    {
    }

    /// <summary>The user went to another section or closed the window. The page is not used again.</summary>
    public virtual void OnLeft()
    {
    }

    /// <summary>A contrast theme of Windows was turned on or off.</summary>
    /// <returns>False if the page has to be created again.</returns>
    public virtual bool RefreshTheme() => false;

    /// <summary>Where the page has it, if it does.</summary>
    public virtual FrameworkElement? FindSpot(TourSpot spot) => null;
}
