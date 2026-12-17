using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace DeskSpherePro
{
    public class StateManager
    {
        public void OpenProfileModal(Button button)
        {
            // Récupère la position exacte du bouton via TransformToAncestor
            // Initialise la modal en point (scale 0) à cet emplacement
            // Lance un Storyboard qui anime scale 0-1 et translation vers le centre de la fenêtre en 280 ms
        }

        public void CloseProfileModal()
        {
            // Animation inverse (scale 1-0) pour cacher l'overlay
        }
    }
}