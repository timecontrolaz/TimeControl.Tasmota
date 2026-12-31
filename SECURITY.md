# Security policy

The latest preview is the supported line. Treat it as experimental. Use the [private reporting form](https://github.com/timecontrolaz/TimeControl.Tasmota/security/advisories/new) when available. If private reporting is unavailable, request a private contact channel in an issue without describing the vulnerability. Never post credentials, raw status dumps, device identifiers or private network details.

## Deployment boundaries

- Use a trusted, segmented LAN and a safe test load. Restrict network access to authorized controllers. Avoid public exposure. Supply a trusted endpoint from configuration. Do not forward addresses from untrusted requests.
- Basic credentials are sent on the first request, **before** identity verification. Plain HTTP offers no confidentiality. Use unique credentials. If your endpoint supports HTTPS, keep normal certificate validation enabled. Legacy password-in-URL authentication is unsupported.
- A device reports its own MAC. Reassignment detection cannot stop impersonation or an address change between a read and a write. A response cannot verify electrical state. Do not rely on this library for safety-critical control.
- Keep credentials and raw response data out of diagnostic captures. The library exposes fixed error categories. Review any host tracing, proxies or packet capture separately.
- Interlocks, pulse timers and automations may change other outputs or change a relay after a reply. Never automatically retry an indeterminate write. Always reconcile with a fresh read.
