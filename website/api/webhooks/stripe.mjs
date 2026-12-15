// Webhook Stripe (paiement Premium) — point d'entrée prévu.
// Branchement à faire quand le compte Stripe sera créé :
//   1. ajouter le SDK `stripe` et vérifier la signature
//      (stripe.webhooks.constructEvent, secret STRIPE_WEBHOOK_SECRET) ;
//   2. sur checkout.session.completed / payment_intent.succeeded :
//      créer la licence en base (clé générée, hash stocké, e-mail + produit)
//      puis envoyer la clé au client (e-mail transactionnel ou template Stripe).
// En attendant, l'endpoint répond 501 pour ne jamais traiter un événement
// non authentifié comme un paiement valide.
export default async function handler(req, res) {
  if (req.method !== 'POST') {
    res.status(405).json({ ok: false, error: 'method_not_allowed' });
    return;
  }

  if (!process.env.STRIPE_SECRET_KEY || !process.env.STRIPE_WEBHOOK_SECRET) {
    res.status(501).json({ ok: false, error: 'not_configured', message: 'Stripe non configuré.' });
    return;
  }

  res.status(501).json({
    ok: false,
    error: 'provider_not_configured',
    message: 'Vérification de signature Stripe pas encore implémentée.',
  });
}
