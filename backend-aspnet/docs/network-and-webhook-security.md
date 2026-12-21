# Network and webhook security

## Reverse proxies and forwarded headers

The API accepts `X-Forwarded-For` and `X-Forwarded-Proto` only when the direct TCP peer matches an explicitly configured proxy address or CIDR network. Forwarded-header processing defaults to one hop. With no trusted proxy values configured, direct API access and local development continue to work, while forwarded headers are ignored.

Configure the deployment values after confirming the actual network topology:

| Setting | Environment variable | Value |
| --- | --- | --- |
| Trusted proxy IPs | `ForwardedHeaders__KnownProxies` | Comma-separated IP addresses of direct reverse proxies |
| Trusted proxy networks | `ForwardedHeaders__KnownNetworks` | Comma-separated CIDR networks containing direct reverse proxies |
| Number of trusted hops | `ForwardedHeaders__ForwardLimit` | Integer from 1 to 10; defaults to `1` |

Do not enter client networks or broad public ranges. The expected topology is client → reverse proxy/load balancer → API. The API trusts the proxy’s connection address, not the claimed client address. Configure the proxy to remove any client-supplied `X-Forwarded-For` and `X-Forwarded-Proto` values and write the values it observed itself. If there are multiple proxy hops, list the relevant hop addresses/networks and set `ForwardLimit` to the exact number of trusted forwarding hops. Do not set deployment addresses until the operator confirms them.

## LiveKit webhook request size

`POST /api/calls/webhook` accepts bodies up to 256 KiB. It rejects a larger declared `Content-Length` immediately and also counts bytes while reading requests with no declared length, returning HTTP 413 as soon as the limit is crossed. Per-request memory remains bounded to about two copies of the limit plus a small read buffer. Requests with malformed JSON return 400; absent or invalid signatures return 401. Signature verification still covers the original raw body bytes through the LiveKit SDK.

Before rollout, compare the limit with the largest LiveKit webhook events used by this deployment, especially events carrying application metadata. If legitimate events can exceed 256 KiB, revise the limit deliberately and keep a finite streaming cap; do not bypass signature verification.
