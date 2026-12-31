# Contributing

Run the checks from a clean checkout with the .NET 10 SDK and both .NET 8 and 10 runtimes.

```sh
dotnet build TimeControl.Tasmota.slnx -c Debug
dotnet test tests/Tasmota.Tests -c Debug --no-build
dotnet build TimeControl.Tasmota.slnx -c Release
dotnet test tests/Tasmota.Tests -c Release --no-build
dotnet pack src/TimeControl.Tasmota -c Release --no-build -o artifacts
```

The tests use only IPv4 loopback and ephemeral ports. To extend the polling test, set `TASMOTA_TEST_CYCLES` to a number between 2 and 50000 and run `dotnet test tests/Tasmota.Tests -c Release --filter Category=Polling`. Each iteration waits for the consumer and a timer.

For a firmware compatibility report, include the firmware version, device family, relay count and a **minimal synthetic** response. Replace all identifiers. A useful fixture shows only the fields required to reproduce the problem. Test against a dedicated lab setup with permission. Do not attach real network traffic.

Please add a failing regression test first, keep the public API small, document any behavior changes and run both configurations. Include the exact number of received write requests in tests involving transport failures. For security-sensitive issues follow [SECURITY.md](SECURITY.md).
