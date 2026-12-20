using System.Windows;
using System.Windows.Controls;

namespace DeskSphere.App;

public partial class RightSidePanel : UserControl
{
    public RightSidePanel()
    {
        InitializeComponent();
    }

    public UIElement? PanelContent
    {
        get => PanelContentHost.Content as UIElement;
        set => PanelContentHost.Content = value;
    }
}