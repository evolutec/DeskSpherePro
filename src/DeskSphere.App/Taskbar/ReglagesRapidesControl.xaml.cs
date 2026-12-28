using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DeskSphere.App.Localization;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.App.Taskbar;

/// <summary>
/// Panneau « Réglages rapides » (son, réseau, batterie) intégré au
/// <see cref="DesktopSettingsPanel"/> ou utilisable comme flyout.
/// Hérité de <see cref="UserControl"/> (jamais <see cref="Window"/>) conformément à
/// la règle #1 d'AGENTS.md.
///
/// Règles AGENTS.md appliquées :
/// - Racine UserControl, Background="Transparent" (règle #1)
/// - Pas de bouton fermer (règle #2)
/// - Design léger, cartes borderless, padding réduit (règle #3)
/// - ScrollViewer MaxHeight="620", MaxWidth="460" (règle #4)
/// - Pas de Grid inutile, StackPanel plat (règle #7)
/// </summary>
public partial class ReglagesRapidesControl : UserControl, INotifyPropertyChanged
{
    public enum ViewMode { Son, Reseau, Batterie, Machine }

    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly StackPanel _contentPanel;
    private ViewMode _mode = ViewMode.Son;
    private string? _titrePanneau;
    private string? _sousTitrePanneau;
    private readonly DispatcherTimer _machineTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private PerformanceCounter? _cpuCounter;
    private PerformanceCounter? _ramAvailableCounter;
    private TextBlock? _cpuText;
    private ProgressBar? _cpuBar;
    private TextBlock? _ramText;
    private ProgressBar? _ramBar;

    /// <summary>Quand true (mode panneau d'édition / preview), les modifications de volume/mute
    /// ne sont pas appliquées au système immédiatement : elles attendent le clic sur "Appliquer".</summary>
    public bool IsPreviewMode { get; set; }

    public ViewMode Mode
    {
        get => _mode;
        set { _mode = value; OnPropertyChanged(nameof(Mode)); }
    }

    public string? TitrePanneau
    {
        get => _titrePanneau;
        set { _titrePanneau = value; OnPropertyChanged(nameof(TitrePanneau)); }
    }

    public string? SousTitrePanneau
    {
        get => _sousTitrePanneau;
        set { _sousTitrePanneau = value; OnPropertyChanged(nameof(SousTitrePanneau)); }
    }

    public ReglagesRapidesControl()
    {
        InitializeComponent();
        _contentPanel = ContentPanel;
        _machineTimer.Tick += (_, _) => RafraichirMachine();
    }

    /// <summary>Configure le panneau avec le titre/sous-titre à afficher dans l'en-tête de l'hôte.</summary>
    public void Configure(string titre, string? sousTitre = null)
    {
        TitrePanneau = titre;
        SousTitrePanneau = sousTitre;
        SetView(ViewMode.Son);
    }

    /// <summary>Bascule vers la vue demandée et reconstruit le contenu.</summary>
    public void SetView(ViewMode mode)
    {
        Mode = mode;
        _contentPanel.Children.Clear();

        switch (mode)
        {
            case ViewMode.Son:
                ConstruireVueSon();
                break;
            case ViewMode.Reseau:
                ConstruireVueReseau();
                break;
            case ViewMode.Batterie:
                ConstruireVueBatterie();
                break;
            case ViewMode.Machine:
                ConstruireVueMachine();
                break;
        }

        // Démarrer/arrêter le timer de la vue Machine selon le mode actif.
        if (mode == ViewMode.Machine) _machineTimer.Start();
        else _machineTimer.Stop();
    }

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ---------- Helpers d'ajout (conformes au design léger AGENTS.md) ----------

