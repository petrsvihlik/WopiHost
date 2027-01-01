# Package & API Compatibility Validation

WopiHost validates the public API surface of its NuGet packages on two layers.

## 1. Pack-time validation (release safety net)

`Directory.Build.props` enables the SDK-built-in package validator for every packable project:

```xml
<PropertyGroup Condition="$(IsPackable) == 'true' AND $(PackageId) != ''">
    <EnablePackageValidation>true</EnablePackageValidation>
    <PackageValidationBaselineVersion>6.0.0</PackageValidationBaselineVersion>
</PropertyGroup>
```

This runs after `dotnet pack` and **fails the release build** if the new package introduces breaking changes versus `PackageValidationBaselineVersion` on NuGet.org. The libraries target `net11.0`; the v8 line was the last to multi-target `net8.0`/`net9.0`, and v9 the last on `net10.0`.

An **empty** `PackageValidationBaselineVersion` marks a new-baseline major: a release that deliberately breaks compatibility (the move to `net11.0` is one). Pack-time validation then skips the baseline comparison, and so does the PR-time report below. After that release ships, `bump-baseline.yml` fills the value in and comparisons resume against it. A major that starts a new baseline needs no `CompatibilitySuppressions.xml` entries.

`PackageValidationBaselineVersion` is auto-bumped to the latest stable release by [`.github/workflows/bump-baseline.yml`](.github/workflows/bump-baseline.yml), which runs when a stable GitHub release is published and opens a PR updating the value once the packages are on NuGet.org.

> Since .NET 6.0.100 the validator ships in the SDK; no `PackageReference` is required.

## 2. PR-time API-compat report (informational)

[`.github/workflows/pull_request.yml`](.github/workflows/pull_request.yml) runs the `Microsoft.DotNet.ApiCompat.Tool` global tool against every packable project on each PR. For each package it:

1. Packs the PR's nupkg.
2. Downloads the latest stable nupkg from NuGet.org.
3. Diffs the two with `dotnet apicompat package`.
4. Aggregates findings into a sticky markdown comment on the PR.

The job is **non-blocking** — intentional breaks at major version bumps are expected. The comment is purely informational so reviewers can see the impact of a change before approving.

## Packages covered

| Package | On NuGet | Validated |
| --- | --- | --- |
| WopiHost.Abstractions | ✅ | ✅ |
| WopiHost.Core | ✅ | ✅ |
| WopiHost.Discovery | ✅ | ✅ |
| WopiHost.Url | ✅ | ✅ |
| WopiHost.FileSystemProvider | ✅ | ✅ |
| WopiHost.MemoryLockProvider | ✅ | ✅ |
| WopiHost.Cobalt | ❌ (`IsPackable=false`) | n/a |

## References

- [Package Validation overview](https://learn.microsoft.com/dotnet/fundamentals/apicompat/package-validation/overview)
- [Microsoft.DotNet.ApiCompat.Tool](https://learn.microsoft.com/dotnet/fundamentals/apicompat/global-tool)
