// Endpoint de santé du backend serverless (vérifie le déploiement Vercel).
export default async function handler(req, res) {
  if (req.method !== 'GET') {
    res.status(405).json({ ok: false, error: 'method_not_allowed' });
    return;
  }
  res.status(200).json({
    ok: true,
    service: 'desksphere-web',
    time: new Date().toISOString(),
  });
}
