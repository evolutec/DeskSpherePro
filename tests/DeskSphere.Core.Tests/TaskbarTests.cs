using DeskSphere.Core.Taskbar;
using Xunit;

namespace DeskSphere.Core.Tests;

public sealed class TaskbarTests
{
    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);

    [Theory]
    [InlineData(TaskbarPosition.Bottom, 0, 1024, 1920, 1080)]
    [InlineData(TaskbarPosition.Top, 0, 0, 1920, 56)]
    [InlineData(TaskbarPosition.Left, 0, 0, 56, 1080)]
    [InlineData(TaskbarPosition.Right, 1864, 0, 1920, 1080)]
    public void ComputeBarRect_EachPosition(TaskbarPosition position, int left, int top, int right, int bottom)
    {
        var rect = TaskbarGeometry.ComputeBarRect(Monitor, position, 56);
        Assert.Equal(new PixelRect(left, top, right, bottom), rect);
    }

    [Theory]
    [InlineData(TaskbarPosition.Bottom, 0, 0, 1920, 1024)]
    [InlineData(TaskbarPosition.Top, 0, 56, 1920, 1080)]
    [InlineData(TaskbarPosition.Left, 56, 0, 1920, 1080)]
    [InlineData(TaskbarPosition.Right, 0, 0, 1864, 1080)]
    public void ShrinkWorkArea_EachPosition(TaskbarPosition position, int left, int top, int right, int bottom)
    {
        var rect = TaskbarGeometry.ShrinkWorkArea(Monitor, position, 56);
        Assert.Equal(new PixelRect(left, top, right, bottom), rect);
    }

    [Theory]
    [InlineData(TaskbarPosition.Bottom, 0, 0, 1920, 1024)]
    [InlineData(TaskbarPosition.Top, 0, 56, 1920, 1080)]
    [InlineData(TaskbarPosition.Left, 56, 0, 1920, 1080)]
    [InlineData(TaskbarPosition.Right, 0, 0, 1864, 1080)]
    public void ComputeWorkArea_FromFullMonitor_EachPosition(TaskbarPosition position, int left, int top, int right, int bottom)
    {
        // Zone réservée calculée depuis le moniteur complet (AppBar par moniteur) :
        // les fenêtres maximisées s'arrêtent au bord de la barre custom.
        var rect = TaskbarGeometry.ComputeWorkArea(Monitor, position, 56);
        Assert.Equal(new PixelRect(left, top, right, bottom), rect);
    }

    [Fact]
    public void ComputeBarRect_OffsetMonitor()
    {
        // Moniteur secondaire décalé : la barre suit l'origine du moniteur, pas (0,0).
        var offset = new PixelRect(1920, 0, 3840, 1080);
        var rect = TaskbarGeometry.ComputeBarRect(offset, TaskbarPosition.Bottom, 56);
        Assert.Equal(new PixelRect(1920, 1024, 3840, 1080), rect);
    }

    [Theory]
    [InlineData(TaskbarShape.Win11, 0)]
    [InlineData(TaskbarShape.Classic, 6)]
    [InlineData(TaskbarShape.Dock, 20)]
    [InlineData(TaskbarShape.Pill, 28)]
    [InlineData(TaskbarShape.Dock2, 20)]
    [InlineData(TaskbarShape.Dock3, 20)]
    [InlineData(TaskbarShape.Parallelepiped, 0)]
    public void CornerRadius_ByShape(TaskbarShape shape, double expected)
    {
        Assert.Equal(expected, TaskbarGeometry.GetCornerRadiusDip(shape, 56));
    }

    [Fact]
    public void IsHorizontal_Positions()
    {
        Assert.True(TaskbarGeometry.IsHorizontal(TaskbarPosition.Bottom));
        Assert.True(TaskbarGeometry.IsHorizontal(TaskbarPosition.Top));
        Assert.False(TaskbarGeometry.IsHorizontal(TaskbarPosition.Left));
        Assert.False(TaskbarGeometry.IsHorizontal(TaskbarPosition.Right));
    }

    [Theory]
    [InlineData(TaskbarPosition.Bottom, 0, 1078, 1920, 1134)]
    [InlineData(TaskbarPosition.Top, 0, -54, 1920, 2)]
    [InlineData(TaskbarPosition.Left, -54, 0, 2, 1080)]
    [InlineData(TaskbarPosition.Right, 1918, 0, 1974, 1080)]
    public void ComputeHiddenBarRect_KeepsTwoPixelStrip(TaskbarPosition position, int left, int top, int right, int bottom)
    {
        var rect = TaskbarGeometry.ComputeHiddenBarRect(Monitor, position, 56, 2);
        Assert.Equal(new PixelRect(left, top, right, bottom), rect);
    }

    [Theory]
    [InlineData(TaskbarPosition.Bottom, 960, 1079, true)]
    [InlineData(TaskbarPosition.Bottom, 960, 1078, true)]
    [InlineData(TaskbarPosition.Bottom, 960, 1070, false)]
    [InlineData(TaskbarPosition.Top, 960, 0, true)]
    [InlineData(TaskbarPosition.Top, 960, 2, true)]
    [InlineData(TaskbarPosition.Top, 960, 10, false)]
    [InlineData(TaskbarPosition.Left, 0, 540, true)]
    [InlineData(TaskbarPosition.Left, 10, 540, false)]
    [InlineData(TaskbarPosition.Right, 1919, 540, true)]
    [InlineData(TaskbarPosition.Right, 1900, 540, false)]
    public void IsPointAtEdge_PerPosition(TaskbarPosition position, int x, int y, bool expected)
    {
        Assert.Equal(expected, TaskbarGeometry.IsPointAtEdge(Monitor, position, x, y, 2));
    }

    [Fact]
    public void SettingsStore_Defaults_WhenFileMissing()
    {
        string path = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-" + Guid.NewGuid().ToString("N") + ".json");
        var settings = TaskbarSettingsStore.Load(path);
        Assert.False(settings.Enabled);
        Assert.Equal(TaskbarPosition.Bottom, settings.Position);
        Assert.Equal(TaskbarShape.Win11, settings.Shape);
        Assert.Equal(85, settings.OpacityPercent);
        Assert.False(settings.AutoHide);
        Assert.Empty(settings.PinnedApps);
        Assert.Equal(TaskbarAlignment.Left, settings.Alignment);
        Assert.True(settings.ShowWindowsButton);
        Assert.Equal(100, settings.LengthPercent);
        Assert.Empty(settings.IconOrder);
        Assert.Equal(NativeTaskbarVisibility.Visible, settings.NativeTaskbar);
    }

    [Theory]
    [InlineData(TaskbarPosition.Bottom, 0, 1024, 1920, 1080)]
    [InlineData(TaskbarPosition.Top, 0, 0, 1920, 56)]
    public void ComputeBarRect_FullLength_MatchesLegacy(TaskbarPosition position, int left, int top, int right, int bottom)
    {
        var rect = TaskbarGeometry.ComputeBarRect(Monitor, position, 56, 100);
        Assert.Equal(new PixelRect(left, top, right, bottom), rect);
    }

    [Fact]
    public void ComputeBarRect_HalfLengthCentered()
    {
        var bottom = TaskbarGeometry.ComputeBarRect(Monitor, TaskbarPosition.Bottom, 56, 50);
        Assert.Equal(new PixelRect(480, 1024, 1440, 1080), bottom);
        var left = TaskbarGeometry.ComputeBarRect(Monitor, TaskbarPosition.Left, 56, 50);
        Assert.Equal(new PixelRect(0, 270, 56, 810), left);
    }

    [Fact]
    public void ComputeHiddenBarRect_HalfLength_SameSpan()
    {
        var hidden = TaskbarGeometry.ComputeHiddenBarRect(Monitor, TaskbarPosition.Bottom, 56, 50, 2);
        Assert.Equal(new PixelRect(480, 1078, 1440, 1134), hidden);
    }

    [Fact]
    public void SettingsStore_RoundTrip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var settings = new TaskbarSettings
            {
                Enabled = true,
                AutoHide = true,
                Alignment = TaskbarAlignment.Center,
                ShowTaskViewButton = false,
                ShowOnAllMonitors = false,
                ShowWindowsButton = false,
                QuickSettingsMode = QuickSettingsMode.Cards,
                QuickSettingsShowOnAllMonitors = false,
                NativeTaskbar = NativeTaskbarVisibility.HiddenWhenMaximized,
                LengthPercent = 65,
                IconOrder = { "sys:windows", "pin:C:\\Apps\\term.exe", "sys:taskview" },
                Position = TaskbarPosition.Left,
                Shape = TaskbarShape.Dock,
                OpacityPercent = 70,
                ColorHex = "#0E7490",
                ThicknessDip = 64,
                PinnedApps =
                {
                    new PinnedTaskbarApp
                    {
                        Path = @"C:\Apps\Editor.lnk",
                        TargetPath = @"C:\Apps\editor.exe",
                        DisplayName = "Editor",
                    },
                    new PinnedTaskbarApp { Path = @"C:\Apps\term.exe", DisplayName = "Term" },
                },
            };
            TaskbarSettingsStore.Save(settings, path);
            var loaded = TaskbarSettingsStore.Load(path);
            Assert.True(loaded.Enabled);
            Assert.True(loaded.AutoHide);
            Assert.Equal(TaskbarAlignment.Center, loaded.Alignment);
            Assert.False(loaded.ShowTaskViewButton);
            Assert.False(loaded.ShowOnAllMonitors);
            Assert.False(loaded.ShowWindowsButton);
            Assert.Equal(QuickSettingsMode.Cards, loaded.QuickSettingsMode);
            Assert.False(loaded.QuickSettingsShowOnAllMonitors);
            Assert.Equal(NativeTaskbarVisibility.HiddenWhenMaximized, loaded.NativeTaskbar);
            Assert.Equal(65, loaded.LengthPercent);
            Assert.Equal(new[] { "sys:windows", "pin:C:\\Apps\\term.exe", "sys:taskview" }, loaded.IconOrder);
            Assert.Equal(TaskbarPosition.Left, loaded.Position);
            Assert.Equal(TaskbarShape.Dock, loaded.Shape);
            Assert.Equal(70, loaded.OpacityPercent);
            Assert.Equal("#0E7490", loaded.ColorHex);
            Assert.Equal(64, loaded.ThicknessDip);
            Assert.Equal(2, loaded.PinnedApps.Count);
            Assert.Equal(@"C:\Apps\Editor.lnk", loaded.PinnedApps[0].Path);
            Assert.Equal(@"C:\Apps\editor.exe", loaded.PinnedApps[0].EffectiveTargetPath);
            Assert.Equal("Editor", loaded.PinnedApps[0].DisplayName);
            Assert.Equal(@"C:\Apps\term.exe", loaded.PinnedApps[1].EffectiveTargetPath);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* nettoyage best-effort */ }
        }
    }

    [Fact]
    public void TaskbarSettings_Clone_CopyFrom_KeepsNotificationModes()
    {
        var source = new TaskbarSettings
        {
            QuickSettingsMode = QuickSettingsMode.Circle,
            QuickSettingsShowOnAllMonitors = false,
            HiddenIconsMode = HiddenIconsMode.ShowAllIcons,
            ShowDate = false,
            ShowTime = true,
        };

        var clone = source.Clone();
        Assert.Equal(QuickSettingsMode.Circle, clone.QuickSettingsMode);
        Assert.False(clone.QuickSettingsShowOnAllMonitors);
        Assert.Equal(HiddenIconsMode.ShowAllIcons, clone.HiddenIconsMode);
        Assert.False(clone.ShowDate);
        Assert.True(clone.ShowTime);

        clone.QuickSettingsMode = QuickSettingsMode.Cards;
        clone.QuickSettingsShowOnAllMonitors = true;
        clone.HiddenIconsMode = HiddenIconsMode.ShowHiddenArea;
        source.CopyFrom(clone);

        Assert.Equal(QuickSettingsMode.Cards, source.QuickSettingsMode);
        Assert.True(source.QuickSettingsShowOnAllMonitors);
        Assert.Equal(HiddenIconsMode.ShowHiddenArea, source.HiddenIconsMode);
    }

    [Theory]
    [InlineData(TaskbarShape.Win11, 1)]
    [InlineData(TaskbarShape.Dock, 1)]
    [InlineData(TaskbarShape.Pill, 1)]
    [InlineData(TaskbarShape.Classic, 1)]
    [InlineData(TaskbarShape.Parallelepiped, 1)]
    [InlineData(TaskbarShape.Dock2, 2)]
    [InlineData(TaskbarShape.Dock3, 3)]
    public void SegmentCount_ByShape(TaskbarShape shape, int expected)
    {
        Assert.Equal(expected, TaskbarGeometry.GetSegmentCount(shape));
    }

    [Theory]
    [InlineData(TaskbarShape.Win11, false)]
    [InlineData(TaskbarShape.Dock, false)]
    [InlineData(TaskbarShape.Pill, false)]
    [InlineData(TaskbarShape.Classic, false)]
    [InlineData(TaskbarShape.Parallelepiped, true)]
    [InlineData(TaskbarShape.Dock2, true)]
    [InlineData(TaskbarShape.Dock3, true)]
    public void UsesCanvasBackground_ByShape(TaskbarShape shape, bool expected)
    {
        Assert.Equal(expected, TaskbarGeometry.UsesCanvasBackground(shape));
    }

    [Fact]
    public void GetPathForProfile_PerProfileFile()
    {
        Assert.Equal(TaskbarSettingsStore.DefaultPath, TaskbarSettingsStore.GetPathForProfile(null));
        Assert.Equal(TaskbarSettingsStore.DefaultPath, TaskbarSettingsStore.GetPathForProfile(" "));
        string path = TaskbarSettingsStore.GetPathForProfile("travail");
        Assert.EndsWith("settings-travail.json", path);
        // Le dossier de DefaultPath est déjà « Taskbar » : pas de segment doublé.
        Assert.Equal(Path.GetDirectoryName(TaskbarSettingsStore.DefaultPath), Path.GetDirectoryName(path));
        Assert.DoesNotContain("Taskbar" + Path.DirectorySeparatorChar + "Taskbar", path);
    }

    [Theory]
    [InlineData(TaskbarShape.Parallelepiped)]
    [InlineData(TaskbarShape.Dock2)]
    [InlineData(TaskbarShape.Dock3)]
    public void SettingsStore_RoundTrip_NewShapes_AndCustomPlacements(TaskbarShape shape)
    {
        string dir = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings-perso.json");
        try
        {
            var settings = new TaskbarSettings
            {
                Enabled = true,
                ProfileSlug = "perso",
                Shape = shape,
                Alignment = TaskbarAlignment.Custom,
                ThicknessDip = 88,
                LengthPercent = 75,
                IconPlacements =
                {
                    new IconPlacement { Token = "sys:windows", X = 120, Y = -4 },
                    new IconPlacement { Token = "pin:C:\\Apps\\term.exe", X = 0, Y = 6 },
                },
            };
            TaskbarSettingsStore.Save(settings, path);
            var loaded = TaskbarSettingsStore.Load(path);
            Assert.Equal(shape, loaded.Shape);
            Assert.Equal(TaskbarAlignment.Custom, loaded.Alignment);
            Assert.Equal(88, loaded.ThicknessDip);
            Assert.Equal(75, loaded.LengthPercent);
            Assert.Equal("perso", loaded.ProfileSlug);
            Assert.Equal(2, loaded.IconPlacements.Count);
            Assert.Equal("sys:windows", loaded.IconPlacements[0].Token);
            Assert.Equal(120, loaded.IconPlacements[0].X);
            Assert.Equal(-4, loaded.IconPlacements[0].Y);
            Assert.Equal(0, loaded.IconPlacements[1].X);
            Assert.Equal(6, loaded.IconPlacements[1].Y);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* nettoyage best-effort */ }
        }
    }

    [Fact]
    public void SettingsStore_Load_DropsPlacementsWithoutToken()
    {
        string dir = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            var settings = new TaskbarSettings
            {
                Enabled = true,
                IconPlacements =
                {
                    new IconPlacement { Token = "sys:windows", X = 10, Y = 2 },
                    new IconPlacement { Token = " ", X = 99, Y = 99 },
                },
            };
            TaskbarSettingsStore.Save(settings, path);
            var loaded = TaskbarSettingsStore.Load(path);
            var only = Assert.Single(loaded.IconPlacements);
            Assert.Equal("sys:windows", only.Token);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* nettoyage best-effort */ }
        }
    }

    [Fact]
    public void SettingsStore_RoundTrip_HeightIndependentFromThickness()
    {
        string dir = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            // Épaisseur (icônes) ≠ hauteur écran : augmenter l'une ne change pas l'autre.
            var settings = new TaskbarSettings { ThicknessDip = 88, HeightDip = 44 };
            TaskbarSettingsStore.Save(settings, path);
            var loaded = TaskbarSettingsStore.Load(path);
            Assert.Equal(88, loaded.ThicknessDip);
            Assert.Equal(44, loaded.HeightDip);
            Assert.Equal(44, loaded.EffectiveHeightDip);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* nettoyage best-effort */ }
        }
    }

    [Fact]
    public void SettingsStore_Load_LegacyFileWithoutHeightInheritsThickness()
    {
        string dir = Path.Combine(Path.GetTempPath(), "desksphere-taskbar-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, "{\"ThicknessDip\":72}");
            var loaded = TaskbarSettingsStore.Load(path);
            Assert.Equal(72, loaded.ThicknessDip);
            Assert.Equal(72, loaded.HeightDip);
            Assert.Equal(72, loaded.EffectiveHeightDip);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* nettoyage best-effort */ }
        }
    }
}
