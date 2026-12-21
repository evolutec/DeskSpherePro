using System;
using DeskSphere.Core;

namespace DeskSphere.App;

/// <summary>
/// Met à jour la visibilité d'une icône sur le bureau virtuel réel, en direct.
/// Seule le profil actif est affecté. S'appuie sur l'orchestrateur de switch
/// pour réconcilier le stash d'icônes avec Explorer.
/// </summary>
public sealed class ServiceVisibilitéIcônesEnDirect
{
    private readonly DeskStore _store;
    private readonly SwitchOrchestrator _orchestrateur;

    public ServiceVisibilitéIcônesEnDirect(DeskStore store, SwitchOrchestrator orchestrateur)
    {
        _store = store;
        _orchestrateur = orchestrateur;
    }

    /// <summary>
    /// Bascule la visibilité d'une icône sur le bureau réel (profil actif uniquement).
    /// Retourne l'ID du profil actif concerné, ou null si aucun profil n'est actif.
    /// L'appelant peut utiliser ce retour pour déclencher l'anti-collision avec la barre.
    /// </summary>
    public string? BasculerVisibilitéIcône(string cléÉlément, bool visible)
    {
        string? idActif = _store.GetMeta("activeProfileId");
        if (idActif is null) return null;

        var profilActif = _store.GetProfile(idActif);
        if (profilActif is null) return null;

        try
        {
            _orchestrateur.SetActiveIconVisibility(profilActif, cléÉlément, visible);
        }
        catch (Exception ex)
        {
            FileLog.Write("icons", $"Mise à jour visibilité icône en direct échouée : {ex.Message}");
        }
        return idActif;
    }
}
