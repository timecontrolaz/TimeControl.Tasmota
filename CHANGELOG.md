# Release notes

## 0.1.0-preview.1

First public preview for .NET 8 and .NET 10.

- Read relay states, firmware, uptime, Wi-Fi signal and compatible energy meters in one snapshot.
- Pin a trusted MAC to enable explicit ON and OFF commands. Check channel and state before dispatch.
- Distinguish skipped, confirmed and indeterminate writes. Limit automatic retries to transient read failures.
- Observe transitions and recovery as an async stream. Run read-only console and WPF examples.

### Before trying the preview

Build the [local package](README.md) with the .NET 10 SDK. Test on an isolated, safe load. The automated tests use simulated HTTP devices. Hardware behavior, firmware-specific translations and multi-phase energy arrays remain unverified. This preview supports Basic authentication only. Public APIs may change before 1.0.
