using System;
using System.Windows;
using System.Windows.Controls;
using DeskSphere.Core;

namespace DeskSphere.App;

/// <summary>
/// Panneau d'état global de l'application intégré à la fenêtre principale.
/// Affiche les métriques globales de l'app et les 200 dernières lignes de logs (plus récents en haut).
/// </summary>
public partial class StatePanel : UserControl
{
    public event EventHandler? CloseRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? ClearLogsRequested;

    public StatePanel()
    {
        InitializeComponent();
    }

    public void UpdateMetrics(AppStateSnapshot snapshot)
    {
        MetricProfilesValue.Text = snapshot.TotalProfiles.ToString();
        MetricProfilesSub.Text = string.IsNullOrWhiteSpace(snapshot.ActiveProfileName)
            ? "Actif : aucun"
            : $"Actif : {snapshot.ActiveProfileName}";

        MetricVdValue.Text = snapshot.VirtualDesktopState;
        MetricVdSub.Text = $"Build {snapshot.WindowsBuild}";

        MetricMemoryValue.Text = $"{snapshot.MemoryMb:0} Mo";
        MetricUptimeSub.Text = $"Uptime : {snapshot.UptimeText}";

        MetricLogsValue.Text = $"{snapshot.ShownLogLines} lignes";
        MetricLogsSub.Text = $"{snapshot.LogFileSizeKb:0.#} Ko";

        ServiceVdText.Text = snapshot.VirtualDesktopDetail;
        ServiceIconsText.Text = snapshot.IconsDetail;
        ServiceFolderText.Text = snapshot.DesktopFolderDetail;
        ServiceUiText.Text = snapshot.UiIntegrationsDetail;

        LogSummaryText.Text = snapshot.ShownLogLines > 0
            ? $"{snapshot.ShownLogLines} dernières lignes (max 200) • plus récents en haut"
            : "Aucun journal pour aujourd'hui";

        LogTextBox.Text = snapshot.ShownLogLines > 0
            ? snapshot.RecentLogsText
            : "Aucun log enregistré pour aujourd'hui.";
        LogTextBox.ScrollToHome();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ClearLogsButton_Click(object sender, RoutedEventArgs e)
    {
        ClearLogsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CopyLogsButton_Click(object sender, RoutedEventArgs e)
    {
        string logs = FileLog.ReadToday();
        if (string.IsNullOrEmpty(logs))
        {
            CopyLogsButton.Content = "Aucun log à copier";
            return;
        }

        try
        {
            Clipboard.SetText(logs);
            CopyLogsButton.Content = "Logs copiés";
        }
        catch (Exception ex)
        {
            CopyLogsButton.Content = $"Copie échouée : {ex.Message}";
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Instantané des métriques globales et des journaux pour le panneau État.
/// </summary>
public sealed record AppStateSnapshot(
    int TotalProfiles,
    string? ActiveProfileName,
    string VirtualDesktopState,
    string WindowsBuild,
    double MemoryMb,
    string UptimeText,
    int ShownLogLines,
    double LogFileSizeKb,
    string VirtualDesktopDetail,
    string IconsDetail,
    string DesktopFolderDetail,
    string UiIntegrationsDetail,
    string RecentLogsText);
