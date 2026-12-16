using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using DeskSphere.App.Localization;
using DeskSphere.App.Taskbar;
using DeskSphere.Core;
using DeskSphere.Core.Taskbar;
using Forms = System.Windows.Forms;
using FormsNative = System.Windows.Forms.NativeWindow;

namespace DeskSphere.App;

/// <summary>
/// Icône de zone de notification : l'agent reste vivant en tray quand la fenêtre
/// principale est fermée (comportement d'un agent de session, pas d'un service).
/// Utilise un menu contextuel WPF (TrayContextMenuWindow) positionné comme les
/// flyouts de la barre custom (au-dessus/en-dessous/à côté), jamais le menu natif WinForms.
/// </summary>
public sealed class TrayAgent : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly TaskbarCreatedListener _taskbarListener;
    private readonly Func<IReadOnlyList<DesktopProfile>> _profiles;
    private readonly Action<DesktopProfile> _switchTo;
    private readonly Action _showWindow;
    private readonly Action _exitApp;
    // Référence conservée pour empêcher le garbage collector de libérer le bitmap
    // dont dépend le HICON de l'icône de zone de notification.
    private static System.Drawing.Bitmap? _trayIconBitmap;
    private TrayContextMenuWindow? _contextMenu;

    public TrayAgent(
        Func<IReadOnlyList<DesktopProfile>> profiles,
        Action<DesktopProfile> switchTo,
        Action showWindow,
        Action exitApp)
    {
        _profiles = profiles;
        _switchTo = switchTo;
        _showWindow = showWindow;
        _exitApp = exitApp;

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadDeskSphereIcon(),
            Text = "DeskSphere",
            Visible = true,
        };
        // Ne PAS utiliser ContextMenuStrip WinForms : on gère le clic droit nous-mêmes
        // pour afficher notre menu WPF positionné correctement.
        _icon.MouseClick += OnTrayMouseClick;

        // Si Explorer redémarre (ou après une veille/réveil qui le relance), l'icône de zone
        // de notification disparaît : Windows diffuse alors « TaskbarCreated » et on se réinscrit.
        _taskbarListener = new TaskbarCreatedListener();
        _taskbarListener.TaskbarCreated += RebuildTrayIcon;
    }

    private void OnTrayMouseClick(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button == Forms.MouseButtons.Right)
        {
            FileLog.Write("tray", "Clic droit sur l'icône reçu");
            // Clic droit : afficher notre menu WPF contextuel
            ShowContextMenu();
        }
        else if (e.Button == Forms.MouseButtons.Left)
        {
            // Le flyout de la taskbar custom relaie un clic simple.
            FileLog.Write("tray", $"Clic gauche sur l'icône reçu (clicks={e.Clicks})");
            _showWindow();
        }
    }

    private void ShowContextMenu()
    {
        try
        {
            if (Application.Current?.MainWindow is not MainWindow mainWindow)
            {
                FileLog.Write("tray", "Menu ignoré : fenêtre principale introuvable");
                return;
            }

            // Position de la souris en coordonnées écran (pixels)
            var mousePos = Forms.Cursor.Position;
            // Une fenêtre WPF cachée peut ne plus avoir de PresentationSource. Le DPI
            // reste disponible sur le Visual et suffit à convertir les coordonnées écran.
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(mainWindow);
            var mouseDip = new System.Windows.Point(mousePos.X / dpi.DpiScaleX, mousePos.Y / dpi.DpiScaleY);
            var barPosition = mainWindow.GetActiveTaskbarPosition();
            var monitorDip = mainWindow.GetMonitorDipForTray();
            _contextMenu ??= new TrayContextMenuWindow();
            _contextMenu.ShowAtMouse(mouseDip, barPosition, monitorDip,
                _profiles, _switchTo, _showWindow, _exitApp);
            FileLog.Write("tray", $"Menu tray affiché : fenêtreVisible={mainWindow.IsVisible}, position=({mouseDip.X:0},{mouseDip.Y:0})");
        }
        catch (Exception ex)
        {
            FileLog.Write("tray", $"Erreur affichage menu contextuel : {ex.Message}");
        }
    }

    private void RebuildTrayIcon()
    {
        // Ré-inscription de l'icône après redémarrage d'Explorer (« TaskbarCreated ») :
        // basculer Visible force la ré-enregistrement auprès de la nouvelle barre des tâches.
        try
        {
            _icon.Visible = false;
            _icon.Visible = true;
            FileLog.Write("tray", "Icône de zone de notification ré-inscrite (TaskbarCreated)");
        }
        catch { /* bulle/icône indisponible : le journal garde la trace */ }
    }

    public void Notify(string title, string message)
    {
        try { _icon.ShowBalloonTip(3000, title, message, Forms.ToolTipIcon.Info); }
        catch { /* bulle indisponible : le journal garde la trace */ }
    }

    /// <summary>Charge l'icône DeskSphere (PNG embarqué) pour la zone de notification.</summary>
    private static Icon LoadDeskSphereIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Resources/icon.png");
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo == null || streamInfo.Stream == null)
                return SystemIcons.Application;
            using var src = new System.Drawing.Bitmap(streamInfo.Stream);
            // Zone de notification : 48 px couvre haut DPI et rend l'icône bien visible dans le tray.
            var resized = new System.Drawing.Bitmap(src, new System.Drawing.Size(48, 48));
            var hicon = resized.GetHicon();
            // Icon.FromHandle ne copie pas le handle : le bitmap doit rester en vie pour
            // que le handle reste valide. Référence statique pour éviter la collecte (appel unique au démarrage).
            _trayIconBitmap = resized;
            return Icon.FromHandle(hicon);
        }
        catch
        {
            return SystemIcons.Application;
        }
    }

    public void Dispose()
    {
        _taskbarListener.TaskbarCreated -= RebuildTrayIcon;
        _taskbarListener.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _contextMenu?.Dispose();
    }

    /// <summary>
    /// Fenêtre native cachée qui écoute le message diffusé « TaskbarCreated » par Windows
    /// quand la barre des tâches est (re)créée (démarrage, redémarrage d'Explorer, sortie de veille).
    /// </summary>
    private sealed class TaskbarCreatedListener : FormsNative, IDisposable
    {
        private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        public event Action? TaskbarCreated;

        public TaskbarCreatedListener() => CreateHandle(new Forms.CreateParams());

        public void Dispose()
        {
            TaskbarCreated = null;
            DestroyHandle();
            GC.SuppressFinalize(this);
        }

        protected override void WndProc(ref Forms.Message m)
        {
            if (m.Msg == TaskbarCreatedMessage)
                TaskbarCreated?.Invoke();
            base.WndProc(ref m);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);
    }
}
