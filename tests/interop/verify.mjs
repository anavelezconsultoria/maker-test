// Verificación cross-language de una decisión Atlas (JWS ES256) usando la librería `jose` (Node).
// Demuestra que cualquier consumidor verifica offline con la clave pública del JWKS, sin .NET ni KMS.
//
// Uso:
//   npm install            (instala jose)
//   node verify.mjs "<jws>" [jwksUrl]
//
// Ejemplo:
//   JWS=$(curl -s -X POST http://localhost:8080/authorize -H "X-Tenant-Id: 11111111-1111-1111-1111-111111111111" \
//     -H "Content-Type: application/json" \
//     -d '{"actor":{"id":"u1","attributes":{"country":"CO"}},"resource":{"type":"transfer","id":"t1"},"action":"transfer","context":{"amountCop":1000,"localHour":14}}' | jq -r .jws)
//   node verify.mjs "$JWS"

import { createRemoteJWKSet, jwtVerify } from 'jose';

const jws = process.argv[2];
const jwksUrl = process.argv[3] ?? 'http://localhost:8080/.well-known/jwks.json';

if (!jws) {
  console.error('uso: node verify.mjs "<jws>" [jwksUrl]');
  process.exit(2);
}

const JWKS = createRemoteJWKSet(new URL(jwksUrl));

try {
  const { payload, protectedHeader } = await jwtVerify(jws, JWKS, {
    algorithms: ['ES256'],          // mitiga algorithm confusion: solo ES256
    typ: 'atlas-decision+jwt',      // valida el typ del header
  });
  console.log(`VALIDA  alg=${protectedHeader.alg} kid=${protectedHeader.kid}`);
  console.log(JSON.stringify(payload, null, 2));
} catch (err) {
  console.error('INVALIDA:', err.message);
  process.exit(1);
}
