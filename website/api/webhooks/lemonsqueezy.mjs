// Webhook Lemon Squeezy (paiement Premium) — alternative « merchant of record ».
// Lemon Squeezy gère TVA/taxes, encaissement et peut émettre les clés de
// licence ; ce webhook sert à persister la licence chez nous et à préparer
// la livraison (lien de téléchargement signé).
// Branchement à faire le moment venu :
//   1. vérifier la signature HMAC-SHA256 (secret LEMONSQUEEZY_WEBHOOK_SECRET)
//      sur le corps brut de la requête ;
//   2. sur order_created / license_key_created : enregistrer l'achat et la
//      licence (hash de la clé) dans Postgres (voir db/schema.sql).
// En attendant, l'endpoint répond 501 (jamais de traitement non authentifié).
export default async function handler(req, res) {
  if (req.method !== 'POST') {
    res.status(405).json({ ok: false, error: 'method_not_allowed' });
    return;
  }

  if (!process.env.LEMONSQUEEZY_WEBHOOK_SECRET) {
    res.status(501).json({ ok: false, error: 'not_configured', message: 'Lemon Squeezy non configuré.' });
    return;
  }

  res.status(501).json({
    ok: false,
    error: 'provider_not_configured',
    message: 'Vérification de signature Lemon Squeezy pas encore implémentée.',
  });
}
