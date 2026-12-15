// Téléchargement de la version Premium (protégé par licence).
//
// Verrouillage GitHub : l'exe Premium n'est JAMAIS déposé dans le dépôt public
// DeskSphere (un asset de release public est téléchargeable par quiconque
// connaît son URL). Il vit dans un dépôt GitHub PRIVÉ séparé
// (ex. evolutec/DeskSphere-Premium), accessible uniquement avec un jeton
// serveur lecture seule. Après vérification de la licence en base, cet
// endpoint demande à l'API GitHub l'URL signée (302) de l'asset Premium et
// la renvoie au client — le jeton GITHUB_PREMIUM_TOKEN ne quitte jamais le
// serveur.
import { findLicense, hashLicenseKey, isLicenseActive } from '../_lib/license.mjs';

// Dépôt public de la version gratuite : interdit ici (l'exe Premium y
// serait téléchargeable par tous).
const PUBLIC_REPO = 'evolutec/desksphere';
const DEFAULT_ASSET_NAME = 'DeskSphere-Premium-Setup.exe';
const REPO_SLUG_RE = /^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/;

export default async function handler(req, res) {
  if (req.method !== 'POST') {
    res.status(405).json({ ok: false, error: 'method_not_allowed' });
    return;
  }

  const body = typeof req.body === 'string' ? safeParse(req.body) : (req.body ?? {});
  const email = String(body.email ?? '').trim().toLowerCase();
  const licenseKey = String(body.licenseKey ?? '').trim();

  if (!email.includes('@') || licenseKey.length < 8) {
    res.status(400).json({ ok: false, error: 'invalid_request', message: 'E-mail ou clé de licence invalide.' });
    return;
  }

  const premiumRepo = String(process.env.GITHUB_PREMIUM_REPO ?? '').trim();
  const premiumToken = String(process.env.GITHUB_PREMIUM_TOKEN ?? '').trim();
  if (!process.env.DATABASE_URL || !premiumRepo || !premiumToken) {
    res.status(501).json({
      ok: false,
      error: 'not_configured',
      message: 'Téléchargement Premium non configuré sur ce déploiement.',
    });
    return;
  }

  if (!REPO_SLUG_RE.test(premiumRepo) || premiumRepo.toLowerCase() === PUBLIC_REPO) {
    console.error('download: GITHUB_PREMIUM_REPO invalide ou publique, refus.');
    res.status(500).json({ ok: false, error: 'misconfigured', message: 'Configuration du téléchargement Premium invalide.' });
    return;
  }

  try {
    const license = await findLicense(email, hashLicenseKey(licenseKey));
    if (!isLicenseActive(license)) {
      // Réponse uniforme : aucun oracle sur l'e-mail, la clé ou l'expiration.
      res.status(403).json({
        ok: false,
        error: 'invalid_license',
        message: 'E-mail ou clé de licence invalide ou expirée.',
      });
      return;
    }

    const downloadUrl = await getPremiumAssetUrl(premiumRepo, premiumToken);
    res.status(200).json({ ok: true, downloadUrl });
  } catch (err) {
    console.error('download: échec', err?.message ?? err);
    res.status(502).json({
      ok: false,
      error: 'download_unavailable',
      message: 'Le téléchargement Premium est temporairement indisponible.',
    });
  }
}

async function getPremiumAssetUrl(repoSlug, token) {
  const assetName =
    String(process.env.GITHUB_PREMIUM_ASSET_NAME ?? '').trim() || DEFAULT_ASSET_NAME;
  const apiHeaders = {
    Authorization: `Bearer ${token}`,
    'X-GitHub-Api-Version': '2022-11-28',
    'User-Agent': 'DeskSphere-Website',
  };

  const releaseRes = await fetch(`https://api.github.com/repos/${repoSlug}/releases/latest`, {
    headers: { ...apiHeaders, Accept: 'application/vnd.github+json' },
  });
  if (!releaseRes.ok) throw new Error(`GitHub latest release HTTP ${releaseRes.status}`);
  const release = await releaseRes.json();
  const asset = (release.assets ?? []).find((a) => a.name === assetName);
  if (!asset) throw new Error(`Asset Premium introuvable (${assetName})`);

  const assetRes = await fetch(
    `https://api.github.com/repos/${repoSlug}/releases/assets/${asset.id}`,
    { headers: { ...apiHeaders, Accept: 'application/octet-stream' }, redirect: 'manual' },
  );
  const signedUrl = assetRes.headers.get('location');
  if (assetRes.status !== 302 || !signedUrl) {
    throw new Error(`GitHub asset HTTP ${assetRes.status}`);
  }
  return signedUrl;
}

function safeParse(text) {
  try {
    return JSON.parse(text);
  } catch {
    return {};
  }
}
