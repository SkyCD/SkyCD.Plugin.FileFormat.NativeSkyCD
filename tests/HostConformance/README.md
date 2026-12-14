# ASCD host conformance

The ordinary SkyCD app and CLI test suites use an in-repository catalog fixture. These tests exercise the real ASCD codec through the desktop host, including historical syntax, encodings, localized errors, and typed property compatibility. The NativeSkyCD workflow runs them against the host's main branch when the host source hook is available.

To run the same suite locally, check out SkyCD and NativeSkyCD as siblings, then run this from the SkyCD checkout.

```bash
native_project="$(realpath ../SkyCD.Plugin.FileFormat.NativeSkyCD/src/SkyCD.Plugin.FileFormat.NativeSkyCD/SkyCD.Plugin.FileFormat.NativeSkyCD.csproj)"
dotnet test tests/SkyCD.App.Tests/SkyCD.App.Tests.csproj -c Release \
  "-p:SkyCDNativeAscdProject=$native_project" \
  --filter 'FullyQualifiedName~LegacyAscd|FullyQualifiedName~NativeAscdCatalogStreamTests|FullyQualifiedName~HistoricalAscd'
```
