# Forge.Agent — embedded DEV trust anchor

`portal-dev-ca.crt` is a **public, self-signed DEV certificate** for the Foundry.Core
portal's WSS endpoint. It is embedded in the agent assembly so a freshly-provisioned
build box trusts the dev portal's TLS endpoint with **no per-box CA install**.

This is the **public certificate only** — it carries no private key, so committing and
embedding it is safe. Nobody but the portal operator holds the matching key.

## What it does

At connect time the agent (see `DevTrust`) accepts the server's TLS certificate when
**either**:

1. the certificate validates against the OS trust store
   (`SslPolicyErrors.None`) — the normal/production path, unchanged; **or**
2. the presented certificate's SHA256 thumbprint exactly equals this cert's thumbprint —
   the dev pin.

The pin **adds** trust for this one specific self-signed cert; it never matches a real
CA-issued certificate, so production TLS validation is not weakened. There is no
"accept any certificate" path.

## Rotating the dev cert

1. Regenerate the cert+key with `Foundry.Core/tools/gen-dev-cert.ps1`
   (writes `tools/dev-certs/portal.pfx` + `portal-ca.crt`; prints the SHA256).
2. Replace this file with the new `portal-ca.crt`.
3. Rebuild / re-publish the agent (`Foundry.Core/tools/publish-agent.ps1`).

To rotate **without recompiling**, set the `FORGE_DEV_CERT_SHA256` environment variable
on the box to the new cert's SHA256 thumbprint (hex, no colons, case-insensitive). When
set it **replaces** the embedded thumbprint for the pin comparison.

## Going to production

Swap the dev portal cert for a real CA-issued certificate. The agent then validates via
path 1 above; the pin simply never fires. The embedded cert can be left in place
harmlessly or removed.