    private void AjouterEntete(string symbole, string texte)
    {
        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        var icon = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(34, 127, 219, 255)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = symbole, FontSize = 19, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var labels = new StackPanel
        {
            Margin = new Thickness(50, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = texte, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
                new TextBlock { Text = "DeskSphere", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)), Margin = new Thickness(0, 2, 0, 0) },
            },
        };
        header.Children.Add(icon);
        header.Children.Add(labels);
        _contentPanel.Children.Add(header);
    }

    private void AjouterLigne(string texte, double fontSize = 12, bool muet = false)
    {
        _contentPanel.Children.Add(new TextBlock
        {
            Text = texte,
            FontSize = fontSize,
            Foreground = muet ? new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)) : Brushes.White,
            TextWrapping = System.Windows.TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
    }

    private void AjouterSeparateur()
    {
        _contentPanel.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            Margin = new Thickness(0, 8, 0, 10),
        });
    }

    private void AjouterStatut(string texte, bool actif, string? detail = null)
    {
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock { Text = texte, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Medium });
        if (!string.IsNullOrWhiteSpace(detail))
            labels.Children.Add(new TextBlock { Text = detail, Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0xB0, 0xBE)), FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) });

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var couleur = actif ? Color.FromRgb(0x7F, 0xDB, 0xA4) : Color.FromRgb(0xFF, 0x78, 0x78);
        content.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(couleur), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) });
        content.Children.Add(labels);

        _contentPanel.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = actif ? new SolidColorBrush(Color.FromArgb(24, 127, 219, 164)) : new SolidColorBrush(Color.FromArgb(24, 255, 120, 120)),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 8),
            Child = content,
        });
    }

    private void AjouterBouton(string texte, Action onClick)
    {
        var button = new Button
        {
            Content = texte,
            Background = new SolidColorBrush(Color.FromArgb(255, 46, 52, 70)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Focusable = false,
        };
        button.Click += (_, _) => onClick();
        _contentPanel.Children.Add(button);
    }

    private void AjouterControle(FrameworkElement controle, double margeBas = 8)
    {
        controle.Margin = new Thickness(0, 0, 0, margeBas);
        _contentPanel.Children.Add(controle);
    }

    private static void OuvrirUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { FileLog.Write("taskbar", $"Ouverture de {uri} échouée : {ex.Message}"); }
    }

    // ---------- Vue Son ----------

    private void ConstruireVueSon()
    {
        AjouterEntete("🔊", Loc.Get("Taskbar_Volume"));

        var etat = AudioEndpointService.GetState();
        if (etat is null)
        {
            AjouterLigne(Loc.Get("Taskbar_NoAudioDevice"), muet: true);
            AjouterBouton(Loc.Get("Taskbar_OpenSoundSettings"), () => OuvrirUri("ms-settings:sound"));
            return;
        }

        if (!string.IsNullOrWhiteSpace(etat.DeviceName))
            AjouterLigne(etat.DeviceName, fontSize: 11.5, muet: true);

        // Sélecteur de périphérique de sortie.
        try
        {
            var peripheriques = AudioEndpointService.GetOutputDevices();
            if (peripheriques.Count > 1)
            {
                AjouterLigne(Loc.Get("Audio_PeripheriqueSortie"), fontSize: 11, muet: true);
                var combo = new ComboBox
                {
                    ItemsSource = peripheriques.Select(p => new PeripheriqueComboItem(p)).ToList(),
                    DisplayMemberPath = "Affichage",
                    SelectedValuePath = "Id",
                    Margin = new Thickness(0, 0, 0, 8),
                };
                var defaut = peripheriques.FirstOrDefault(p => p.IsDefault);
                if (defaut is not null)
                    combo.SelectedValue = defaut.Id;
                combo.SelectionChanged += (_, e) =>
                {
                    if (combo.SelectedItem is PeripheriqueComboItem item)
                    {
                        // Le changement de périphérique par défaut nécessite l'API système ;
                        // on affiche une information et on ouvre les paramètres son.
                        OuvrirUri("ms-settings:sound");
                    }
                };
                AjouterControle(combo);
            }
        }
        catch { /* périphériques optionnels */ }

        // Slider volume maître.
        var pourcent = new TextBlock
        {
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 52,
            TextAlignment = TextAlignment.Right,
        };
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            Width = 240,
            Height = 30,
            Foreground = new SolidColorBrush(Color.FromRgb(0x7F, 0xDB, 0xFF)),
            Margin = new Thickness(0, 8, 0, 2),
            IsSnapToTickEnabled = false,
            IsMoveToPointEnabled = true,
            AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,
            AutoToolTipPrecision = 0,
            Value = etat.Scalar * 100,
        };
        pourcent.Text = $"{Math.Round(slider.Value)} %";
        slider.ValueChanged += (_, _) =>
        {
            float valeur = (float)(slider.Value / 100.0);
            pourcent.Text = $"{Math.Round(slider.Value)} %";
            if (!IsPreviewMode) AudioEndpointService.SetVolume(valeur);
        };

        var muetBtn = new Button
        {
            Content = etat.Muted ? "muet" : "son",
            FontSize = 14,
            Width = 34,
            Height = 34,
            Background = new SolidColorBrush(Color.FromArgb(255, 46, 52, 70)),
            BorderThickness = new Thickness(0),
            Focusable = false,
            Margin = new Thickness(0, 0, 10, 0),
            ToolTip = etat.Muted ? Loc.Get("Audio_ActiverSon") : Loc.Get("Audio_CouperSon"),
        };
        muetBtn.Click += (_, _) =>
        {
            var courant = AudioEndpointService.GetState();
            bool suivant = !(courant?.Muted ?? false);
            if (!IsPreviewMode)
            {
                if (AudioEndpointService.SetMuted(suivant))
                {
                    muetBtn.Content = suivant ? "muet" : "son";
                    muetBtn.ToolTip = suivant ? Loc.Get("Audio_ActiverSon") : Loc.Get("Audio_CouperSon");
                }
            }
            else
            {
                // Mode preview : maj de l'affichage local uniquement, pas d'appel système.
                muetBtn.Content = suivant ? "muet" : "son";
                muetBtn.ToolTip = suivant ? Loc.Get("Audio_ActiverSon") : Loc.Get("Audio_CouperSon");
            }
        };

        var ligne = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ligne.Children.Add(muetBtn);
        ligne.Children.Add(pourcent);

        AjouterControle(slider);
        AjouterControle(ligne);

        // Volume par application (sessions actives).
        try
        {
            var sessions = AudioEndpointService.GetAudioSessions();
            var actives = sessions.Where(s => s.Volume > 0 || !s.Muted).ToList();
            if (actives.Count > 0)
            {
                AjouterSeparateur();
                AjouterLigne(Loc.Get("Audio_Applications"), fontSize: 11, muet: true);
                foreach (var session in actives.Take(8))
                {
                    var panneauSession = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                    var nom = new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(session.ProcessName) ? Loc.Get("Audio_Inconnu") : session.ProcessName,
                        FontSize = 11,
                        Foreground = Brushes.White,
                        Width = 120,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var sliderApp = new Slider
                    {
                        Minimum = 0,
                        Maximum = 100,
                        Width = 120,
                        Height = 20,
                        Value = session.Volume * 100,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsMoveToPointEnabled = true,
                    };
                    var etatMute = session.Muted ? "🔇" : "🔊";
                    var btnMute = new Button
                    {
                        Content = etatMute,
                        FontSize = 12,
                        Width = 26,
                        Height = 26,
                        Background = new SolidColorBrush(Color.FromArgb(255, 46, 52, 70)),
                        BorderThickness = new Thickness(0),
                        Focusable = false,
                        Margin = new Thickness(8, 0, 0, 0),
                    };
                    btnMute.Click += (_, _) =>
                    {
                        // Le mute par session nécessite ISimpleAudioVolume::SetMute (non exposé simplement ici).
                        OuvrirUri("ms-settings:sound");
                    };
                    sliderApp.ValueChanged += (_, __) =>
                    {
                        // Le volume par session nécessite ISimpleAudioVolume::SetMasterVolume (non exposé simplement ici).
                    };
                    panneauSession.Children.Add(nom);
                    panneauSession.Children.Add(sliderApp);
                    panneauSession.Children.Add(btnMute);
                    AjouterControle(panneauSession, 2);
                }
            }
        }
        catch { /* sessions optionnelles */ }

        // Micro.
        try
        {
            var micro = AudioEndpointService.GetDefaultCaptureDevice();
            if (micro is not null)
            {
                AjouterSeparateur();
                AjouterLigne(Loc.Get("Audio_Microphone"), fontSize: 11, muet: true);
                AjouterLigne(micro.Name, fontSize: 10.5, muet: true);
                var sliderMicro = new Slider
                {
                    Minimum = 0,
                    Maximum = 100,
                    Width = 200,
                    Height = 24,
                    Margin = new Thickness(0, 4, 0, 2),
                    IsMoveToPointEnabled = true,
                };
                var btnMuetMicro = new Button
                {
                    Content = "micro",
                    FontSize = 12,
                    Width = 30,
                    Height = 30,
                    Background = new SolidColorBrush(Color.FromArgb(255, 46, 52, 70)),
                    BorderThickness = new Thickness(0),
                    Focusable = false,
                    Margin = new Thickness(0, 0, 10, 0),
                    ToolTip = Loc.Get("Audio_CouperMicro"),
                };
                btnMuetMicro.Click += (_, _) =>
                {
                    if (!IsPreviewMode)
                    {
                        var res = AudioEndpointService.SetCaptureMuted(true);
                        if (!res.Success) FileLog.Write("taskbar", $"Micro mute échoué : {res.Error}");
                    }
                };
                var ligneMicro = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                ligneMicro.Children.Add(btnMuetMicro);
                ligneMicro.Children.Add(sliderMicro);
                AjouterControle(sliderMicro);
                AjouterControle(ligneMicro);
            }
        }
        catch { /* micro optionnel */ }

        AjouterBouton(Loc.Get("Taskbar_OpenSoundSettings"), () => OuvrirUri("ms-settings:sound"));
    }

    private sealed class PeripheriqueComboItem
    {
        public string Id { get; init; } = "";
        public string Affichage { get; init; } = "";
        public PeripheriqueComboItem(AudioDeviceRecord p) { Id = p.Id; Affichage = p.Name + (p.IsDefault ? " (par défaut)" : ""); }
    }

    // ---------- Vue Réseau ----------

    private void ConstruireVueReseau()
    {
        AjouterEntete("📶", Loc.Get("Taskbar_Network"));

        var reseau = SystemStatusService.GetNetwork();
        AjouterStatut(
            reseau.Connected ? Loc.Get("Taskbar_Connected") : Loc.Get("Taskbar_NotConnected"),
            reseau.Connected,
            reseau.Ssid);
        if (!string.IsNullOrWhiteSpace(reseau.Ssid))
            AjouterSeparateur();
        foreach (string ligne in reseau.Lines)
            AjouterLigne(ligne, fontSize: 11.5, muet: true);

        // Scan Wi-Fi / gestion via les paramètres Windows (netsh nécessite des droits élevés,
        // on offre une dégradation gracieuse vers ms-settings).
        AjouterBouton(Loc.Get("Reseau_OuvrirParametresReseau"), () => OuvrirUri("ms-settings:network"));
        AjouterBouton(Loc.Get("Reseau_OuvrirBluetooth"), () => OuvrirUri("ms-settings:bluetooth"));
        AjouterBouton(Loc.Get("Reseau_ModeAvion"), () => OuvrirUri("ms-settings:network-airplanemode"));

        AjouterSeparateur();
        AjouterLigne(Loc.Get("Reseau_WiFiScanNote"), fontSize: 10.5, muet: true);
        AjouterBouton(Loc.Get("Reseau_OuvrirParametresAvances"), () => OuvrirUri("ms-settings:network-wifi"));
    }

    // ---------- Vue Batterie ----------

    private void ConstruireVueBatterie()
    {
        AjouterEntete("🔋", Loc.Get("Taskbar_Battery"));

        var batterie = SystemStatusService.GetBattery();
        if (batterie is null || !batterie.HasBattery)
        {
            AjouterLigne(Loc.Get("Taskbar_NoBattery"), muet: true);
            AjouterBouton(Loc.Get("Taskbar_OpenPowerSettings"), () => OuvrirUri("ms-settings:batterysaver"));
            return;
        }

        if (batterie.Percent >= 0)
        {
            _contentPanel.Children.Add(new TextBlock
            {
                Text = $"{batterie.Percent} %",
                FontSize = 26,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            var piste = new Border
            {
                Width = 220,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x41, 0x52)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 8),
            };
            piste.Child = new Border
            {
                Width = 220 * Math.Clamp(batterie.Percent, 0, 100) / 100.0,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(batterie.Percent <= 15 ? Color.FromRgb(0xFF, 0x78, 0x78) : Color.FromRgb(0x7F, 0xDB, 0xA4)),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            _contentPanel.Children.Add(piste);
        }

        string statut = batterie.IsCharging
            ? Loc.Get("Taskbar_Charging")
            : batterie.Percent >= 100
                ? Loc.Get("Taskbar_BatteryFull")
                : Loc.Get("Taskbar_Discharging");
        AjouterStatut(statut, batterie.IsCharging || batterie.Percent > 15);

        if (!batterie.IsCharging && batterie.EstimatedRemaining is TimeSpan restant)
        {
            string total = restant.TotalHours >= 1
                ? $"{(int)restant.TotalHours} h {restant.Minutes:00} min"
                : $"{restant.Minutes} min";
            AjouterLigne($"≈ {total}", muet: true);
        }

        AjouterBouton(Loc.Get("Taskbar_OpenPowerSettings"), () => OuvrirUri("ms-settings:batterysaver"));
    }

    // ---------- Vue Machine (usage CPU/RAM) ----------

    private void ConstruireVueMachine()
    {
        _contentPanel.Children.Clear();
        AjouterEntete("🖥️", Loc.Get("Widget_Machine"));

        // CPU
        _cpuText = new TextBlock
        {
            Text = $"{Loc.Get("Widget_CpuUsage")}: -- %",
            FontSize = 14,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 2),
        };
        _contentPanel.Children.Add(_cpuText);
        _cpuBar = new ProgressBar
        {
            Value = 0,
            Minimum = 0,
            Maximum = 100,
            Height = 8,
            Margin = new Thickness(0, 0, 0, 10),
        };
        _contentPanel.Children.Add(_cpuBar);

        // RAM (disponible)
        _ramText = new TextBlock
        {
            Text = $"{Loc.Get("Widget_RamAvailable")}: -- Mo",
            FontSize = 14,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 2),
        };
        _contentPanel.Children.Add(_ramText);
        _ramBar = new ProgressBar
        {
            Value = 0,
            Minimum = 0,
            Maximum = 32768, // 32 Go de référence pour l'échelle de la jauge
            Height = 8,
            Margin = new Thickness(0, 0, 0, 10),
        };
        _contentPanel.Children.Add(_ramBar);

        // Initialiser les compteurs de performance (premier NextValue() initialise, retourne 0).
        try
        {
            _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
            _ramAvailableCounter = new PerformanceCounter("Memory", "Available MBytes");
            _ = _cpuCounter.NextValue();
            _ = _ramAvailableCounter.NextValue();
        }
        catch { /* compteurs indisponibles sur ce système */ }

        RafraichirMachine();
    }

    private void RafraichirMachine()
    {
        try
        {
            if (_cpuCounter is not null && _cpuText is not null && _cpuBar is not null)
            {
                double cpu = _cpuCounter.NextValue();
                _cpuText.Text = $"{Loc.Get("Widget_CpuUsage")}: {cpu:0} %";
                _cpuBar.Value = Math.Clamp(cpu, 0, 100);
            }
            if (_ramAvailableCounter is not null && _ramText is not null && _ramBar is not null)
            {
                long ramMb = (long)_ramAvailableCounter.NextValue();
                _ramText.Text = $"{Loc.Get("Widget_RamAvailable")}: {ramMb} Mo";
                _ramBar.Value = Math.Clamp((double)ramMb, 0, _ramBar.Maximum);
            }
        }
        catch { /* lecture des compteurs échouée */ }
    }
}
