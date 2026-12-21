using System;
using System.Collections.Generic;
using System.Linq;
using DeskSphere.Core.Taskbar;

namespace DeskSphere.Core;

/// <summary>
/// Résout les collisions entre les icônes du bureau virtuel et la barre des tâches custom,
/// ainsi qu'entre icônes elles-mêmes. Priorité absolue à la barre : ce sont les icônes qui
/// se déplacent, jamais la barre. Logique pure (pas d'appel Win32, pas de WPF) — testable unitairement.
/// </summary>
public sealed class GestionnaireCollisionIcônesBarre
{
    /// <summary>Taille nominale d'une icône de bureau en DIP (96 DPI).</summary>
    private const int TailleIcôneDip = 48;

    /// <summary>
    /// Calcule les déplacements nécessaires pour qu'aucune icône ne se trouve :
    /// 1) dans une zone réservée par la barre des tâches (priorité à la barre),
    /// 2) sur la même position qu'une autre icône (collision icône ↔ icône).
    /// </summary>
    /// <param name="icônes">Icônes du profil (PosX/PosY en pixels physiques du moniteur).</param>
    /// <param name="zonesRéservées">Rectangles réservés par les barres actives, avec leur moniteur.</param>
    /// <param name="espacementCelluleDip">Espacement entre icônes en DIP (ajouté à la taille de l'icône).</param>
    /// <returns>Liste des déplacements à effectuer (nom de l'icône, nouvelle X, nouvelle Y). Vide si aucun.</returns>
    public IReadOnlyList<(string NomIcône, int NouvelleX, int NouvelleY)> CalculerDéplacements(
        IReadOnlyList<IconLayoutItem> icônes,
        IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)> zonesRéservées,
        double espacementCelluleDip)
    {
        if (icônes.Count == 0)
            return new List<(string, int, int)>();

        int tailleCellule = TailleIcôneDip + (int)Math.Max(0.0, espacementCelluleDip);
        int marge = 40; // marge en pixels physiques hors de la zone réservée

        // Index des positions occupées, mis à jour au fur et à mesure des déplacements.
        var occupé = new Dictionary<(int X, int Y), string>();
        foreach (var icône in icônes)
            occupé[(icône.PosX, icône.PosY)] = icône.ItemName;

        var déplacements = new List<(string NomIcône, int NouvelleX, int NouvelleY)>();
        var nouvellesPositions = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var icône in icônes)
            nouvellesPositions[icône.ItemName] = (icône.PosX, icône.PosY);

        // =====================================================================
        // Passe 1 : déplacer les icônes qui se trouvent dans une zone réservée
        // par la barre des tâches. La barre a la priorité.
        // =====================================================================
        foreach (var icône in icônes)
        {
            var posActuelle = nouvellesPositions[icône.ItemName];
            foreach (var (moniteur, réservé) in zonesRéservées)
            {
                bool àLIntérieur = posActuelle.X >= réservé.Left && posActuelle.X < réservé.Right &&
                                   posActuelle.Y >= réservé.Top && posActuelle.Y < réservé.Bottom;
                if (!àLIntérieur) continue;

                int nouvelleX = posActuelle.X;
                int nouvelleY = posActuelle.Y;
                bool horizontale = réservé.Width > réservé.Height;
                if (horizontale)
                {
                    if (réservé.Top < moniteur.Top + moniteur.Height / 2)
                        nouvelleY = réservé.Bottom + marge;   // barre en haut → descendre
                    else
                        nouvelleY = réservé.Top - marge;       // barre en bas → remonter
                }
                else
                {
                    if (réservé.Left < moniteur.Left + moniteur.Width / 2)
                        nouvelleX = réservé.Right + marge;     // barre à gauche → droite
                    else
                        nouvelleX = réservé.Left - marge;      // barre à droite → gauche
                }

                // Éviter le chevauchement : chercher une cellule libre à proximité.
                (nouvelleX, nouvelleY) = TrouverPositionLibre(
                    nouvelleX, nouvelleY, tailleCellule, occupé, zonesRéservées);

                if (nouvelleX != posActuelle.X || nouvelleY != posActuelle.Y)
                {
                    occupé.Remove(posActuelle);
                    occupé[(nouvelleX, nouvelleY)] = icône.ItemName;
                    nouvellesPositions[icône.ItemName] = (nouvelleX, nouvelleY);
                    déplacements.Add((icône.ItemName, nouvelleX, nouvelleY));
                }
                break; // Une icône ne peut être dans qu'une seule zone réservée
            }
        }

        // =====================================================================
        // Passe 2 : détecter et résoudre les collisions icône ↔ icône.
        // Si deux icônes partagent la même position, la première (par ordre de nom)
        // garde sa place, les autres se déplacent vers une cellule libre.
        // =====================================================================
        var positionsVues = new Dictionary<(int X, int Y), string>();
        var icônesOrdonnées = icônes.OrderBy(i => i.ItemName, StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var icône in icônesOrdonnées)
        {
            var pos = nouvellesPositions[icône.ItemName];
            if (positionsVues.TryGetValue(pos, out var occupant))
            {
                // Collision : cette icône partage sa position avec une autre.
                int nouvelleX = pos.X;
                int nouvelleY = pos.Y;

                // Chercher une cellule libre, en évitant aussi les zones réservées de la barre.
                (nouvelleX, nouvelleY) = TrouverPositionLibre(
                    nouvelleX, nouvelleY, tailleCellule, occupé, zonesRéservées);

                if (nouvelleX != pos.X || nouvelleY != pos.Y)
                {
                    occupé.Remove(pos);
                    occupé[(nouvelleX, nouvelleY)] = icône.ItemName;
                    nouvellesPositions[icône.ItemName] = (nouvelleX, nouvelleY);
                    positionsVues[(nouvelleX, nouvelleY)] = icône.ItemName;
                    déplacements.Add((icône.ItemName, nouvelleX, nouvelleY));
                }
            }
            else
            {
                positionsVues[pos] = icône.ItemName;
            }
        }

        return déplacements;
    }

    /// <summary>
    /// Vérifie si un point se trouve dans l'une des zones réservées de la barre.
    /// </summary>
    private static bool EstDansZoneRéservée(int x, int y, IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)> zonesRéservées)
    {
        foreach (var (_, réservé) in zonesRéservées)
        {
            if (x >= réservé.Left && x < réservé.Right && y >= réservé.Top && y < réservé.Bottom)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Trouve une position d'icône libre proche de <paramref name="départX"/>,<paramref name="départY"/>,
    /// en spirale croissante. Évite le chevauchement avec les icônes existantes, reste hors des zones
    /// réservées de la barre et dans les bounds d'un grand rectangle de travail.
    /// </summary>
    public (int X, int Y) TrouverPositionLibre(
        int départX, int départY, int cellule,
        IReadOnlyList<IconLayoutItem> existantes,
        IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)> zonesRéservées)
    {
        var occupé = new Dictionary<(int X, int Y), string>();
        foreach (var icône in existantes)
            occupé[(icône.PosX, icône.PosY)] = icône.ItemName;

        return TrouverPositionLibre(départX, départY, cellule, occupé, zonesRéservées);
    }

    /// <summary>
    /// Trouve une position d'icône libre proche de <paramref name="départX"/>,<paramref name="départY"/>,
    /// en spirale croissante. Évite le chevauchement avec d'autres icônes, reste hors des zones
    /// réservées de la barre et dans les bounds d'un grand rectangle de travail.
    /// </summary>
    private (int X, int Y) TrouverPositionLibre(
        int départX, int départY, int cellule,
        Dictionary<(int X, int Y), string> occupé,
        IReadOnlyList<(PixelRect Moniteur, PixelRect Réservé)> zonesRéservées)
    {
        if (!occupé.ContainsKey((départX, départY)) && !EstDansZoneRéservée(départX, départY, zonesRéservées))
            return (départX, départY);

        // Rectangle de travail générique couvrant tout l'espace écran raisonnable.
        const int GrandRectangle = 100_000;
        var moniteurGénérique = new PixelRect(0, 0, GrandRectangle, GrandRectangle);
        var réservéVide = new PixelRect(0, 0, 0, 0);

        int rayonMax = GrandRectangle / Math.Max(1, cellule);
        for (int rayon = 1; rayon <= rayonMax; rayon++)
        {
            for (int dx = -rayon; dx <= rayon; dx++)
            {
                for (int dy = -rayon; dy <= rayon; dy++)
                {
                    // Seul le périmètre du carré de rayon r (spirale).
                    if (Math.Abs(dx) != rayon && Math.Abs(dy) != rayon) continue;
                    int x = départX + dx * cellule;
                    int y = départY + dy * cellule;
                    if (x < moniteurGénérique.Left || x >= moniteurGénérique.Right ||
                        y < moniteurGénérique.Top || y >= moniteurGénérique.Bottom)
                        continue;
                    // Hors de toutes les zones réservées de la barre.
                    if (EstDansZoneRéservée(x, y, zonesRéservées)) continue;
                    if (!occupé.ContainsKey((x, y)))
                        return (x, y);
                }
            }
        }

        // Fallback : retourner la position de départ même si occupée.
        return (départX, départY);
    }
}
