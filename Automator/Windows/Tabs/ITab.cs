namespace Automator.Windows.Tabs;

/// <summary>One tab of the main window. Add a class and register it in <see cref="MainWindow"/>.</summary>
public interface ITab
{
    string Title { get; }

    /// <summary>Draws into a region that already fills the tab and scrolls when needed.</summary>
    void Draw();
}
