using System;
using System.Windows.Controls;
using System.Windows.Media;

namespace DeskSphere.App;

public partial class ColorPickerFlyout : UserControl
{
    public event Action<string>? ColorChanged;

    public ColorPickerFlyout()
    {
        InitializeComponent();
        Picker.ColorChanged += (_, _) => ColorChanged?.Invoke(ToHex(Picker.SelectedColor));
    }

    public Color SelectedColor
    {
        get => Picker.SelectedColor;
        set => Picker.SelectedColor = value;
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}
