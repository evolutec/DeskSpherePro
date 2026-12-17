using System;
using System.Windows;
using DeskSphere.Core;

namespace DeskSphere.App
{
    /// <summary>
    /// Gère l'ouverture du panneau d'état (profil) de la sidebar.
    /// </summary>
    public static class StateManager
    {
        /// <summary>
        /// Ouvre un slide-over panel affichant l'état du profil sélectionné.
        /// </summary>
        /// <param name="profile">Le profil à afficher.</param>
        public static void OpenProfilePanel(DesktopProfile? profile)
        {
            if (Application.Current?.MainWindow is MainWindow mw)
                mw.OpenStatePanel();
        }
    }
}
