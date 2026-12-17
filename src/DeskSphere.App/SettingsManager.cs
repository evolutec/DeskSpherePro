using System;
using System.Windows;
using DeskSphere.Core;

namespace DeskSphere.App
{
    /// <summary>
    /// Gère l'ouverture du panneau de paramètres de la sidebar.
    /// </summary>
    public static class SettingsManager
    {
        /// <summary>
        /// Ouvre un slide-over panel affichant les paramètres du profil sélectionné.
        /// </summary>
        /// <param name="profile">Le profil dont afficher les paramètres.</param>
        public static void OpenSettingsPanel(DesktopProfile? profile)
        {
            if (Application.Current?.MainWindow is MainWindow mw)
                mw.OpenSettingsPanel();
        }
    }
}
