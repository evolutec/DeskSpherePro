using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using DeskSphere.App.Taskbar;
using DeskSphere.Core.Taskbar;
using Xunit;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace DeskSphere.Windows.Tests;

public sealed class CustomTaskbarWindowTests
{
    [Fact]
    public void SetAppearance_PreservesTrayUntilButtonsCanBeRefreshed()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new CustomTaskbarWindow();
                try
                {
                    window.SetAppearance(new TaskbarSettings { Position = TaskbarPosition.Bottom });
                    var panel = TrayPanel(window);
                    var button = new Button { Content = "Volume" };
                    panel.Children.Add(button);
                    panel.Visibility = Visibility.Visible;

                    // Aucun contexte moniteur : simule une source tray indisponible
                    // pendant le rechargement des réglages du profil.
                    window.SetAppearance(new TaskbarSettings { Position = TaskbarPosition.Left });

                    Assert.Same(panel, TrayPanel(window));
                    Assert.Same(button, Assert.Single(panel.Children.Cast<UIElement>()));
                    Assert.Equal(Visibility.Visible, panel.Visibility);
                    Assert.Equal(Orientation.Vertical, panel.Orientation);
                }
                finally { window.Close(); }
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static StackPanel TrayPanel(CustomTaskbarWindow window)
    {
        var border = Assert.IsType<Border>(window.Content);
        var root = Assert.IsType<Grid>(border.Child);
        var content = Assert.IsType<Grid>(root.Children[1]);
        return Assert.IsType<StackPanel>(content.Children[1]);
    }
}
