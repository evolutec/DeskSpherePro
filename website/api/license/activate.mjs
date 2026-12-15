// Activation/vérification d'une licence Premium.
// À brancher sur la base Postgres (voir db/schema.sql) :
//   1. normaliser la clé, la hacher (SHA-256) — jamais stocker la clé en clair ;
//   2. retrouver la licence par key_hash + e-mail d'achat ;
//   3. vérifier statut, expiration et nombre d'activations (machine_id) ;
//   4. enregistrer/renouveler l'activation puis répondre { ok: true }.
//
// Tant que DATABASE_URL / LICENSE_PROVIDER ne sont pas configurés sur Vercel,
// l'endpoint répond 501 (not_configured) plutôt que de prétendre valider.
export default async function handler(req, res) {
  if (req.method !== 'POST') {
    res.status(405).json({ ok: false, error: 'method_not_allowed' });
    return;
  }

  const body = typeof req.body === 'string' ? safeParse(req.body) : (req.body ?? {});
  const email = String(body.email ?? '').trim().toLowerCase();
  const licenseKey = String(body.licenseKey ?? '').trim();
  const machineId = String(body.machineId ?? '').trim();

  if (!email.includes('@') || licenseKey.length < 8) {
    res.status(400).json({ ok: false, error: 'invalid_request', message: 'E-mail ou clé de licence invalide.' });
    return;
  }

  if (!process.env.DATABASE_URL || !process.env.LICENSE_PROVIDER) {
    res.status(501).json({
      ok: false,
      error: 'not_configured',
      message: 'Backend de licences non configuré sur ce déploiement.',
    });
    return;
  }

  // TODO(licence): requête Postgres réelle (key_hash, statut, activations).
  void machineId;
  res.status(501).json({
    ok: false,
    error: 'provider_not_configured',
    message: 'Vérification de licence pas encore branchée sur le prestataire.',
  });
}

function safeParse(text) {
  try {
    return JSON.parse(text);
  } catch {
    return {};
  }
}
